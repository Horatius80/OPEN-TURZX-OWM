// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T11b RED (S35-wiring ticket 2): telemetry.hideDisks -> PhysicalDiskProvider, live, no PDH read when hidden.
// New ctor seam is looked up at runtime so the RED is an assertion, not a compile error.
public sealed class HideDisksTests
{
    private sealed class FakeDisk : IPhysicalDisk
    {
        public FakeDisk(bool ready = true) => IsReady = ready;
        public string HardwareId => "SN-A";
        public double? TemperatureC => 35.0;
        public double? ActivityPercent => 12.5;
        public bool IsReady { get; set; }
    }

    // Counts every Count/indexer read (a Count read triggers the PDH sample in the real list).
    private class CountingList : IReadOnlyList<IPhysicalDisk>
    {
        private readonly List<IPhysicalDisk> _items = new();
        public CountingList(params IPhysicalDisk[] items) => _items.AddRange(items);
        public int Reads { get; private set; }
        public int Count { get { Reads++; return _items.Count; } }
        public IPhysicalDisk this[int index] { get { Reads++; return _items[index]; } }
        public IEnumerator<IPhysicalDisk> GetEnumerator() { Reads++; return _items.GetEnumerator(); }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class GatedList : CountingList, IReadyGate
    {
        public GatedList(params IPhysicalDisk[] items) : base(items) { }
        public bool IsReady { get; set; }
    }

    private static ITelemetryProvider Make(IReadOnlyList<IPhysicalDisk> list, Func<string, string?>? reader)
    {
        var ctor = typeof(PhysicalDiskProvider).GetConstructor(
            new[] { typeof(IReadOnlyList<IPhysicalDisk>), typeof(Func<string, string?>) });
        Assert.True(ctor != null, "PhysicalDiskProvider(IReadOnlyList<IPhysicalDisk>, Func<string,string?>) ctor missing (T11b seam)");
        return (ITelemetryProvider)ctor!.Invoke(new object?[] { list, reader });
    }

    [Theory]
    [InlineData("true")]
    [InlineData("TRUE")]
    public void Hidden_Returns_Null_For_Both_Keys_And_Reads_No_List(string setting)
    {
        var list = new CountingList(new FakeDisk());
        var p = Make(list, k => k == "telemetry.hideDisks" ? setting : null);
        Assert.Null(p.Read("disk.temp", "1"));
        Assert.Null(p.Read("disk.activity", "1"));
        Assert.Equal(0, list.Reads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("FALSE")]
    [InlineData("yes")]
    public void NotHidden_Reads_Normally(string? setting)
    {
        var list = new CountingList(new FakeDisk());
        var p = Make(list, _ => setting);
        Assert.Equal(35.0, p.Read("disk.temp", "1"));
        Assert.Equal(12.5, p.Read("disk.activity", "1"));
        Assert.True(list.Reads > 0);
    }

    [Fact]
    public void Null_Reader_Reads_Normally()
    {
        var p = Make(new CountingList(new FakeDisk()), null);
        Assert.Equal(35.0, p.Read("disk.temp", "1"));
    }

    [Fact]
    public void OneArg_Ctor_Unchanged()
    {
        var p = new PhysicalDiskProvider(new CountingList(new FakeDisk()));
        Assert.Equal(35.0, p.Read("disk.temp", "1"));
    }

    [Fact]
    public void Live_Toggle_Both_Ways_On_One_Instance()
    {
        string? v = "true";
        var p = Make(new CountingList(new FakeDisk()), _ => v);
        Assert.Null(p.Read("disk.temp", "1"));
        v = "false";
        Assert.Equal(35.0, p.Read("disk.temp", "1"));
        v = "true";
        Assert.Null(p.Read("disk.temp", "1"));
    }

    [Fact]
    public void Reenable_First_Read_Is_NotReady_Then_Value()
    {
        var list = new GatedList(new FakeDisk()) { IsReady = false };
        string? v = "true";
        var p = Make(list, _ => v);
        Assert.Null(p.Read("disk.temp", "1"));
        Assert.Equal(0, list.Reads);
        v = "false";
        Assert.Same(TelemetryReadSignal.NotReady, p.Read("disk.temp", "1"));
        list.IsReady = true;
        Assert.Equal(35.0, p.Read("disk.temp", "1"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("x")]
    public void Hidden_Bad_Sub_Is_Null_No_Exception(string sub)
    {
        var p = Make(new CountingList(new FakeDisk()), _ => "true");
        Assert.Null(p.Read("disk.temp", sub));
        Assert.Null(p.Read("disk.activity", sub));
    }

    // SensorSettingReader (private static in DeviceRuntimeComposer) must map JSON bool -> "true"/"false".
    private static Func<string, string?> Reader(string json, out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "hidedisks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), json);
        var t = typeof(OpenTurzx.App.Shell.ShellPaths).Assembly.GetType("OpenTurzx.App.Shell.DeviceRuntimeComposer");
        Assert.NotNull(t);
        var m = t!.GetMethod("SensorSettingReader", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(m);
        return (Func<string, string?>)m!.Invoke(null, new object[] { dir })!;
    }

    [Theory]
    [InlineData("{\"telemetry\":{\"hideDisks\":true}}", "true")]
    [InlineData("{\"telemetry\":{\"hideDisks\":false}}", "false")]
    public void SensorSettingReader_Maps_Json_Bool_To_String(string json, string expected)
    {
        var read = Reader(json, out var dir);
        try { Assert.Equal(expected, read("telemetry.hideDisks")); }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SensorSettingReader_String_Value_Still_Returned()
    {
        var read = Reader("{\"telemetry\":{\"netcard\":\"auto\"}}", out var dir);
        try { Assert.Equal("auto", read("telemetry.netcard")); }
        finally { Directory.Delete(dir, true); }
    }
}
