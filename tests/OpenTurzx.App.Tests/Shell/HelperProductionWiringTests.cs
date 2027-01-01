// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 sec 2.2.1 HLP-I6 RED tests: helper production wiring (HLP2, HLP5, HLP8, HLP9; A22).
// Fakes only: fake IElevatedLauncher / IHelperPipeConnector enter through the ComposeOptions seam.
// No ShellExecute, no UAC, no real pipe, no helper process.
public sealed class HelperProductionWiringTests : IDisposable
{
    private const int HelperPid = 7777;
    private const int ErrorCancelled = 1223;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-helperwire-" + Guid.NewGuid().ToString("N"));

    public HelperProductionWiringTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // Non-test (production) composition: Create builds the real options; the compose step runs the real Compose
    // with the fake launcher and pipe supplied through the seam.
    private ComposedDevices ComposeWith(WireLauncher launcher, WirePipe pipe) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = launcher,
            HelperPipeConnector = pipe,
            HelperAppDirectory = _dir,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
        }));

    private MainWindowHost HostFor(ComposedDevices? devices) =>
        MainWindowHost.Compose(_dir, "en", noActivate: true, autostart: null, devices: devices, useRealLibrary: false);

    // HLP8/HLP5 production wiring: ComposeOptions in non-test mode must carry the launcher and pipe seams.
    [Fact]
    public void ProductionComposition_ComposeOptionsCarryElevatedLauncherAndPipeConnector()
    {
        ComposeOptions? captured = null;
        using ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, o => { captured = o; return FakeDevices(o); });
        Assert.NotNull(captured);
        Assert.NotNull(captured!.ElevatedLauncher);
        Assert.NotNull(captured.HelperPipeConnector);
    }

    // Non-test composition: SettingsViewModel must get the composed helper launcher (not null, as at Adapters.cs ~210).
    [Fact]
    public void ProductionComposition_SettingsViewModelGetsComposedHelperLauncher()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = ComposeWith(launcher, new WirePipe(HelperPid));
        Assert.NotNull(devices.HelperLauncher);
        MainWindowHost host = HostFor(devices);
        Assert.NotNull(host.SettingsLauncher);
        Assert.Same(devices.HelperLauncher, host.SettingsLauncher);
    }

    // HLP5/HLP8: RequestElevation on the settings launcher reaches the fake IElevatedLauncher with the helper exe and HLP5 args.
    [Fact]
    public async Task SettingsLauncher_RequestElevation_ReachesFakeLauncherWithHlp5Args()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        using ComposedDevices devices = ComposeWith(launcher, new WirePipe(HelperPid));
        MainWindowHost host = HostFor(devices);
        Assert.NotNull(host.SettingsLauncher);
        ElevationOutcome outcome = await host.SettingsLauncher!.RequestElevationAsync();
        Assert.Equal(ElevationOutcome.Granted, outcome);
        Assert.Single(launcher.Requests);
        ElevatedLaunchRequest request = launcher.Requests[0];
        Assert.EndsWith("OpenTURZX.Helper.exe", request.FilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--pipe-nonce ", request.Arguments);
        Assert.Contains("--parent-pid ", request.Arguments);
        Assert.Contains("--user-sid ", request.Arguments);
    }

    // HLP8 / A22: declined UAC (1223) -> Declined; no re-prompt in the same session.
    [Fact]
    public async Task Declined_ReturnsDeclined_AndDoesNotRelaunchInSameSession()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(null, ErrorCancelled));
        using ComposedDevices devices = ComposeWith(launcher, new WirePipe(HelperPid));
        Assert.NotNull(devices.HelperLauncher);
        Assert.Equal(ElevationOutcome.Declined, await devices.HelperLauncher!.RequestElevationAsync());
        Assert.Equal(ElevationOutcome.Declined, await devices.HelperLauncher.RequestElevationAsync());
        Assert.Single(launcher.Requests);
    }

    // HLP2 / HLP6: granted helper -> FPS values come from the helper client through FpsSourceSelector.
    // Host-independent: in-process ETW start is faked to AccessDenied (needs-admin); mode starts Off so compose does not demand.
    [Fact]
    public void Granted_FpsSourceIsHelperClientThroughSelector()
    {
        var pipe = new WirePipe(HelperPid);
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        var traces = new DeniedTraceFactory();
        var settings = new FpsSettingsStub(new FpsTargetOptions(FpsMode.Off));
        using ComposedDevices devices = ComposeWithFpsSeams(launcher, pipe, traces, settings);
        Assert.NotNull(devices.FpsSource);
        Assert.IsType<FpsSourceSelector>(devices.FpsSource);
        Assert.Equal(0, traces.Starts);
        Assert.Single(launcher.Requests); // the helper starts with the app, before any FPS demand
        DriveFpsDemand(devices, settings);
        Assert.Equal(0, traces.Starts); // the connected helper is used, no in-process session
        Assert.Single(launcher.Requests);
        _ = devices.FpsSource!.Current;
        Assert.Contains("fps", pipe.Types);
    }

    // HLP2: helper unreachable (pipe error / timeouts) -> FPS status helper-unavailable.
    // Host-independent: same fake needs-admin seam; the pipe is silent so the helper never connects.
    [Fact]
    public void Granted_HelperUnreachable_StatusMapsHelperUnavailable()
    {
        var pipe = new WirePipe(HelperPid) { Silent = true };
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        var traces = new DeniedTraceFactory();
        var settings = new FpsSettingsStub(new FpsTargetOptions(FpsMode.Off));
        using ComposedDevices devices = ComposeWithFpsSeams(launcher, pipe, traces, settings);
        Assert.NotNull(devices.FpsSource);
        Assert.NotNull(devices.FpsStatus);
        Assert.Equal(0, traces.Starts);
        Assert.Single(launcher.Requests); // the helper starts with the app, before any FPS demand
        DriveFpsDemand(devices, settings);
        Assert.Equal(1, traces.Starts);
        Assert.Single(launcher.Requests);
        _ = devices.FpsSource!.Current;
        ((EtwFpsStatusSource)devices.FpsStatus!).Poll();
        Assert.Equal(FpsState.HelperUnavailable, devices.FpsStatus!.State);
    }

    // Production default (no FpsLaunchRunner): the helper launch never runs on the calling thread.
    [Fact]
    public void ProductionDefault_FpsLaunchRunner_NeverRunsLaunchOnCallingThread()
    {
        var pipe = new WirePipe(HelperPid) { Silent = true };
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        var traces = new DeniedTraceFactory();
        var settings = new FpsSettingsStub(new FpsTargetOptions(FpsMode.Off));
        using ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = launcher,
            HelperPipeConnector = pipe,
            HelperAppDirectory = _dir,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsSessionFactory = traces,
            FpsSessionRegistry = traces,
            FpsSettings = settings,
            Scheduler = new NoSched(),
        }));
        DriveFpsDemand(devices, settings);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (launcher.LaunchThreadIds.IsEmpty && DateTime.UtcNow < deadline) System.Threading.Thread.Sleep(10);
        Assert.False(launcher.LaunchThreadIds.IsEmpty);
        Assert.DoesNotContain(Environment.CurrentManagedThreadId, launcher.LaunchThreadIds);
    }

    // S13 sec 3.2 / 3.3 (fps.mode=pin, fps.pinExe) and S13 target rule: the helper "fps" request carries the pinned
    // pid that the in-process selector picks, not the foreground pid. HLP-I7 RED.
    [Fact]
    public void Granted_PinMode_HelperFpsRequestCarriesPinnedPid_NotForegroundPid()
    {
        const int PinnedPid = 4242;
        const int ForegroundPid = 1111;
        var pipe = new WirePipe(HelperPid);
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        var traces = new DeniedTraceFactory();
        var settings = new FpsSettingsStub(new FpsTargetOptions(FpsMode.Pin, PinnedExe: "game.exe"));
        var procs = new PinProcesses(new Dictionary<int, string> { [PinnedPid] = "game.exe", [ForegroundPid] = "explorer.exe" });
        var presents = new ManualPresents();
        using ComposedDevices devices = ComposeWithPinSeams(launcher, pipe, traces, settings, procs, presents, ForegroundPid);
        for (int i = 0; i < 60; i++)
        {
            presents.Raise(new PresentEvent(i * 16.0, PinnedPid, 1, "flip"));
        }
        var selector = (FpsSourceSelector)devices.FpsSource!;
        selector.SetDemand(true);
        selector.Tick();
        _ = devices.FpsSource!.Current;
        Assert.Single(launcher.Requests);
        Assert.NotEmpty(pipe.FpsPids);
        Assert.Contains((int?)PinnedPid, pipe.FpsPids);
        Assert.DoesNotContain((int?)ForegroundPid, pipe.FpsPids);
    }

    // HLP-I7b (S13 target rule): pin mode with the pinned exe absent is no-target; the foreground pid must never be sent.
    [Fact]
    public void PinMode_PinnedExeAbsent_ForegroundPidNeverSentAsFpsTarget()
    {
        const int ForegroundPid = 1111;
        var pipe = new WirePipe(HelperPid);
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        var traces = new DeniedTraceFactory();
        var settings = new FpsSettingsStub(new FpsTargetOptions(FpsMode.Pin, PinnedExe: "game.exe"));
        var procs = new PinProcesses(new Dictionary<int, string> { [ForegroundPid] = "explorer.exe" });
        var presents = new ManualPresents();
        using ComposedDevices devices = ComposeWithPinSeams(launcher, pipe, traces, settings, procs, presents, ForegroundPid);
        for (int i = 0; i < 60; i++)
        {
            presents.Raise(new PresentEvent(i * 16.0, ForegroundPid, 1, "flip"));
        }
        var selector = (FpsSourceSelector)devices.FpsSource!;
        selector.SetDemand(true);
        selector.Tick();
        _ = devices.FpsSource!.Current;
        Assert.Single(launcher.Requests);
        Assert.DoesNotContain((int?)ForegroundPid, pipe.FpsPids);
    }

    // HLP-I7b (S13 ignoreBrowsers): a browser in front is never sent as the helper fps target.
    [Fact]
    public void IgnoreBrowsers_BrowserInFront_BrowserPidNeverSent()
    {
        const int BrowserPid = 2222;
        var pipe = new WirePipe(HelperPid);
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        var traces = new DeniedTraceFactory();
        var settings = new FpsSettingsStub(new FpsTargetOptions(FpsMode.Auto, IgnoreBrowsers: true));
        var procs = new PinProcesses(new Dictionary<int, string> { [BrowserPid] = "chrome.exe" });
        var presents = new ManualPresents();
        using ComposedDevices devices = ComposeWithPinSeams(launcher, pipe, traces, settings, procs, presents, BrowserPid);
        for (int i = 0; i < 60; i++)
        {
            presents.Raise(new PresentEvent(i * 16.0, BrowserPid, 1, "flip"));
        }
        var selector = (FpsSourceSelector)devices.FpsSource!;
        selector.SetDemand(true);
        selector.Tick();
        _ = devices.FpsSource!.Current;
        Assert.Single(launcher.Requests);
        Assert.DoesNotContain((int?)BrowserPid, pipe.FpsPids);
    }

    private ComposedDevices ComposeWithPinSeams(WireLauncher launcher, WirePipe pipe, DeniedTraceFactory traces, FpsSettingsStub settings,
        PinProcesses procs, ManualPresents presents, int foregroundPid) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = launcher,
            HelperPipeConnector = pipe,
            HelperAppDirectory = _dir,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
            FpsSessionFactory = traces,
            FpsSessionRegistry = traces,
            FpsSettings = settings,
            Scheduler = new NoSched(),
            FpsPresentSource = presents,
            FpsProcessInfo = procs,
            FpsProcessAlive = procs,
            FpsForeground = new PinForeground(foregroundPid),
            FpsClock = new PinFpsClock(),
        }));

    // Same production composition as ComposeWith, but the in-process trace seam is the fake needs-admin factory,
    // the registry is fake, and the scheduler is inert (no background tick races the test).
    private const int PinFgPid = 1111;

    private ComposedDevices ComposeWithFpsSeams(WireLauncher launcher, WirePipe pipe, DeniedTraceFactory traces, FpsSettingsStub settings, PinProcesses? pinProcs = null) =>
        DeviceRuntimeComposer.Create(_dir, o => DeviceRuntimeComposer.Compose(o with
        {
            ElevatedLauncher = launcher,
            HelperPipeConnector = pipe,
            HelperAppDirectory = _dir,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
            FpsLaunchRunner = ComposeTestSeams.InlineRunner,
            FpsSessionFactory = traces,
            FpsSessionRegistry = traces,
            FpsSettings = settings,
            Scheduler = new NoSched(),
            // Pin every real-OS FPS seam (foreground window, process list, present events, clock) so the result never depends on the host desktop.
            FpsPresentSource = new ManualPresents(),
            FpsProcessInfo = pinProcs ??= new PinProcesses(new Dictionary<int, string> { [PinFgPid] = "explorer.exe" }),
            FpsProcessAlive = pinProcs,
            FpsForeground = new PinForeground(PinFgPid),
            FpsClock = new PinFpsClock(),
        }));

    // Production FPS path: a bound FPS key sets demand, then the 1 s tick runs the selector (in-process start, then helper on needs-admin).
    private static void DriveFpsDemand(ComposedDevices devices, FpsSettingsStub settings)
    {
        settings.Set(new FpsTargetOptions(FpsMode.Auto));
        var selector = (FpsSourceSelector)devices.FpsSource!;
        selector.SetDemand(true);
        selector.Tick();
    }

    // Fake ITraceSessionFactory + ITraceSessionRegistry: every in-process start reports access denied (needs-admin).
    private sealed class DeniedTraceFactory : ITraceSessionFactory, ITraceSessionRegistry
    {
        public int Starts { get; private set; }
        public TraceProviderInfo Provider { get; } = new(false, true);
        public TraceStartResult Start(string name, bool safeMode)
        {
            Starts++;
            return TraceStartResult.AccessDenied;
        }
        public void Stop(string name) { }
        public event Action<string>? SessionEnded { add { } remove { } }
        public event Action<long>? EventsLost { add { } remove { } }
        public IReadOnlyList<string> ActiveSessionNames() => Array.Empty<string>();
    }

    private sealed class FpsSettingsStub : IFpsSettings
    {
        public FpsSettingsStub(FpsTargetOptions options) => Options = options;
        public FpsTargetOptions Options { get; private set; }
        public event Action? Changed;
        public void Set(FpsTargetOptions options)
        {
            Options = options;
            Changed?.Invoke();
        }
    }

    // Test mode (no device runtime, no compose): no launcher is created and nothing is launched (guard).
    [Fact]
    public void TestMode_CreatesNoLauncher_AndNeverLaunches()
    {
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        MainWindowHost host = HostFor(devices: null);
        Assert.Null(host.SettingsLauncher);
        Assert.Empty(launcher.Requests);
    }

    // HLP9 / A22: App exit (composition Dispose) sends stop and closes the pipe.
    [Fact]
    public async Task AppExit_DisposeSendsStopAndClosesPipe()
    {
        var pipe = new WirePipe(HelperPid);
        var launcher = new WireLauncher(new ElevatedLaunchResult(new WireProcess(HelperPid), 0));
        ComposedDevices devices = ComposeWith(launcher, pipe);
        Assert.NotNull(devices.HelperLauncher);
        Assert.Equal(ElevationOutcome.Granted, await devices.HelperLauncher!.RequestElevationAsync());
        devices.Dispose();
        Assert.Contains("stop", pipe.Types);
        Assert.True(pipe.ChannelDisposed);
    }

    private sealed class NoSched : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Nop();
        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    private sealed class FixedClock : ITimeSource { public long MonotonicMs => 0; }

    private static ComposedDevices FakeDevices(ComposeOptions o)
    {
        var rt = new DeviceRuntime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException(), new NoSched());
        var sm = new DeviceSessionManager(rt, _ => null, (_, _) => throw new InvalidOperationException(), new NoSched(), new FixedClock());
        return new ComposedDevices(rt, sm);
    }
}

