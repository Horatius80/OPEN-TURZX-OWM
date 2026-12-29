// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;
using Xunit.Abstractions;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 GV1 NVML seam (RED). Deterministic on any machine: no NVIDIA hardware required.
public sealed class NvmlGpuDevicesTests
{
    private const string Sys = @"C:\Windows\System32";

    private readonly ITestOutputHelper _output;

    public NvmlGpuDevicesTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void BuildLibraryPath_IsFullSystem32Path()
    {
        var p = NvmlGpuDevices.BuildLibraryPath(Sys);
        Assert.Equal(@"C:\Windows\System32\nvml.dll", p);
        Assert.True(Path.IsPathFullyQualified(p));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\nvml.dll", true)]
    [InlineData(@"c:\windows\system32\NVML.DLL", true)]
    [InlineData(@"C:\Windows\System32\..\Temp\nvml.dll", false)]
    [InlineData(@"C:\Temp\nvml.dll", false)]
    [InlineData(@"C:\Windows\System32\sub\nvml.dll", false)]
    [InlineData(@"nvml.dll", false)]
    [InlineData(@"\evil\share\nvml.dll", false)]
    [InlineData(@"C:\Windows\System32\other.dll", false)]
    [InlineData("", false)]
    public void IsAllowedLibraryPath_OnlyNvmlDirectlyInSystem32(string path, bool expected) =>
        Assert.Equal(expected, NvmlGpuDevices.IsAllowedLibraryPath(path, Sys));

    [Fact]
    public void NonSystem32Path_IsRefused_NoThrow()
    {
        using var d = new NvmlGpuDevices(Path.Combine(Path.GetTempPath(), "nvml.dll"));
        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
    }

    [Fact]
    public void MissingLibrary_NotLoaded_EmptyDevices_NoThrow()
    {
        using var d = new NvmlGpuDevices(Path.Combine(Environment.SystemDirectory, "no-such-nvml-" + Guid.NewGuid().ToString("N") + ".dll"));
        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndDevicesEmptyAfter()
    {
        var d = new NvmlGpuDevices(Path.Combine(Path.GetTempPath(), "nvml.dll"));
        d.Dispose();
        d.Dispose();
        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
    }

    [Fact]
    public void DefaultCtor_NeverThrows_ValuesAreConsistent()
    {
        using var d = new NvmlGpuDevices();
        var devs = d.Devices;
        Assert.NotNull(devs);
        if (!d.IsLoaded) Assert.Empty(devs);
        foreach (var x in devs) Assert.Equal(0x10DE, x.VendorId);
        foreach (var x in devs)
        {
            _output.WriteLine($"device 0x{x.DeviceId:X4} VoltageV={x.VoltageV?.ToString("F6") ?? "null"}");
            if (x.VoltageV is { } v) Assert.InRange(v, 0.2, 2.0);
        }
    }

    [Theory]
    [InlineData(0UL, null)]
    [InlineData(950000UL, 0.95)]
    [InlineData(3000000UL, 3.0)]
    [InlineData(3000001UL, null)]
    [InlineData(ulong.MaxValue, null)]
    public void ToVolts_ConvertsMicrovolts(ulong microvolts, double? expected) =>
        Assert.Equal(expected, NvApiGpuVoltage.ToVolts(microvolts));

    [Fact]
    public void ReadVoltageV_SelectsGpuByPciBus_NotByIndex()
    {
        using var v = new NvApiGpuVoltage(new FakeNvApi((1, 800000UL), (7, 950000UL)));
        Assert.Equal(0.95, v.ReadVoltageV(7));
        Assert.Equal(0.8, v.ReadVoltageV(1));
    }

    [Fact]
    public void ReadVoltageV_BusMismatch_EmptyEnum_NullBusId_DuplicateBus_NullVoltage_AreNull()
    {
        using var mismatch = new NvApiGpuVoltage(new FakeNvApi((1, 800000UL)));
        Assert.Null(mismatch.ReadVoltageV(2));
        using var empty = new NvApiGpuVoltage(new FakeNvApi());
        Assert.Null(empty.ReadVoltageV(1));
        using var noBus = new NvApiGpuVoltage(new FakeNvApi((null, 800000UL)));
        Assert.Null(noBus.ReadVoltageV(0));
        using var duplicate = new NvApiGpuVoltage(new FakeNvApi((1, 800000UL), (1, 900000UL)));
        Assert.Null(duplicate.ReadVoltageV(1));
        using var noVolt = new NvApiGpuVoltage(new FakeNvApi((1, null)));
        Assert.Null(noVolt.ReadVoltageV(1));
    }

    [Fact]
    public void ReadVoltageV_ThrowingCalls_OrNullCalls_AreNull()
    {
        using var throwing = new NvApiGpuVoltage(new FakeNvApi((1, 800000UL)) { Throw = true });
        Assert.Null(throwing.ReadVoltageV(1));
        using var none = new NvApiGpuVoltage(null);
        Assert.Null(none.ReadVoltageV(1));
    }

    [Fact]
    public void Open_MissingLibrary_ReadsNull_NoThrow()
    {
        using var v = NvApiGpuVoltage.Open(Path.Combine(Environment.SystemDirectory, "no-such-nvapi-" + Guid.NewGuid().ToString("N") + ".dll"));
        Assert.Null(v.ReadVoltageV(1));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\nvapi64.dll", true)]
    [InlineData(@"c:\windows\system32\NVAPI64.DLL", true)]
    [InlineData(@"C:\Windows\System32\..\Temp\nvapi64.dll", false)]
    [InlineData(@"C:\Temp\nvapi64.dll", false)]
    [InlineData(@"nvapi64.dll", false)]
    [InlineData(@"C:\Windows\System32\nvml.dll", false)]
    [InlineData("", false)]
    public void NvApi_IsAllowedLibraryPath_OnlyNvapiDirectlyInSystem32(string path, bool expected) =>
        Assert.Equal(expected, NvApiGpuVoltage.IsAllowedLibraryPath(path, Sys));

    [Fact]
    public void NvApi_BuildLibraryPath_IsFullSystem32Path() =>
        Assert.Equal(@"C:\Windows\System32\nvapi64.dll", NvApiGpuVoltage.BuildLibraryPath(Sys));

    [Fact]
    public void NvApi_Dispose_DisposesCallsOnce_AndReadsNullAfter()
    {
        var fake = new FakeNvApi((1, 800000UL));
        var v = new NvApiGpuVoltage(fake);
        v.Dispose();
        v.Dispose();
        Assert.Equal(1, fake.DisposeCount);
        Assert.Null(v.ReadVoltageV(1));
    }

    private sealed class FakeNvApi : INvApiCalls
    {
        private readonly (uint? Bus, ulong? Microvolts)[] _gpus;

        public FakeNvApi(params (uint? Bus, ulong? Microvolts)[] gpus) => _gpus = gpus;

        public bool Throw { get; init; }

        public int DisposeCount { get; private set; }

        public IReadOnlyList<nint> EnumGpus()
        {
            if (Throw) throw new InvalidOperationException("fake");
            var handles = new nint[_gpus.Length];
            for (var i = 0; i < handles.Length; i++) handles[i] = i + 1;
            return handles;
        }

        public uint? BusId(nint gpu) => _gpus[(int)gpu - 1].Bus;

        public ulong? CoreMicrovolts(nint gpu) => _gpus[(int)gpu - 1].Microvolts;

        public void Dispose() => DisposeCount++;
    }
}
