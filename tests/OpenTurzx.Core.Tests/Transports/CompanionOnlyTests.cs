// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 A7 companion-only (CEO decision 2026-11-14): CA88 companion present, display 0525:A4A7 absent.
// Original behaviour: no writes at all, keep scanning. UI state after 60 s (see App.Tests).
// Adapted S29 / S30 / S32: they assert NO write. S31: display appearing later connects normally.
public class CompanionOnlyTests
{
    private static readonly TimeSpan Tick2s = TimeSpan.FromSeconds(2);

    private static SerialPortEntry Ca88() => new("COM3", @"USB\VID_1A86&PID_CA88\5&1A2B3C&0&2");
    private static SerialPortEntry A4A7() => new("COM8", @"USB\VID_0525&PID_A4A7\CT88INCH");

    [Fact]
    public async Task A7_S29_S30_CompanionOnly_NoWriteOrOpen_OverFiveMinutesOfFakeTicks_AndNoWriteAtExit()
    {
        var serial = new MutableSerial(Ca88());
        var discovery = new DeviceDiscovery(new FakeUsb(), serial, new FakeHid());
        var now = DateTimeOffset.Parse("2026-11-14T00:00:00Z");
        var scheduler = new FakeScheduler();
        var created = new List<DeviceCandidate>();
        var writes = new List<string>();
        var runtime = new DeviceRuntime(
            () => discovery.Scan(),
            c => { created.Add(c); return new RecordingLink(writes); },
            scheduler,
            new DeviceRuntimeOptions { RescanInterval = Tick2s, Clock = () => now });

        runtime.StartDiscovery();
        for (int i = 0; i < 150; i++) // 150 x 2 s = 5 min of fake ticks
        {
            now = now.Add(Tick2s);
            scheduler.Fire();
        }

        Assert.Empty(created);
        Assert.Empty(writes);
        Assert.Empty(runtime.Devices);

        await runtime.ReleaseAsync(forceOff: true, CancellationToken.None);
        Assert.Empty(writes);
        Assert.Empty(created);
    }