internal sealed class ManualPresents : IPresentSource
{
    private Action<PresentEvent>? _frame;
    public event Action<PresentEvent> Frame { add => _frame += value; remove => _frame -= value; }
    public void Raise(PresentEvent e) => _frame?.Invoke(e);
}

internal sealed class PinProcesses : IProcessInfo, IProcessAlive
{
    private readonly Dictionary<int, string> _names;
    public PinProcesses(Dictionary<int, string> names) => _names = names;
    public string? ExeName(int pid) => _names.TryGetValue(pid, out var n) ? n : null;
    public bool IsAlive(int pid) => _names.ContainsKey(pid);
}

internal sealed class PinForeground : IForegroundInfo
{
    public PinForeground(int pid) => ForegroundPid = pid;
    public int ForegroundPid { get; }
    public double WindowAreaFractionOfMonitor => 0.0;
    public bool IsFullscreen => false;
}

internal sealed class PinFpsClock : IFpsClock
{
    public long NowMs => 960;
}

internal sealed class WireProcess : IElevatedProcess
{
    public WireProcess(int pid) => ProcessId = pid;
    public int ProcessId { get; }
    public bool Killed { get; private set; }
    public void Kill() => Killed = true;
}

internal sealed class WireLauncher : IElevatedLauncher
{
    private readonly ElevatedLaunchResult _result;
    public WireLauncher(ElevatedLaunchResult result) => _result = result;
    public List<ElevatedLaunchRequest> Requests { get; } = new();
    public System.Collections.Concurrent.ConcurrentQueue<int> LaunchThreadIds { get; } = new();
    public ElevatedLaunchResult Launch(ElevatedLaunchRequest request)
    {
        Requests.Add(request);
        LaunchThreadIds.Enqueue(Environment.CurrentManagedThreadId);
        return _result;
    }
}

