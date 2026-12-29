// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 2.2, 2.4, 3.2, 3.3 (RED). Real Windows OS seam smoke on this PC (no throw, plausible values), plus cpu.model
// provider behaviour with a fake IProcessorName. No window, no input, headless.
public sealed class OsSeamSmokeTests
{
    private sealed class FakeProcessorName : IProcessorName
    {
        public string? Name { get; set; }
        public string? Read() => Name;
    }

    private sealed class FakeTime : ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class ImmediateScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            try { return new Done(provider.Read(key, sub), null); }
            catch (Exception e) { return new Done(null, e); }
        }

        private sealed class Done : IReadTicket
        {
            public Done(object? value, Exception? fault) { Value = value; Fault = fault; }
            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault { get; }
        }
    }

    // P-NET physical memory (GlobalMemoryStatusEx).
    [Fact]
    public void WindowsRamInfo_TotalPositiveAndAvailableWithinTotal()
    {
        IRamInfo ram = new WindowsRamInfo();

        Assert.True(ram.TotalMb > 0);
        Assert.InRange(ram.AvailableMb, 1, ram.TotalMb);
    }

    // P-NET DriveInfo: at least one ready fixed drive with TotalBytes > FreeBytes >= 0; letter without colon.
    [Fact]
    public void WindowsDriveSource_ReportsReadyDriveWithSaneSpace()
    {
        IReadOnlyList<IDriveInfo> drives = new WindowsDriveSource().GetDrives();
        var ready = drives.Where(d => d.IsReady && d.TotalBytes > d.FreeBytes && d.FreeBytes >= 0).ToList();

        Assert.NotEmpty(ready);
        Assert.All(ready, d => Assert.Matches("^[A-Za-z]$", d.Letter));
        Assert.Contains(ready, d => d.Letter.Equals("C", StringComparison.OrdinalIgnoreCase));
    }

    // S17 internal-drive selection on the real OS: C: resolves to a non-USB internal bus and is selected.
    [Fact]
    public void WindowsDriveCandidate_ResolvesSystemDriveToInternalBus()
    {
        string os = System.IO.Path.GetPathRoot(Environment.SystemDirectory)!.Substring(0, 1).ToUpperInvariant();
        var c = new WindowsDriveCandidate(new System.IO.DriveInfo(os));
        var disks = c.ResolveDisks();
        Assert.NotEmpty(disks);
        Assert.All(disks, d => Assert.NotEqual(DiskBusType.Usb, d.Bus));
        Assert.All(disks, d => Assert.NotEqual(DiskBusType.Unknown, d.Bus));
        Assert.Contains(os, InternalDrives.Select(new IInternalDriveCandidate[] { c }, os, 4).Letters);
        Assert.Contains(os, WindowsInternalDrives.Letters());
    }

    // P-NET NetworkInterface IPv4 statistics: loopback flagged; counters >= 0 and non-decreasing over 200 ms.
    [Fact]
    public void WindowsNetInterfaces_LoopbackFlaggedAndCountersNonDecreasing()
    {
        INetInterfaces net = new WindowsNetInterfaces();
        IReadOnlyList<INetInterface> first = net.Interfaces;

        Assert.NotEmpty(first);
        Assert.Contains(first, i => i.IsLoopback);
        Assert.All(first, i => Assert.True(i.BytesSent >= 0 && i.BytesReceived >= 0));

        Thread.Sleep(200);
        IReadOnlyList<INetInterface> second = net.Interfaces;
        foreach (INetInterface a in first)
        {
            INetInterface? b = second.FirstOrDefault(x => x.Name == a.Name);
            Assert.NotNull(b);
            Assert.True(b!.BytesSent >= a.BytesSent, $"BytesSent decreased on {a.Name}");
            Assert.True(b.BytesReceived >= a.BytesReceived, $"BytesReceived decreased on {a.Name}");
        }
    }

    // cpu.model source: registry processor name (S06 3.2).
    [Fact]
    public void RegistryProcessorName_ReturnsNonEmptyName()
    {
        string? name = new RegistryProcessorName().Read();

        Assert.NotNull(name);
        Assert.False(string.IsNullOrWhiteSpace(name));
    }

    // cpu.model whitespace normalisation: trim, collapse interior space runs.
    [Fact]
    public void CpuModel_TrimsAndCollapsesSpaceRuns()
    {
        var cpu = new CpuModelProvider(new FakeProcessorName { Name = "  Intel(R)  Core(TM)   i7 " });

        Assert.Equal("Intel(R) Core(TM) i7", cpu.Read("cpu.model", ""));
    }

    // cpu.model: no admin, no ring-0; cpu.model matches the catalogue row. cpu.model.full is the internal
    // S24 full-name key (no catalogue row, intentional change per docs/work-notes/s24-tooltips-plan.md Brief A).
    [Fact]
    public void CpuModel_SafeClassAndKeyMatchCatalogue()
    {
        var cpu = new CpuModelProvider(new FakeProcessorName { Name = "X" });
        TelemetryRow? row = TelemetryCatalogue.FindByNeutralId("cpu.model");

        Assert.NotNull(row);
        Assert.False(cpu.IsRing0);
        Assert.False(cpu.NeedsAdmin);
        Assert.True(cpu.Probe().Available);
        Assert.Equal(new[] { row!.NeutralId, "cpu.model.full" }, cpu.Keys.Select(k => k.Key).ToArray());
    }

    // S06 3.3: cpu.model is served through the engine with SafeMode true (not ring-0).
    [Fact]
    public void CpuModel_ServedInSafeModeThroughEngine()
    {
        var cpu = new CpuModelProvider(new FakeProcessorName { Name = "Test CPU" });
        using var engine = new TelemetryEngine(new FakeTime(), new ImmediateScheduler(), new ITelemetryProvider[] { cpu },
            new TelemetryEngineOptions(SafeMode: true));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.model") });

        engine.Tick();

        Assert.Equal(TelemetryStatus.Ok, engine.Get("cpu.model").Status);
        Assert.Equal("Test CPU", engine.Get("cpu.model").Value);
    }
}
