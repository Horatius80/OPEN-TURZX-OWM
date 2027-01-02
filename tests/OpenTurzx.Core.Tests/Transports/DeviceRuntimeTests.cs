// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 0 items 3, 4, 8; S02 sec 3.5; S08 2.3, 2.5, 5.5; S09 3.1. RED: DeviceRuntime is a throwing stub.
public class DeviceRuntimeTests
{
    private static readonly TimeSpan Rescan = TimeSpan.FromSeconds(2);

    private static DeviceCandidate Cand(string serial, string address, TransportChoice t = TransportChoice.Wch) =>
        new(t, 0x1234, 0x5678, serial, address);

    // Fake scheduler: Advance runs every due tick in due-time order.
    private sealed class FakeScheduler : IDeviceScheduler
    {
        private sealed class Job
        {
            public TimeSpan Period;
            public TimeSpan Due;
            public Action Tick = () => { };
            public bool Cancelled;
        }

        private readonly List<Job> _jobs = new();
        public TimeSpan Now { get; private set; } = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            var job = new Job { Period = period, Due = Now + period, Tick = tick };
            _jobs.Add(job);
            return new Handle(() => job.Cancelled = true);
        }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = Now + by;
            while (true)
            {
                Job? next = _jobs.Where(j => !j.Cancelled && j.Due <= end).OrderBy(j => j.Due).FirstOrDefault();
                if (next is null) break;
                Now = next.Due;
                next.Due += next.Period;
                next.Tick();
            }
            Now = end;
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _cancel;
            public Handle(Action cancel) => _cancel = cancel;
            public void Dispose() => _cancel();
        }
    }

    // Fake link: scripted Open results (true when script empty), call log, re-entrancy probe.
    // T764: also carries IDeviceIdentity (PanelName/RomVersion) so the runtime can expose the link panel name.
    private sealed class FakeLink : IDeviceLink, IVideoStopLink, IDeviceIdentity, IInitialBrightnessLink
    {
        public FakeLink(DeviceTransportKind kind, Queue<bool> script, Action? onOpen)
        {
            Kind = kind;
            _script = script;
            _onOpen = onOpen;
        }

        private readonly Queue<bool> _script;
        private readonly Action? _onOpen;

        public DeviceTransportKind Kind { get; }
        public int MinPeriodMs => 0;
        public List<string> Log { get; } = new();
        public int OpenCalls { get; private set; }
        public int OpenDepth { get; private set; }
        public int MaxOpenDepth { get; private set; }
        public string? PanelName { get; set; }
        public string? RomVersion => null;

        public void PresetBrightness(int percent) => Log.Add($"preset:{percent}");

        public bool Open()
        {
            OpenCalls++;
            Log.Add("open");
            OpenDepth++;
            MaxOpenDepth = Math.Max(MaxOpenDepth, OpenDepth);
            try
            {
                _onOpen?.Invoke();
                return _script.Count > 0 ? _script.Dequeue() : true;
            }
            finally
            {
                OpenDepth--;
            }
        }

        public void Close() => Log.Add("close");
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { Log.Add("poweroff"); return true; }
        public bool Wake() { Log.Add("wake"); return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload) { Log.Add("send"); return true; }
        public bool StopOk { get; set; } = true;
        public bool StopThrows { get; set; }
        public bool StopVideo()
        {
            Log.Add("stopvideo");
            if (StopThrows) throw new InvalidOperationException();
            return StopOk;
        }
    }

    // Scripted scan results; the last step repeats once the list is exhausted.
    private sealed class ScanScript
    {
        public List<IReadOnlyList<DeviceCandidate>> Steps { get; } = new();
        public int Calls { get; private set; }

        public IReadOnlyList<DeviceCandidate> Next()
        {
            int i = Calls;
            Calls++;
            if (Steps.Count == 0) return Array.Empty<DeviceCandidate>();
            return Steps[Math.Min(i, Steps.Count - 1)];
        }
    }

    // Test-side link registry. OpenScript is consulted when a link is created (before StartDiscovery).
    private sealed class LinkRegistry
    {
        public Dictionary<string, Queue<bool>> OpenScript { get; } = new();
        public Action? OnOpenForAll { get; set; }
        public Action<FakeLink>? OnCreate { get; set; }
        public Dictionary<string, List<FakeLink>> ByAddress { get; } = new();

        public IDeviceLink Create(DeviceCandidate c)
        {
            var script = OpenScript.TryGetValue(c.Address, out Queue<bool>? q) ? q : new Queue<bool>();
            var kind = c.Transport switch
            {
                TransportChoice.Wch => DeviceTransportKind.Wch,
                TransportChoice.Dev207 => DeviceTransportKind.Dev207,
                _ => DeviceTransportKind.Serial,
            };
            var link = new FakeLink(kind, script, OnOpenForAll);
            OnCreate?.Invoke(link);
            if (!ByAddress.TryGetValue(c.Address, out List<FakeLink>? list)) ByAddress[c.Address] = list = new List<FakeLink>();
            list.Add(link);
            return link;
        }

        public int Count(string address) => ByAddress.TryGetValue(address, out List<FakeLink>? l) ? l.Count : 0;
        public FakeLink First(string address) => ByAddress[address][0];
        public FakeLink Last(string address) => ByAddress[address][^1];
    }

    private static DeviceRuntime Make(ScanScript scan, LinkRegistry links, FakeScheduler sched) =>
        new(scan.Next, links.Create, sched, new DeviceRuntimeOptions { RescanInterval = Rescan });

    [Fact]
    public void StartDiscovery_first_scan_creates_one_link_per_candidate_and_connects()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-1", "addr-a") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        Assert.Equal(1, scan.Calls);
        Assert.Equal(1, links.Count("addr-a"));
        Assert.Equal(1, links.First("addr-a").OpenCalls);
        DeviceRuntimeEntry entry = Assert.Single(rt.Devices);
        Assert.Equal(DeviceRuntimeState.Connected, entry.State);
        Assert.False(string.IsNullOrEmpty(entry.Name));
    }

    [Fact]
    public void Connect_failure_sets_Reconnecting_and_retries_on_next_tick()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-2", "addr-f") });
        var links = new LinkRegistry();
        links.OpenScript["addr-f"] = new Queue<bool>(new[] { false, true });
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        Assert.Equal(DeviceRuntimeState.Reconnecting, rt.Devices.Single().State);
        Assert.Equal(1, links.First("addr-f").OpenCalls);

        sched.Advance(Rescan);

        Assert.Equal(2, links.First("addr-f").OpenCalls);
        Assert.Equal(1, links.Count("addr-f"));
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
    }

    [Fact]
    public void Connect_never_runs_more_than_one_concurrent_open_per_device()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-4", "addr-c") });
        var links = new LinkRegistry();
        links.OpenScript["addr-c"] = new Queue<bool>(new[] { false, true });
        var sched = new FakeScheduler();
        int nested = 0;
        // A tick firing while Open is still running (re-entrant) must not start a second Open.
        links.OnOpenForAll = () =>
        {
            if (nested++ == 0) sched.Advance(Rescan);
        };
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        sched.Advance(Rescan);

        FakeLink link = links.First("addr-c");
        Assert.Equal(1, link.MaxOpenDepth);
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
        int opensAfterConnected = link.OpenCalls;
        sched.Advance(Rescan);
        Assert.Equal(opensAfterConnected, link.OpenCalls);
    }

    [Fact]
    public void Candidate_disappears_on_rescan_closes_link_and_removes_device_then_reappears_with_new_link()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-5", "addr-d") });
        scan.Steps.Add(Array.Empty<DeviceCandidate>());
        scan.Steps.Add(new[] { Cand("SER-5", "addr-d") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        FakeLink first = links.First("addr-d");

        sched.Advance(Rescan);
        Assert.Empty(rt.Devices);
        Assert.Equal(1, first.Log.Count(s => s == "close"));

        sched.Advance(Rescan);
        Assert.Equal(2, links.Count("addr-d"));
        FakeLink second = links.Last("addr-d");
        Assert.NotSame(first, second);
        Assert.Equal(1, second.OpenCalls);
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
    }

    [Fact]
    public void Two_candidates_get_independent_links_and_one_failure_does_not_affect_the_other()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-6", "addr-x"), Cand("SER-7", "addr-y", TransportChoice.Serial) });
        var links = new LinkRegistry();
        links.OpenScript["addr-x"] = new Queue<bool>(new[] { false });
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        Assert.Equal(1, links.Count("addr-x"));
        Assert.Equal(1, links.Count("addr-y"));
        Assert.NotSame(links.First("addr-x"), links.First("addr-y"));
        DeviceRuntimeEntry x = rt.Devices.Single(d => d.Id.Contains("SER-6"));
        DeviceRuntimeEntry y = rt.Devices.Single(d => d.Id.Contains("SER-7"));
        Assert.Equal(DeviceRuntimeState.Reconnecting, x.State);
        Assert.Equal(DeviceRuntimeState.Connected, y.State);
        Assert.Equal(1, links.First("addr-y").OpenCalls);
    }

    [Fact]
    public async Task ReleaseAsync_forceOff_powers_off_then_closes_every_link()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-10", "addr-r1"), Cand("SER-11", "addr-r2", TransportChoice.Serial) });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        await rt.ReleaseAsync(forceOff: true, CancellationToken.None);

        foreach (string addr in new[] { "addr-r1", "addr-r2" })
        {
            FakeLink l = links.First(addr);
            int off = l.Log.IndexOf("poweroff");
            int close = l.Log.IndexOf("close");
            Assert.True(off >= 0, $"{addr}: PowerOff not called");
            Assert.True(close > off, $"{addr}: Close must follow PowerOff");
        }
    }

    [Fact]
    public void StopPipeline_stops_rescan_ticks()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-12", "addr-s") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        int before = scan.Calls;
        Assert.Equal(1, before);

        rt.StopPipeline();
        sched.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(before, scan.Calls);
        Assert.Equal(1, links.Count("addr-s"));
    }

    [Fact]
    public void Stable_id_is_transport_plus_serial_and_survives_address_change_on_rescan()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-13", "usb-old") });
        scan.Steps.Add(new[] { Cand("SER-13", "usb-new") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        string before = rt.Devices.Single().Id;
        Assert.False(string.IsNullOrEmpty(before));
        Assert.Contains("SER-13", before);

        sched.Advance(Rescan);

        Assert.Equal(before, rt.Devices.Single().Id);
        Assert.True(rt.TryGetLink(before, out IDeviceLink moved));
        Assert.Same(Assert.Single(links.ByAddress["usb-new"]), moved);
    }

    [Fact]
    public void Stable_id_falls_back_to_address_when_serial_is_empty()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("", "COM3", TransportChoice.Serial), Cand("", "COM4", TransportChoice.Serial) });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        List<string> ids = rt.Devices.Select(d => d.Id).ToList();

        Assert.Equal(2, ids.Count);
        Assert.Equal(2, ids.Distinct().Count());
        Assert.Contains(ids, id => id.Contains("COM3"));
        Assert.Contains(ids, id => id.Contains("COM4"));
    }

    // S02 sec 4.2 P1 (RED): plain release (forceOff false) sends no brightness 0 and no power off on any transport.
    [Fact]
    public async Task PR1_ReleaseAsync_PlainExit_NoBrightnessZeroNoPowerOff_AllTransports()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false);

        await rt.ReleaseAsync(false, CancellationToken.None);

        foreach (string addr in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(addr);
            Assert.DoesNotContain("brightness:0", link.Log);
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
    }

    // S02 sec 4.2 P-T2 (RED): exit-and-turn-off with sleepMode on sends no power off.
    [Fact]
    public async Task PT2_ReleaseAsync_ForceOffTrue_SleepModeOn_NoPowerOff()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: true);

        await rt.ReleaseAsync(true, CancellationToken.None);

        foreach (string addr in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(addr);
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
    }

    // S21g (RED a): compat start on, exit-and-turn-off: no power off on any link; brightness 0 and close still run.
    [Fact]
    public async Task S21g_ForceOffTrue_CompatStartOn_NoPowerOff_BrightnessZeroAndCloseStillRun()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false, compatStartLookup: () => true);

        await rt.ReleaseAsync(true, CancellationToken.None);

        foreach (string address in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(address);
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
        LogIndexOrFail(links.First("ADDR-W").Log, "brightness:0");
        LogIndexOrFail(links.First("ADDR-D").Log, "brightness:0");
    }

    // S21g (b): compat start off, sleepMode off: exit-and-turn-off still powers off every link (existing behaviour).
    [Fact]
    public async Task S21g_ForceOffTrue_CompatStartOff_SleepOff_PowerOffSentOnEveryLink()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false, compatStartLookup: () => false);

        await rt.ReleaseAsync(true, CancellationToken.None);

        foreach (string address in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(address);
            LogIndexOrFail(link.Log, "poweroff");
            Assert.Equal("close", link.Log[^1]);
        }
    }

    // S21g (c): plain exit with compat start on sends nothing (existing behaviour).
    [Fact]
    public async Task S21g_ForceOffFalse_CompatStartOn_NothingSent()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false, compatStartLookup: () => true);

        await rt.ReleaseAsync(false, CancellationToken.None);

        foreach (string address in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(address);
            Assert.DoesNotContain("brightness:0", link.Log);
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
    }

    // S21g (d): compat lookup is read at use, so a flip after construction is honoured on ReleaseAsync.
    [Fact]
    public async Task S21g_CompatStartLookup_ReadAtUse_FlipAfterConstructionIsHonoured()
    {
        bool compat = false;
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false, compatStartLookup: () => compat);
        compat = true;

        await rt.ReleaseAsync(true, CancellationToken.None);

        foreach (string address in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(address);
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
    }

    private static int Stops(FakeLink l) => l.Log.Count(e => e == "stopvideo");

    [Fact]
    public void T105a_Connect_Wch_SendsStopVideoOnce_AfterOpen()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
        var links = new LinkRegistry();
        DeviceRuntime rt = Make(scan, links, new FakeScheduler());

        rt.StartDiscovery();

        FakeLink l = links.First("ADDR-W");
        Assert.Equal(new[] { "open", "stopvideo" }, l.Log);
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
    }

    [Fact]
    public void T105b_OpenFails_NoStopVideo_ReopenOk_OneStopVideo()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
        var links = new LinkRegistry();
        links.OpenScript["ADDR-W"] = new Queue<bool>(new[] { false, true });
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        Assert.Equal(0, Stops(links.First("ADDR-W")));

        sched.Advance(Rescan);

        Assert.Equal(1, Stops(links.First("ADDR-W")));
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
    }

    [Fact]
    public async Task T105c_ConnectPlusReleaseStop_BeforeClose()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false);

        await rt.ReleaseAsync(false, CancellationToken.None);

        FakeLink w = links.First("ADDR-W");
        Assert.Equal(2, Stops(w));
        Assert.Equal("close", w.Log[^1]);
        Assert.Equal(new[] { "open", "stopvideo", "stopvideo", "close" }, w.Log);
    }

    [Fact]
    public async Task T105d_Release_ForceOff_StopVideoBeforeBrightnessZeroAndPowerOff()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false);

        await rt.ReleaseAsync(true, CancellationToken.None);

        FakeLink w = links.First("ADDR-W");
        Assert.Equal(2, Stops(w));
        int exitStop = w.Log.LastIndexOf("stopvideo");
        Assert.True(exitStop < LogIndexOrFail(w.Log, "brightness:0"), string.Join(",", w.Log));
        Assert.True(exitStop < LogIndexOrFail(w.Log, "poweroff"), string.Join(",", w.Log));
        Assert.Equal("close", w.Log[^1]);
    }

    [Fact]
    public async Task T105e_Serial_And_207_NeverStopVideo()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false);

        await rt.ReleaseAsync(true, CancellationToken.None);

        Assert.Equal(0, Stops(links.First("ADDR-D")));
        Assert.Equal(0, Stops(links.First("COM9")));
    }

    [Fact]
    public async Task T105f_StopVideoFalseOrThrows_ConnectAndCloseStillHappen()
    {
        foreach (bool throws in new[] { false, true })
        {
            var scan = new ScanScript();
            scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
            var links = new LinkRegistry();
            links.OnCreate = l => { l.StopOk = false; l.StopThrows = throws; };
            DeviceRuntime rt = Make(scan, links, new FakeScheduler());

            rt.StartDiscovery();
            Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);

            await rt.ReleaseAsync(true, CancellationToken.None);

            FakeLink w = links.First("ADDR-W");
            Assert.Equal(2, Stops(w));
            Assert.Contains("brightness:0", w.Log);
            Assert.Contains("poweroff", w.Log);
            Assert.Equal("close", w.Log[^1]);
        }
    }

    [Fact]
    public async Task T105g_NotConnectedSlot_Release_NoStopVideo()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
        var links = new LinkRegistry();
        links.OpenScript["ADDR-W"] = new Queue<bool>(new[] { false });
        DeviceRuntime rt = Make(scan, links, new FakeScheduler());
        rt.StartDiscovery();
        Assert.Equal(DeviceRuntimeState.Reconnecting, rt.Devices.Single().State);

        await rt.ReleaseAsync(true, CancellationToken.None);

        Assert.Equal(0, Stops(links.First("ADDR-W")));
    }

    private sealed class ForeignProbe : IForeignOwnerProbe
    {
        public bool Owned;
        public bool IsPanelOwnedByOther() => Owned;
    }

    private sealed class NoSeamWchLink : IDeviceLink
    {
        public List<string> Log { get; } = new();
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public bool Open() { Log.Add("open"); return true; }
        public void Close() => Log.Add("close");
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { Log.Add("poweroff"); return true; }
        public bool Wake() { Log.Add("wake"); return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload) { Log.Add("send"); return true; }
    }

    private static string ReadAllLogs(string dir) =>
        string.Concat(Directory.GetFiles(dir, "*.log").Select(File.ReadAllText));

    // T105 phase-gate gap (a): Connected -> Busy (foreign owner) -> successful reopen = 2 stopvideo total.
    // Connected->Reconnecting has no product transition; the Busy recheck is the reachable reopen path.
    [Fact]
    public void T105h_ConnectedThenBusyThenReopen_TwoStopVideoTotal()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        var probe = new ForeignProbe();
        var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions { RescanInterval = Rescan, ForeignOwnerProbe = probe });
        rt.StartDiscovery();
        Assert.Equal(1, Stops(links.First("ADDR-W")));

        // Owner probe runs on the Busy tick (10 s), which yields the connected handle without any exit command.
        probe.Owned = true;
        sched.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(DeviceRuntimeState.Busy, rt.Devices.Single().State);
        Assert.Equal(1, Stops(links.First("ADDR-W")));

        probe.Owned = false;
        sched.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
        Assert.Equal(2, links.Count("ADDR-W") == 1 ? Stops(links.First("ADDR-W")) : Stops(links.First("ADDR-W")) + Stops(links.Last("ADDR-W")));
    }

    // T105 phase-gate gap (c): two WCH devices -> one stopvideo each on connect.
    [Fact]
    public void T105i_TwoWchDevices_OneStopVideoEach()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W"), Cand("W2", "ADDR-W2") });
        var links = new LinkRegistry();
        DeviceRuntime rt = Make(scan, links, new FakeScheduler());

        rt.StartDiscovery();

        Assert.Equal(2, rt.Devices.Count());
        Assert.Equal(1, Stops(links.First("ADDR-W")));
        Assert.Equal(1, Stops(links.First("ADDR-W2")));
    }

    // T105 phase-gate gap (b): a device dropped by the scan gets no stopvideo (its link is only closed).
    [Fact]
    public void T105j_LostDevice_NoStopVideo_LinkClosedOnly()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
        scan.Steps.Add(Array.Empty<DeviceCandidate>());
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);
        rt.StartDiscovery();
        FakeLink l = links.First("ADDR-W");
        Assert.Equal(1, Stops(l));

        sched.Advance(Rescan);

        Assert.Empty(rt.Devices);
        Assert.Equal(1, Stops(l));
        Assert.Equal("close", l.Log[^1]);
    }

    // T105 phase-gate gap (d): Kind=Wch link without the IVideoStopLink seam connects, releases and closes without error.
    [Fact]
    public async Task T105k_WchLinkWithoutSeam_ConnectsAndReleaseStillCloses()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
        NoSeamWchLink? link = null;
        var rt = new DeviceRuntime(scan.Next, _ => link = new NoSeamWchLink(), new FakeScheduler(), new DeviceRuntimeOptions { RescanInterval = Rescan });

        rt.StartDiscovery();

        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
        Assert.NotNull(link);
        await rt.ReleaseAsync(false, CancellationToken.None);
        Assert.Equal("close", link!.Log[^1]);
        Assert.DoesNotContain("stopvideo", link.Log);
    }

    // T105 phase-gate gap (e): StopVideo false/throw is logged at Warn in the runtime log.
    [Fact]
    public void T105l_StopVideoFalseOrThrows_WarnLineInRuntimeLog()
    {
        foreach ((bool throws, string expected) in new[] { (false, "stop video failed"), (true, "stop video threw") })
        {
            string dir = Path.Combine(Path.GetTempPath(), "ot-t105l-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var scan = new ScanScript();
                scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
                var links = new LinkRegistry();
                links.OnCreate = l => { l.StopOk = false; l.StopThrows = throws; };
                using (var rl = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir }))
                {
                    var rt = new DeviceRuntime(scan.Next, links.Create, new FakeScheduler(), new DeviceRuntimeOptions { RescanInterval = Rescan, Log = rl });
                    rt.StartDiscovery();
                    Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
                }
                string text = ReadAllLogs(dir);
                Assert.Contains("WARN", text);
                Assert.Contains(expected, text);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void T1000_Brightness_is_preset_before_open_on_first_connect_and_reconnect()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("S1", "ADDR-S", TransportChoice.Serial) });
        var links = new LinkRegistry();
        links.OpenScript["ADDR-S"] = new Queue<bool>(new[] { false, true });
        var sched = new FakeScheduler();
        var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions { RescanInterval = Rescan, BrightnessLookup = _ => 3 });

        rt.StartDiscovery();
        for (int i = 0; i < 40 && rt.Devices.Single().State != DeviceRuntimeState.Connected; i++) sched.Advance(Rescan);

        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
        List<string> calls = links.ByAddress["ADDR-S"].SelectMany(l => l.Log).Where(x => x == "open" || x.StartsWith("preset:")).ToList();
        Assert.Equal(new[] { "preset:3", "open", "preset:3", "open" }, calls);
    }

    [Fact]
    public void T1000_Null_lookup_sends_no_preset()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("S1", "ADDR-S", TransportChoice.Serial) });
        var links = new LinkRegistry();
        var rt = new DeviceRuntime(scan.Next, links.Create, new FakeScheduler(), new DeviceRuntimeOptions { RescanInterval = Rescan, BrightnessLookup = _ => null });

        rt.StartDiscovery();

        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
        Assert.DoesNotContain(links.First("ADDR-S").Log, x => x.StartsWith("preset:"));
    }

    [Fact]
    public void T1000_Throwing_lookup_still_opens_and_logs_warning()
    {
        string dir = Directory.CreateTempSubdirectory("t1000").FullName;
        try
        {
            var scan = new ScanScript();
            scan.Steps.Add(new[] { Cand("SECRETSERIAL1", "ADDR-S", TransportChoice.Serial) });
            var links = new LinkRegistry();
            using (var rl = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir }))
            {
                var rt = new DeviceRuntime(scan.Next, links.Create, new FakeScheduler(), new DeviceRuntimeOptions
                {
                    RescanInterval = Rescan,
                    Log = rl,
                    BrightnessLookup = _ => throw new InvalidOperationException(),
                });
                rt.StartDiscovery();
                Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
            }
            string text = ReadAllLogs(dir);
            Assert.Contains("WARN", text);
            Assert.Contains("brightness preset failed", text);
            Assert.DoesNotContain("SECRETSERIAL1", text);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void T781_StopDeviceVideo_ConnectedWchOnly_UnknownIdQueuesNothing()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("W1", "ADDR-W"), Cand("D1", "ADDR-D", TransportChoice.Dev207), Cand("S1", "ADDR-S", TransportChoice.Serial) });
        var links = new LinkRegistry();
        var rt = Make(scan, links, new FakeScheduler());
        int Stops(string address) => links.Last(address).Log.Count(x => x == "stopvideo");

        rt.StopDeviceVideo("Wch:W1"); // not connected yet
        rt.StopDeviceVideo("");
        rt.StartDiscovery();
        Assert.Equal(1, Stops("ADDR-W"));

        foreach (var device in rt.Devices) rt.StopDeviceVideo(device.Id);

        Assert.Equal(2, Stops("ADDR-W"));
        Assert.Equal(0, Stops("ADDR-D"));
        Assert.Equal(0, Stops("ADDR-S"));
    }

    [Fact]
    public void T781_StopDeviceVideoFalseOrThrows_SecondWarnLine()
    {
        foreach ((bool throws, string expected) in new[] { (false, "stop video failed"), (true, "stop video threw") })
        {
            string dir = Path.Combine(Path.GetTempPath(), "ot-t781-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var scan = new ScanScript();
                scan.Steps.Add(new[] { Cand("W1", "ADDR-W") });
                var links = new LinkRegistry();
                links.OnCreate = l => { l.StopOk = false; l.StopThrows = throws; };
                using (var rl = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir }))
                {
                    var rt = new DeviceRuntime(scan.Next, links.Create, new FakeScheduler(), new DeviceRuntimeOptions { RescanInterval = Rescan, Log = rl });
                    rt.StartDiscovery();
                    rt.StopDeviceVideo(rt.Devices.Single().Id);
                }
                Assert.Equal(2, ReadAllLogs(dir).Split(expected).Length - 1);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }

    // S02 sec 4 Exit: brightness 0 for WCH and 207; PowerOff unless sleepMode (S08 4.3 default false).
    private static (DeviceRuntime rt, LinkRegistry links, FakeScheduler sched) StartExitFixture(bool sleepMode, Func<bool>? compatStartLookup = null)
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[]
        {
            Cand("W1", "ADDR-W", TransportChoice.Wch),
            Cand("D1", "ADDR-D", TransportChoice.Dev207),
            Cand("S1", "COM9", TransportChoice.Serial),
        });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions
        {
            RescanInterval = Rescan,
            SleepModeLookup = _ => sleepMode,
            CompatStartLookup = compatStartLookup ?? (() => false),
        });
        rt.StartDiscovery();
        return (rt, links, sched);
    }

    private static int LogIndexOrFail(List<string> log, string entry)
    {
        int i = log.IndexOf(entry);
        Assert.True(i >= 0, $"missing '{entry}' in [{string.Join(",", log)}]");
        return i;
    }

    // S02 4.2 P-T2: exit-and-turn-off, sleepMode off: WCH/207 brightness 0 then poweroff; serial poweroff; then close.
    [Fact]
    public async Task ReleaseAsync_ForceOffTrue_SleepModeFalse_WchAnd207BrightnessZeroThenPowerOff_SerialPowerOff()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: false);

        await rt.ReleaseAsync(true, CancellationToken.None);

        FakeLink wch = links.First("ADDR-W");
        FakeLink dev207 = links.First("ADDR-D");
        FakeLink serial = links.First("COM9");
        int wchBright = LogIndexOrFail(wch.Log, "brightness:0");
        int wchOff = LogIndexOrFail(wch.Log, "poweroff");
        Assert.True(wchBright < wchOff, $"brightness must precede poweroff: [{string.Join(",", wch.Log)}]");
        Assert.Equal("close", wch.Log[^1]);

        int dBright = LogIndexOrFail(dev207.Log, "brightness:0");
        int dOff = LogIndexOrFail(dev207.Log, "poweroff");
        Assert.True(dBright < dOff, $"207 brightness must precede poweroff: [{string.Join(",", dev207.Log)}]");
        Assert.Equal("close", dev207.Log[^1]);

        LogIndexOrFail(serial.Log, "poweroff");
        Assert.Equal("close", serial.Log[^1]);
    }

    // S02 4.2 P1/P-T2: sleepMode on: WCH/207 brightness 0 only, never a power-off, on exit-and-turn-off.
    [Fact]
    public async Task ReleaseAsync_ForceOffTrue_SleepModeTrue_WchAnd207BrightnessZeroAndNoPowerOff()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: true);

        await rt.ReleaseAsync(true, CancellationToken.None);

        foreach (string address in new[] { "ADDR-W", "ADDR-D" })
        {
            FakeLink link = links.First(address);
            LogIndexOrFail(link.Log, "brightness:0");
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
    }

    // S02 4.2 P1: plain release with sleepMode on is also silent.
    [Fact]
    public async Task ReleaseAsync_ForceOffFalse_SleepModeTrue_NoBrightnessNoPowerOff()
    {
        (DeviceRuntime rt, LinkRegistry links, _) = StartExitFixture(sleepMode: true);

        await rt.ReleaseAsync(false, CancellationToken.None);

        foreach (string address in new[] { "ADDR-W", "ADDR-D", "COM9" })
        {
            FakeLink link = links.First(address);
            Assert.DoesNotContain("brightness:0", link.Log);
            Assert.DoesNotContain("poweroff", link.Log);
            Assert.Equal("close", link.Log[^1]);
        }
    }

    // ---- T052 RED: stable device id rule + migration hook (manifest T020b) ----

    private static DeviceCandidate CandV(TransportChoice t, int vid, int pid, string? serial, string? address) =>
        new(t, vid, pid, serial!, address!);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("5&1A2B3C&0&2")]
    public void Stable_id_without_serial_is_transport_vidpid_at_port(string? serial)
    {
        string id = DeviceRuntime.StableId(CandV(TransportChoice.Serial, 0x1A86, 0x5722, serial, "COM3"));

        Assert.Equal("Serial:1A86:5722@COM3", id);
    }

    [Fact]
    public void Stable_id_fallback_uppercases_trims_address_and_zero_pads_vidpid()
    {
        Assert.Equal("Serial:1A86:5722@COM3", DeviceRuntime.StableId(CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "com3")));
        Assert.Equal("Serial:1A86:5722@COM3", DeviceRuntime.StableId(CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "  com3 ")));
        Assert.Equal("Serial:0000:0000@COM3", DeviceRuntime.StableId(CandV(TransportChoice.Serial, 0, 0, "", "COM3")));
        Assert.Equal("Serial:0001:000A@", DeviceRuntime.StableId(CandV(TransportChoice.Serial, 1, 10, "", "")));
        Assert.Equal("Serial:0001:000A@", DeviceRuntime.StableId(CandV(TransportChoice.Serial, 1, 10, "", null)));
        Assert.Equal(@"Wch:43A8:0E61@\\?\USB#VID_43A8&PID_0E61#6&ABC#{GUID}",
            DeviceRuntime.StableId(CandV(TransportChoice.Wch, 0x43A8, 0x0E61, "7&9F&0&1", @"\\?\usb#vid_43a8&pid_0e61#6&abc#{guid}")));
    }

    [Fact]
    public void Stable_id_treats_windows_instance_id_as_no_serial()
    {
        string id = DeviceRuntime.StableId(CandV(TransportChoice.Wch, 0x1D6B, 0xA068, "5&1A2B3C&0&2", "COM7"));

        Assert.DoesNotContain("&1A2B3C", id);
        Assert.Equal("Wch:1D6B:A068@COM7", id);
    }

    [Theory]
    [InlineData(TransportChoice.Serial, "SN1", "Serial:SN1")]
    [InlineData(TransportChoice.Wch, "SER-13", "Wch:SER-13")]
    [InlineData(TransportChoice.Dev207, " SN 2 ", "Dev207: SN 2 ")]
    public void Stable_id_with_real_serial_equals_legacy_id(TransportChoice t, string serial, string legacy)
    {
        Assert.Equal(legacy, DeviceRuntime.StableId(CandV(t, 0x1234, 0x5678, serial, "COM9")));
    }

    [Fact]
    public void Two_serialless_devices_keep_separate_ids_across_reconnect()
    {
        DeviceCandidate a = CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM3");
        DeviceCandidate b = CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM4");
        var scan = new ScanScript();
        scan.Steps.Add(new[] { a, b });
        scan.Steps.Add(new[] { a });
        scan.Steps.Add(new[] { a, b });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        Assert.Equal(new[] { "Serial:1A86:5722@COM3", "Serial:1A86:5722@COM4" },
            rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray());

        sched.Advance(Rescan);
        Assert.Equal("Serial:1A86:5722@COM3", rt.Devices.Single().Id);

        sched.Advance(Rescan);
        Assert.Equal(new[] { "Serial:1A86:5722@COM3", "Serial:1A86:5722@COM4" },
            rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Serialless_different_vidpid_same_port_get_distinct_ids()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM3") });
        scan.Steps.Add(new[] { CandV(TransportChoice.Serial, 0x0525, 0xA4A7, "", "COM3") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        string first = rt.Devices.Single().Id;
        sched.Advance(Rescan);
        string second = rt.Devices.Single().Id;

        Assert.Equal("Serial:1A86:5722@COM3", first);
        Assert.Equal("Serial:0525:A4A7@COM3", second);
    }

    // ---- T1225 RED: duplicate serial numbers get unique suffixes ----

    [Fact]
    public void Duplicate_serial_two_panels_different_ports_both_listed_with_unique_ids()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("DUP-SN", "COM3"), Cand("DUP-SN", "COM4") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        // First panel (COM3 in scan order) keeps plain id; second (COM4) gets suffix.
        string[] ids = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.Contains("Wch:DUP-SN", ids);
        // The second id must differ from the first (suffix applied).
        Assert.NotEqual(ids[0], ids[1]);
        Assert.All(ids, id => Assert.StartsWith("Wch:DUP-SN", id, StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_serial_set_of_ids_is_stable_across_reversed_scan_order()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("REV-SN", "COM3"), Cand("REV-SN", "COM4") });
        scan.Steps.Add(new[] { Cand("REV-SN", "COM4"), Cand("REV-SN", "COM3") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        string[] idsFirst = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, idsFirst.Length);

        sched.Advance(Rescan);
        string[] idsSecond = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        // As a set they must be equal (order may differ by scan order).
        Assert.Equal(idsFirst, idsSecond);
    }

    [Fact]
    public void Duplicate_serial_three_panels_first_plain_two_suffixed()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("TRI-SN", "COM3"), Cand("TRI-SN", "COM4"), Cand("TRI-SN", "COM5") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        string[] ids = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(3, ids.Length);
        // Exactly one plain id (no suffix).
        Assert.Single(ids, id => id == "Wch:TRI-SN");
        // All ids distinct.
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        // All start with the base.
        Assert.All(ids, id => Assert.StartsWith("Wch:TRI-SN", id, StringComparison.Ordinal));
    }

    [Fact]
    public void Duplicate_serial_single_panel_id_unchanged()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SOLO-SN", "COM3") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        Assert.Equal("Wch:SOLO-SN", rt.Devices.Single().Id);
    }

    [Fact]
    public void Duplicate_serial_different_serials_ids_unchanged()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("AAA", "COM3"), Cand("BBB", "COM4") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        string[] ids = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "Wch:AAA", "Wch:BBB" }, ids);
    }

    [Fact]
    public void Duplicate_serialless_same_transport_vidpid_address_still_one_entry()
    {
        // Same serial-less candidate twice (same physical port) must not create two entries.
        var scan = new ScanScript();
        scan.Steps.Add(new[] { CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM3"), CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM3") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        Assert.Single(rt.Devices);
        Assert.Equal("Serial:1A86:5722@COM3", rt.Devices.Single().Id);
    }

    [Fact]
    public void Duplicate_serial_disappeared_then_reappears_no_suffix_leak()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("GONE-SN", "COM3"), Cand("GONE-SN", "COM4") });
        scan.Steps.Add(new[] { Cand("GONE-SN", "COM3") });
        scan.Steps.Add(new[] { Cand("GONE-SN", "COM3"), Cand("GONE-SN", "COM4") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        string[] idsBoth = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(2, idsBoth.Length);

        sched.Advance(Rescan);
        Assert.Single(rt.Devices);
        Assert.Equal("Wch:GONE-SN", rt.Devices.Single().Id);

        sched.Advance(Rescan);
        string[] idsBothAgain = rt.Devices.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(idsBoth, idsBothAgain);
    }

    [Fact]
    public void Duplicate_serial_migration_called_for_collided_panel_not_plain()
    {
        var scan = new ScanScript();
        // Use serial-less so legacy (Serial:COMx) != id (Serial:VID:PID@COMx) triggers migration.
        // Two candidates with same transport/vid/pid but no serial -> different addresses -> different base ids.
        // To test collision we need same base id: two candidates with same serial (has serial -> legacy = serial).
        scan.Steps.Add(new[] { Cand("MIG-SN", "COM3"), Cand("MIG-SN", "COM4") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        var calls = new List<(string Legacy, string New)>();
        var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions
        {
            RescanInterval = Rescan,
            MigrateDeviceId = (o, n) => { calls.Add((o, n)); return true; },
        });

        rt.StartDiscovery();

        // Plain panel (first in scan order) has legacy == id, no migration call.
        // Collided panel (second) has legacy != id, migration called with its final suffixed id.
        // The suffixed id must end with the collision suffix; legacy for serial = serial itself.
        Assert.Equal(2, rt.Devices.Count);
        // At least one migration call for the collided panel.
        Assert.NotEmpty(calls);
        // The migrated new id must differ from legacy and start with the base.
        Assert.Contains(calls, c => c.New.StartsWith("Wch:MIG-SN", StringComparison.Ordinal) && c.Legacy != c.New);
    }

    // Two devices with one serial: each id stays with its port when the other device goes or the scan order turns.
    [Fact]
    public void T1341_Same_serial_ids_stay_with_their_port()
    {
        DeviceCandidate c3 = Cand("DUP", "COM3"), c4 = Cand("DUP", "COM4");
        var scan = new ScanScript();
        scan.Steps.Add(new[] { c3, c4 });
        scan.Steps.Add(new[] { c4, c3 });
        scan.Steps.Add(new[] { c4 });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);
        string first = DeviceRuntime.StableId(c3);

        rt.StartDiscovery();
        Assert.True(rt.TryGetLink(first, out IDeviceLink com3));
        Assert.Same(Assert.Single(links.ByAddress["COM3"]), com3);

        sched.Advance(Rescan);
        Assert.True(rt.TryGetLink(first, out IDeviceLink turned));
        Assert.Same(com3, turned);

        sched.Advance(Rescan);
        Assert.False(rt.TryGetLink(first, out _), "the id of the removed device must not move to the other one");
        Assert.Single(links.ByAddress["COM4"]);
    }

    [Fact]
    public void Migrate_hook_called_with_legacy_and_new_before_open()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[]
        {
            CandV(TransportChoice.Serial, 0x1D6B, 0xA068, "5&1A2B3C&0&2", "COM7"),
            CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM3"),
        });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        var calls = new List<(string Legacy, string New, int OpenCallsSoFar)>();
        var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions
        {
            RescanInterval = Rescan,
            MigrateDeviceId = (o, n) =>
            {
                int opened = links.ByAddress.Values.SelectMany(l => l).Sum(l => l.OpenCalls);
                calls.Add((o, n, opened));
                return true;
            },
        });

        rt.StartDiscovery();
        sched.Advance(Rescan);
        sched.Advance(Rescan);

        Assert.Equal(2, calls.Count);
        Assert.Contains(("Serial:5&1A2B3C&0&2", "Serial:1D6B:A068@COM7", 0), calls);
        Assert.Contains(("Serial:COM3", "Serial:1A86:5722@COM3", 0), calls);
        Assert.Equal(2, rt.Devices.Count(d => d.State == DeviceRuntimeState.Connected));
    }

    [Fact]
    public void Migrate_hook_not_called_for_real_serial()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { CandV(TransportChoice.Wch, 0x1234, 0x5678, "SN1", "addr-a") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        int calls = 0;
        var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions
        {
            RescanInterval = Rescan,
            MigrateDeviceId = (_, _) => { calls++; return true; },
        });

        rt.StartDiscovery();
        sched.Advance(Rescan);

        Assert.Equal("Wch:SN1", rt.Devices.Single().Id);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Migrate_hook_exception_logged_device_connects()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ares-t052-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir }))
            {
                var scan = new ScanScript();
                scan.Steps.Add(new[] { CandV(TransportChoice.Serial, 0x1A86, 0x5722, "", "COM3") });
                var links = new LinkRegistry();
                var sched = new FakeScheduler();
                var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions
                {
                    RescanInterval = Rescan,
                    Log = log,
                    MigrateDeviceId = (_, _) => throw new InvalidOperationException("disk full"),
                });

                Exception? ex = Record.Exception(() => rt.StartDiscovery());

                Assert.Null(ex);
                Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
                rt.StopPipeline();
            }
            string logText = string.Concat(Directory.GetFiles(dir, "app-*.log").Select(File.ReadAllText));
            Assert.Contains(logText.Split('\n'), l => l.Contains(" WARN device ", StringComparison.Ordinal));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Migrate_hook_false_logs_neutral_info_without_raw_serial_or_address()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ares-t052-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = dir }))
            {
                var scan = new ScanScript();
                scan.Steps.Add(new[] { CandV(TransportChoice.Serial, 0x1A86, 0x5722, "5&1A2B3C&0&2", "COM37") });
                var links = new LinkRegistry();
                var sched = new FakeScheduler();
                var rt = new DeviceRuntime(scan.Next, links.Create, sched, new DeviceRuntimeOptions
                {
                    RescanInterval = Rescan,
                    Log = log,
                    MigrateDeviceId = (_, _) => false,
                });

                rt.StartDiscovery();

                Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
                rt.StopPipeline();
            }
            string logText = string.Concat(Directory.GetFiles(dir, "app-*.log").Select(File.ReadAllText));
            string[] skipped = logText.Split((char)10).Where(l => l.Contains("id migration skipped", StringComparison.Ordinal)).ToArray();
            string line = Assert.Single(skipped);
            Assert.Contains(" INFO device ", line, StringComparison.Ordinal);
            Assert.Contains("no legacy row or new key exists", line, StringComparison.Ordinal);
            Assert.DoesNotContain("legacy row kept", line, StringComparison.Ordinal);
            Assert.DoesNotContain("5&1A2B3C", logText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("COM37", logText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    // T764: the entry exposes the link's panel identity (PanelName) so panel table lookups can match; null when the link carries no identity.
    [Fact]
    public void Entry_carries_link_PanelName_from_identity()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-P1", "addr-p1") });
        var links = new LinkRegistry();
        links.OnCreate = l => l.PanelName = "Panel-Alpha";
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        DeviceRuntimeEntry entry = Assert.Single(rt.Devices);
        Assert.Equal("Panel-Alpha", entry.PanelName);
    }

    [Fact]
    public void Entry_PanelName_is_null_without_identity()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-P2", "addr-p2") });
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();

        DeviceRuntimeEntry entry = Assert.Single(rt.Devices);
        Assert.Null(entry.PanelName);
    }

    // T866: before connect only the last brightness and the last rotation are sent (50 brightness + 2 rotations).
    [Fact]
    public void T866_Pending_BrightnessAndRotation_KeepOnlyLastOfEachKind()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-T866", "addr-t866") });
        var links = new LinkRegistry();
        links.OpenScript["addr-t866"] = new Queue<bool>(new[] { false });
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        string id = rt.Devices.Single().Id;
        Assert.Equal(DeviceRuntimeState.Reconnecting, rt.Devices.Single().State);

        for (int i = 1; i <= 50; i++) rt.EnqueueBrightness(id, i);
        rt.EnqueueRotation(id, 90);
        rt.EnqueueRotation(id, 270);

        sched.Advance(Rescan);

        FakeLink link = links.Last("addr-t866");
        Assert.Equal(new[] { "open", "open", "stopvideo", "brightness:50", "rotation:270" }, link.Log);
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
    }

    // T866: commands without a kind keep the current FIFO behaviour (all sent in order on connect).
    [Fact]
    public void T866_Pending_CommandsWithoutKind_SendAllInOrder()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-T866B", "addr-t866b") });
        var links = new LinkRegistry();
        links.OpenScript["addr-t866b"] = new Queue<bool>(new[] { false });
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);

        rt.StartDiscovery();
        string id = rt.Devices.Single().Id;
        Assert.Equal(DeviceRuntimeState.Reconnecting, rt.Devices.Single().State);

        rt.EnqueueCommand(id, l => l.SetBrightness(10), "a");
        rt.EnqueueCommand(id, l => l.SetRotation(20), "b");
        rt.EnqueueCommand(id, l => l.SetBrightness(30), "a");
        rt.EnqueueCommand(id, l => l.SetBrightness(40));
        rt.EnqueueCommand(id, l => l.SetRotation(50), "b");

        sched.Advance(Rescan);

        FakeLink link = links.Last("addr-t866b");
        Assert.Equal(new[] { "open", "open", "stopvideo", "brightness:30", "brightness:40", "rotation:50" }, link.Log);
        Assert.Equal(DeviceRuntimeState.Connected, rt.Devices.Single().State);
    }

    // T1219: blocks the calling thread until Release; every wait is bounded.
    private const int UiLimitMs = 200;
    private const int StepMs = 2000;
    private const int SafetyMs = 10000;

    private sealed class Block
    {
        public ManualResetEventSlim Entered { get; } = new();
        private readonly ManualResetEventSlim _go = new();
        public void Release() => _go.Set();
        public void Pass() { Entered.Set(); _go.Wait(SafetyMs); }
    }

    private static bool Done(Task task, int ms) => task.Wait(ms);

    private static int Closes(FakeLink link) => link.Log.Count(x => x == "close");

    [Fact]
    public void T1219_Release_while_opening_returns_only_after_the_port_is_closed()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-OPEN", "addr-open") });
        var open = new Block();
        var links = new LinkRegistry { OnOpenForAll = open.Pass };
        DeviceRuntime rt = Make(scan, links, new FakeScheduler());
        // The fake scheduler runs the first scan inline, so it needs its own thread.
        Task start = Task.Factory.StartNew(rt.StartDiscovery, TaskCreationOptions.LongRunning);
        Assert.True(open.Entered.Wait(StepMs));
        FakeLink link = links.First("addr-open");

        Task release = Task.Run(() => rt.ReleaseAsync(false, CancellationToken.None));
        // T1619: on a loaded pool the release starts late; open only after it has taken the slots.
        Assert.True(SpinWait.SpinUntil(() => rt.Devices.Count == 0, StepMs));
        bool early = Done(release, UiLimitMs);
        int closesWhileOpening = Closes(link);
        open.Release();

        Assert.True(Done(release, StepMs));
        Assert.False(early);
        Assert.Equal(0, closesWhileOpening);
        Assert.Equal(1, Closes(link));
    }

    [Fact]
    public void T1219_Release_waits_for_the_pending_close_of_a_removed_panel()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-GONE", "addr-gone") });
        scan.Steps.Add(Array.Empty<DeviceCandidate>());
        var links = new LinkRegistry();
        var sched = new FakeScheduler();
        DeviceRuntime rt = Make(scan, links, sched);
        rt.StartDiscovery();
        FakeLink link = links.First("addr-gone");
        var close = new Block();
        rt.BeforeLinkClose = _ => close.Pass();
        Task tick = Task.Run(() => sched.Advance(Rescan));
        Assert.True(close.Entered.Wait(StepMs));

        Task release = Task.Run(() => rt.ReleaseAsync(false, CancellationToken.None));
        bool early = Done(release, UiLimitMs);
        close.Release();

        Assert.True(Done(release, StepMs));
        Assert.False(early);
        Assert.Equal(1, Closes(link));
        Assert.True(Done(tick, StepMs));
    }

    [Fact]
    public void T1219_Release_closes_a_connected_and_an_opening_panel_once_each()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-UP", "addr-up"), Cand("SER-SLOW", "addr-slow") });
        var open = new Block();
        int opens = 0;
        var links = new LinkRegistry { OnOpenForAll = () => { if (++opens == 2) open.Pass(); } };
        DeviceRuntime rt = Make(scan, links, new FakeScheduler());
        // The fake scheduler runs the first scan inline, so it needs its own thread.
        Task start = Task.Factory.StartNew(rt.StartDiscovery, TaskCreationOptions.LongRunning);
        Assert.True(open.Entered.Wait(StepMs));

        Task release = Task.Run(() => rt.ReleaseAsync(true, CancellationToken.None));
        // T1619: on a loaded pool the release starts late; open only after it has taken the slots.
        Assert.True(SpinWait.SpinUntil(() => rt.Devices.Count == 0, StepMs));
        bool early = Done(release, UiLimitMs);
        open.Release();

        Assert.True(Done(release, StepMs));
        Assert.False(early);
        Assert.Equal(1, Closes(links.First("addr-up")));
        Assert.Equal(1, Closes(links.First("addr-slow")));
        Assert.Contains("poweroff", links.First("addr-up").Log);
        Assert.DoesNotContain("poweroff", links.First("addr-slow").Log);
    }

    [Fact]
    public async Task T1219_Release_while_opening_still_honours_its_cancellation_token()
    {
        var scan = new ScanScript();
        scan.Steps.Add(new[] { Cand("SER-CT", "addr-ct") });
        var open = new Block();
        var links = new LinkRegistry { OnOpenForAll = open.Pass };
        DeviceRuntime rt = Make(scan, links, new FakeScheduler());
        // The fake scheduler runs the first scan inline, so it needs its own thread.
        Task start = Task.Factory.StartNew(rt.StartDiscovery, TaskCreationOptions.LongRunning);
        Assert.True(open.Entered.Wait(StepMs));

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rt.ReleaseAsync(false, new CancellationToken(true)));
        }
        finally { open.Release(); }
        await rt.ReleaseAsync(false, CancellationToken.None).WaitAsync(TimeSpan.FromMilliseconds(StepMs));
        Assert.Equal(1, Closes(links.First("addr-ct")));
    }
}