// Fake pipe: answers hello (echoes nonce + server pid), fps (fixed value), everything else ok.
internal sealed class WirePipe : IHelperPipeConnector
{
    private readonly int _serverPid;
    public WirePipe(int serverPid) => _serverPid = serverPid;
    public bool Silent { get; init; }
    public List<string> Types { get; } = new();
    public List<int?> FpsPids { get; } = new();
    public bool ChannelDisposed { get; private set; }

    public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout) =>
        Silent ? null : new HelperPipeConnection(new WireChannel(this), _serverPid);

    private sealed class WireChannel : IHelperChannel
    {
        private readonly WirePipe _owner;
        public WireChannel(WirePipe owner) => _owner = owner;

        public string? Exchange(string requestJson, TimeSpan timeout)
        {
            using JsonDocument doc = JsonDocument.Parse(requestJson);
            JsonElement root = doc.RootElement;
            string type = root.GetProperty("type").GetString() ?? string.Empty;
            int id = root.GetProperty("id").GetInt32();
            _owner.Types.Add(type);
            if (type == "fps") _owner.FpsPids.Add(root.TryGetProperty("pid", out var fp) ? fp.GetInt32() : (int?)null);
            return type switch
            {
                "hello" => "{\"v\":1,\"id\":" + id + ",\"ok\":true,\"code\":\"ok\",\"helperPid\":" + _owner._serverPid
                    + ",\"nonce\":\"" + root.GetProperty("nonce").GetString() + "\",\"protocol\":1,\"build\":\"test\"}",
                "fps" => "{\"v\":1,\"id\":" + id + ",\"ok\":true,\"code\":\"ok\",\"pid\":" + _owner._serverPid
                    + ",\"fps\":60,\"state\":\"ok\",\"seq\":1}",
                _ => "{\"v\":1,\"id\":" + id + ",\"ok\":true,\"code\":\"ok\"}",
            };
        }

        public void Dispose() => _owner.ChannelDisposed = true;
    }
}