    [Fact]
    public void T1300_CompanionOnly_DelayPassesBetweenScans_RaisesDevicesChanged()
    {
        var discovery = new DeviceDiscovery(new FakeUsb(), new MutableSerial(Ca88()), new FakeHid());
        var now = DateTimeOffset.Parse("2026-11-14T00:00:00Z");
        var scheduler = new FakeScheduler();
        var runtime = new DeviceRuntime(
            () => discovery.Scan(),
            c => new RecordingLink(new List<string>()),
            scheduler,
            new DeviceRuntimeOptions { RescanInterval = Tick2s, Clock = () => now });
        int changes = 0;
        runtime.DevicesChanged += () => changes++;
        runtime.StartDiscovery();
        Assert.False(runtime.CompanionOnly);
        Assert.Equal(0, changes);

        now = now.AddSeconds(61);
        scheduler.Fire();
        scheduler.Fire();

        Assert.True(runtime.CompanionOnly);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void A7_CompanionOnly_Condition_FalseBefore60s_TrueAfter60s()
    {
        var serial = new MutableSerial(Ca88());
        var discovery = new DeviceDiscovery(new FakeUsb(), serial, new FakeHid());
        var now = DateTimeOffset.Parse("2026-11-14T00:00:00Z");
        var scheduler = new FakeScheduler();
        var runtime = new DeviceRuntime(
            () => discovery.Scan(),
            c => new RecordingLink(new List<string>()),
            scheduler,
            new DeviceRuntimeOptions { RescanInterval = Tick2s, Clock = () => now });

        runtime.StartDiscovery();
        Assert.True(discovery.CompanionPresent);

        Assert.False(runtime.CompanionOnly); // t = 0 s

        for (int i = 0; i < 29; i++) { now = now.Add(Tick2s); scheduler.Fire(); } // t = 58 s
        Assert.False(runtime.CompanionOnly);

        now = now.Add(Tick2s); scheduler.Fire();                                 // t = 60 s
        Assert.True(runtime.CompanionOnly);
    }

    [Fact]
    public void A7_CompanionOnly_Condition_ClearsWhenDisplayAppears_AndDisplayConnectsNormally()
    {
        var serial = new MutableSerial(Ca88());
        var discovery = new DeviceDiscovery(new FakeUsb(), serial, new FakeHid());
        var now = DateTimeOffset.Parse("2026-11-14T00:00:00Z");
        var scheduler = new FakeScheduler();
        var writes = new List<string>();
        var created = new List<DeviceCandidate>();
        var links = new List<RecordingLink>();
        var runtime = new DeviceRuntime(
            () => discovery.Scan(),
            c => { created.Add(c); var l = new RecordingLink(writes); links.Add(l); return l; },
            scheduler,
            new DeviceRuntimeOptions { RescanInterval = Tick2s, Clock = () => now });

        runtime.StartDiscovery();
        for (int i = 0; i < 31; i++) { now = now.Add(Tick2s); scheduler.Fire(); } // t = 62 s
        Assert.True(runtime.CompanionOnly);

        serial.Set(Ca88(), A4A7());                                              // S31: display appears later
        now = now.Add(Tick2s); scheduler.Fire();

        Assert.False(runtime.CompanionOnly);
        Assert.Single(created);
        Assert.Equal(TransportChoice.Serial, created[0].Transport);
        Assert.Equal("COM8", created[0].Address);
        Assert.Single(links);
        Assert.Equal(1, links[0].OpenCount);
        Assert.Contains(runtime.Devices, d => d.State == DeviceRuntimeState.Connected);
        Assert.Empty(writes);
    }

    [Fact]
    public void A7_Scan_CA88_only_yields_no_candidates_but_reports_companion_present()
    {
        var discovery = new DeviceDiscovery(new FakeUsb(), new MutableSerial(Ca88()), new FakeHid());

        var found = discovery.Scan();

        Assert.Empty(found);
        Assert.True(discovery.CompanionPresent);
    }

    [Fact]
    public void A7_Scan_no_companion_and_no_display_reports_companion_absent()
    {
        var discovery = new DeviceDiscovery(new FakeUsb(), new MutableSerial(), new FakeHid());

        Assert.Empty(discovery.Scan());
        Assert.False(discovery.CompanionPresent);
    }

    private sealed class MutableSerial : ISerialPortEnumerator
    {
        private SerialPortEntry[] _items;
        public MutableSerial(params SerialPortEntry[] items) => _items = items;
        public void Set(params SerialPortEntry[] items) => _items = items;
        public IEnumerable<SerialPortEntry> Enumerate() => _items;
    }

    private sealed class FakeUsb : IUsbDeviceEnumerator
    {
        public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>();
    }

    private sealed class FakeHid : IHidEnumerator
    {
        public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>();
    }

    private sealed class FakeScheduler : IDeviceScheduler
    {
        // Keeps every registered schedule (DeviceRuntime registers the rescan and the 10 s busy recheck).
        private sealed class Job
        {
            public TimeSpan Period;
            public Action Tick = () => { };
            public bool Cancelled;
        }

        private readonly List<Job> _jobs = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Tick = tick };
            _jobs.Add(job);
            return new Handle(() => job.Cancelled = true);
        }

        // Fires the rescan schedule: the first live registration (StartDiscovery registers the rescan before the busy recheck).
        public void Fire()
        {
            Job? rescan = _jobs.FirstOrDefault(j => !j.Cancelled);
            rescan?.Tick();
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _off;
            public Handle(Action off) => _off = off;
            public void Dispose() => _off();
        }
    }

    private sealed class RecordingLink : IDeviceLink
    {
        private readonly List<string> _writes;
        public RecordingLink(List<string> writes) => _writes = writes;
        public int OpenCount { get; private set; }
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() { OpenCount++; return true; }
        public void Close() { }
        public bool SetBrightness(int percent) { _writes.Add("brightness"); return true; }
        public bool SetRotation(int degrees) { _writes.Add("rotation"); return true; }
        public bool PowerOff() { _writes.Add("poweroff"); return true; }
        public bool Wake() { _writes.Add("wake"); return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload) { _writes.Add("send"); return true; }
    }
}
