// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 GV2 ADLX seam (RED). Deterministic on any machine: no AMD hardware required.
[Collection("Adlx")]
public sealed class AdlxGpuDevicesTests : IDisposable
{
    // Shared ADLX holder is process-wide; every test must leave its refcount at 0.
    public void Dispose() => AdlxRefCount.AssertReleased();

    private const string Sys = @"C:\Windows\System32";

    [Fact]
    public void BuildLibraryPath_IsFullSystem32Path()
    {
        var p = AdlxGpuDevices.BuildLibraryPath(Sys);
        Assert.Equal(@"C:\Windows\System32\amdadlx64.dll", p);
        Assert.True(Path.IsPathFullyQualified(p));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\amdadlx64.dll", true)]
    [InlineData(@"c:\windows\system32\AMDADLX64.DLL", true)]
    [InlineData(@"C:\Windows\System32\..\Temp\amdadlx64.dll", false)]
    [InlineData(@"C:\Temp\amdadlx64.dll", false)]
    [InlineData(@"C:\Windows\System32\sub\amdadlx64.dll", false)]
    [InlineData(@"amdadlx64.dll", false)]
    [InlineData(@"\evil\share\amdadlx64.dll", false)]
    [InlineData(@"C:\Windows\System32\nvml.dll", false)]
    [InlineData("", false)]
    public void IsAllowedLibraryPath_OnlyAdlxDirectlyInSystem32(string path, bool expected) =>
        Assert.Equal(expected, AdlxGpuDevices.IsAllowedLibraryPath(path, Sys));

    [Fact]
    public void VendorLib_IsAmd()
    {
        using var d = new AdlxGpuDevices(Path.Combine(Path.GetTempPath(), "amdadlx64.dll"));
        Assert.Equal("amd", d.VendorLib);
    }

    [Fact]
    public void NonSystem32Path_IsRefused_NoThrow()
    {
        using var d = new AdlxGpuDevices(Path.Combine(Path.GetTempPath(), "amdadlx64.dll"));
        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
    }

    [Fact]
    public void MissingLibrary_NotLoaded_EmptyDevices_NoThrow()
    {
        using var d = new AdlxGpuDevices(Path.Combine(Environment.SystemDirectory, "no-such-adlx-" + Guid.NewGuid().ToString("N") + ".dll"));
        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
    }

    [Fact]
    public void Dispose_IsIdempotent_AndDevicesEmptyAfter()
    {
        var d = new AdlxGpuDevices(Path.Combine(Path.GetTempPath(), "amdadlx64.dll"));
        d.Dispose();
        d.Dispose();
        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
    }

    [RealGpuFact]
    public void DefaultCtor_NeverThrows_ValuesAreConsistent()
    {
        using var d = new AdlxGpuDevices();
        var devs = d.Devices;
        Assert.NotNull(devs);
        if (!d.IsLoaded) Assert.Empty(devs);
        foreach (var x in devs) Assert.Equal(0x1002, x.VendorId);
    }

    [Theory]
    [InlineData("1002", 0x1002)]
    [InlineData("13C0", 0x13C0)]
    [InlineData("0x73bf", 0x73BF)]
    [InlineData(" 13c0 ", 0x13C0)]
    [InlineData("", -1)]
    [InlineData(null, -1)]
    [InlineData("zz", -1)]
    [InlineData("123456789", -1)]
    public void ParseHexId_Cases(string? text, int expected) => Assert.Equal(expected, AdlxGpuDevices.ParseHexId(text));

    [Theory]
    [InlineData(51.0, 51000.0)]
    [InlineData(0.0, 0.0)]
    [InlineData(-1.0, null)]
    [InlineData(double.NaN, null)]
    public void WattsToMilliwatts_Cases(double w, double? expected) => Assert.Equal(expected, AdlxGpuDevices.WattsToMilliwatts(w));
}

// Real AMD driver probe: runs only when OPENTURZX_REAL_GPU=1 (same gate style as the corpus facts).
public sealed class RealGpuFactAttribute : FactAttribute
{
    public RealGpuFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("OPENTURZX_REAL_GPU") != "1") Skip = "OPENTURZX_REAL_GPU not set";
    }
}
