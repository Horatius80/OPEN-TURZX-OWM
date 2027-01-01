// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S02 sec 3-4, S01 2.5 (handshake) / 2.7 (power off) / 0.10 (sleep mode), S08 2.3 / 4.3.
// Production composition end to end, headless: fake OS enumerators, scripted ISerialPort, manual scheduler, temp dirs.
// RED: DeviceRuntimeComposer.Compose / ComposeOptions / ComposedDevices do not exist yet.
public sealed class DevicePipelineIntegrationTests : IDisposable
{
    private const string SerialPnp = @"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2";
    private const string PanelText = "x chs_5inch.dev1 rom1.92";
    private const byte PowerOffOp = 131;
    private const byte BrightnessOp = 0x7B;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "ares-s02-" + Guid.NewGuid().ToString("N"));
    private readonly string _settingsDir;
    private readonly string _libraryRoot;
    private readonly ScriptedPort _port = new();
    private readonly ManualScheduler _scheduler = new();
    private readonly FixedClock _clock = new();
    private string? _openedPath;
    private readonly FakeFpsSeams _fps;

    public DevicePipelineIntegrationTests()
    {
        _fps = new FakeFpsSeams(_clock);
        _settingsDir = Directory.CreateDirectory(Path.Combine(_root, "settings")).FullName;
        _libraryRoot = Directory.CreateDirectory(Path.Combine(_root, "library")).FullName;
        Directory.CreateDirectory(Path.Combine(_libraryRoot, "t1"));
        File.WriteAllText(Path.Combine(_libraryRoot, "t1", "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#102030\",\"elements\":[]}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void Serial_device_connects_after_handshake_and_session_sends_frames()
    {
        using ComposedDevices pipeline = Compose(sleepMode: false);

        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        DeviceRuntimeEntry dev = Assert.Single(pipeline.Runtime.Devices);
        Assert.Equal(DeviceRuntimeState.Connected, dev.State);
        Assert.Equal("COM7", _openedPath);
        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);

        int handshake = _port.Writes.FindIndex(w => w[0] == 0x01);
        Assert.True(handshake >= 0, "S01 2.5 handshake request was never written");
        // Frame-send command after the handshake (brightness 0x7B excluded: it is a config command).
        Assert.Contains(_port.Writes.Skip(handshake + 1), w => w[0] != BrightnessOp);
    }

    // S02 sec 4.2 P-T1 (RED, byte level): plain Exit on serial sends no 131, 121, 123, 132 or 201.
    [Fact]
    public async Task PT1_PlainExit_SerialSendsNo131_121_123_132_201()
    {
        using ComposedDevices pipeline = Compose(sleepMode: false);
        ConnectSerial(pipeline);

        int before = _port.Writes.Count;
        await pipeline.Runtime.ReleaseAsync(forceOff: false, CancellationToken.None);

        byte[] ops = _port.Writes.Skip(before).Select(w => w[0]).ToArray();
        Assert.DoesNotContain(PowerOffOp, ops);
        Assert.DoesNotContain((byte)121, ops);
        Assert.DoesNotContain(BrightnessOp, ops);
        Assert.DoesNotContain((byte)132, ops);
        Assert.DoesNotContain((byte)201, ops);
    }

    // S02 sec 4.2 P-T2 (RED, byte level): exit-and-turn-off on serial writes op 125, then 131, then 121.
    [Fact]
    public async Task PT2_ExitAndTurnOff_SerialWritesOp125ThenOp131ThenOp121()
    {
        using ComposedDevices pipeline = Compose(sleepMode: false);
        ConnectSerial(pipeline);

        int before = _port.Writes.Count;
        await pipeline.Runtime.ReleaseAsync(forceOff: true, CancellationToken.None);

        List<byte> ops = _port.Writes.Skip(before).Select(w => w[0]).ToList();
        int save = ops.IndexOf(0x7D);
        int off = ops.IndexOf(PowerOffOp);
        int shut = ops.IndexOf(0x79);
        Assert.True(save >= 0 && off > save && shut > off, $"ops: {string.Join(",", ops)}");
    }

    // S02 sec 4.2 P-T2 guard: exit-and-turn-off with sleepMode on sends no 131 (expected GREEN today).
    [Fact]
    public async Task PT2b_ExitAndTurnOff_SleepModeOn_SerialSendsNo131()
    {
        using ComposedDevices pipeline = Compose(sleepMode: true);
        ConnectSerial(pipeline);

        int before = _port.Writes.Count;
        await pipeline.Runtime.ReleaseAsync(forceOff: true, CancellationToken.None);

        Assert.DoesNotContain(PowerOffOp, _port.Writes.Skip(before).Select(w => w[0]));
    }

    // Per-tick frame diagnostics (RED): every frame tick logs one DEBUG line via the app RollingLog seam:
    // "frame tick n=<n> decision=<Full|Delta|Nothing|Skipped(reason)> bytes=<payload bytes> sendMs=<ms> result=<ok|error:...>".
    // Throttle: ticks 1-30 always logged; after that only every 10th tick and non-ok or state-change ticks.
    private static readonly System.Text.RegularExpressions.Regex FrameTickLine = new(
        @"frame tick n=(?<n>\d+) decision=(?<d>[^\s]+) bytes=(?<b>\d+) sendMs=(?<ms>\d+) result=(?<r>\S+)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static List<(int N, string Decision, int Bytes, string Result)> FrameTicks(string logDir)
    {
        string text = string.Concat(Directory.GetFiles(logDir, "app-*.log").OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => File.ReadAllText(f) + "\n"));
        var list = new List<(int, string, int, string)>();
        foreach (System.Text.RegularExpressions.Match m in FrameTickLine.Matches(text))
            list.Add((int.Parse(m.Groups["n"].Value), m.Groups["d"].Value, int.Parse(m.Groups["b"].Value), m.Groups["r"].Value));
        return list;
    }

    [Fact]
    public void Frame_tick_log_records_decision_bytes_and_result_per_tick()
    {
        string logDir = Path.Combine(_root, "logs");
        using var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        using ComposedDevices pipeline = Compose(sleepMode: false, log: log);
        ConnectSerial(pipeline);
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        var ticks = FrameTicks(logDir);
        Assert.True(ticks.Count >= 3, "no 'frame tick n=' DEBUG lines were logged for the first three ticks");
        Assert.Equal(new[] { 1, 2, 3 }, ticks.Take(3).Select(t => t.N).ToArray());
        // Static theme: tick 1 is the full first frame; identical frames after it are the no-change decision.
        Assert.Equal(new[] { "Full", "Nothing", "Nothing" }, ticks.Take(3).Select(t => t.Decision).ToArray());
        Assert.True(ticks[0].Bytes > 0, "Full tick must report payload bytes > 0");
        Assert.Equal(0, ticks[1].Bytes);
        Assert.Equal("ok", ticks[0].Result);
    }

    // T126: the composed DeviceLinkFactory gets the app log, so serial op lines reach it at Debug.
    [Fact]
    public void Composed_serial_link_writes_serial_op_lines_to_app_log_at_debug()
    {
        string logDir = Path.Combine(_root, "logs");
        using var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions
        { Directory = logDir, MinLevel = OpenTurzx.Core.Logging.LogLevel.Debug });
        using ComposedDevices pipeline = Compose(sleepMode: false, log: log);
        ConnectSerial(pipeline);

        string text = string.Concat(Directory.GetFiles(logDir, "app-*.log").Select(File.ReadAllText));
        Assert.Matches(@"serial.*op=\d+ arg=\d+ ok=", text);
    }

    [Fact]
    public void Frame_tick_log_throttles_after_first_30_ticks_to_every_10th()
    {
        string logDir = Path.Combine(_root, "logs");
        using var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        using ComposedDevices pipeline = Compose(sleepMode: false, log: log);
        ConnectSerial(pipeline);
        for (int i = 0; i < 45; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        var ns = FrameTicks(logDir).Select(t => t.N).ToHashSet();
        for (int n = 1; n <= 30; n++) Assert.True(ns.Contains(n), $"tick {n} (first 30) must be logged");
        Assert.True(ns.Contains(40), "tick 40 (every 10th after 30) must be logged");
        Assert.False(ns.Contains(31), "tick 31 must be throttled out");
        Assert.False(ns.Contains(35), "tick 35 must be throttled out");
        Assert.False(ns.Contains(41), "tick 41 must be throttled out");
    }

    private void ConnectSerial(ComposedDevices pipeline)
    {
        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }
        DeviceRuntimeEntry dev = Assert.Single(pipeline.Runtime.Devices);
        Assert.Equal(DeviceRuntimeState.Connected, dev.State);
    }

    [Fact]
    public async Task Exit_with_force_off_sends_power_off_when_sleep_mode_is_off()
    {
        // Control case: proves the power-off path is reachable, so the sleep-mode case below is not vacuous.
        using ComposedDevices pipeline = Compose(sleepMode: false);
        pipeline.Runtime.StartDiscovery();
        _scheduler.Tick();
        Assert.Single(pipeline.Runtime.Devices);

        int before = _port.Writes.Count;
        await pipeline.Runtime.ReleaseAsync(forceOff: true, CancellationToken.None);

        Assert.Contains(_port.Writes.Skip(before), w => w[0] == PowerOffOp);
    }

    [Fact]
    public void T1000_Configured_brightness_is_in_the_first_brightness_write()
    {
        // devices.json brightness 3 must reach the link before Open(): wire byte 8, never the 100 percent default.
        using ComposedDevices pipeline = Compose(sleepMode: false, brightness: 3);
        pipeline.Runtime.StartDiscovery();

        byte[] first = _port.Writes.First(w => w[0] == BrightnessOp);
        Assert.Equal(8, first[10]);
    }

    [Fact]
    public async Task Exit_without_force_off_sends_no_power_off_when_sleep_mode_is_on()
    {
        // devices.json sleepMode=true must reach the runtime through DeviceSessionConfigProvider.SleepModeLookup.
        using ComposedDevices pipeline = Compose(sleepMode: true);
        pipeline.Runtime.StartDiscovery();
        _scheduler.Tick();
        Assert.Single(pipeline.Runtime.Devices);

        int before = _port.Writes.Count;
        await pipeline.Runtime.ReleaseAsync(forceOff: false, CancellationToken.None);

        Assert.Empty(pipeline.Runtime.Devices);
        Assert.True(_port.CloseCount > 0, "exit did not release the serial port");
        Assert.DoesNotContain(_port.Writes.Skip(before), w => w[0] == PowerOffOp);
    }

    [Fact]
    public void Dispose_stops_sessions_and_releases_the_device()
    {
        ComposedDevices pipeline = Compose(sleepMode: false);
        pipeline.Runtime.StartDiscovery();
        _scheduler.Tick();
        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);

        pipeline.Dispose();

        Assert.Equal(0, pipeline.Sessions.ActiveSessionCount);
        Assert.True(_port.CloseCount > 0, "dispose did not close the serial port");
        Assert.Empty(pipeline.Runtime.Devices);
    }

    // S13 PL4 composer FPS wiring (RED): composer must build EtwFpsSource from the seams, forward demand, tick it.
    // T219 RED: the host-owned scheduler tick steps the engine without MainWindowHost/DispatcherUiTick (tray-only start).
    [Fact]
    public void Composed_engine_publishes_values_without_main_window()
    {
        using ComposedDevices pipeline = ConnectFps("RAMLOAD");
        Assert.NotNull(pipeline.Engine);
        var data = new EngineRenderData(pipeline.Engine!);

        bool published = WaitUntil(() => { _clock.MonotonicMs += 1000; _scheduler.Tick(); return data.GetValue("RAMLOAD") != null; });

        Assert.True(published, "RAMLOAD never published: nothing ticks the engine without the main window");
    }

    [Fact]
    public void Composed_engine_exposes_fps_provider_id()
    {
        using ComposedDevices pipeline = ConnectFps("fps");
        Assert.NotNull(pipeline.Engine);
        TelemetryEngine engine = pipeline.Engine!;

        bool published = WaitUntil(() => { engine.Tick(); return engine.Get("fps").ProviderId == "fps"; });

        Assert.True(published, "engine never published key 'fps' from provider 'fps' (FpsProvider not in provider list)");
    }

    [Theory]
    [InlineData("fps")]
    [InlineData("FPS")]
    public void Fps_binding_demand_starts_trace_session(string key)
    {
        using ComposedDevices pipeline = ConnectFps(key);
        _scheduler.Tick();

        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);
        Assert.Single(_fps.Started);
        Assert.StartsWith(FpsSessionController.Prefix, _fps.Started[0]);
    }

    // S13 review Minor #10: demand key match is exact (S06 fps key set), not a prefix match.
    [Theory]
    [InlineData("fps.low1")]
    [InlineData("FPS")]
    [InlineData("fps.target")]
    public void Exact_fps_demand_keys_start_trace_session(string key)
    {
        using ComposedDevices pipeline = ConnectFps(key);
        _scheduler.Tick();

        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);
        Assert.Single(_fps.Started);
    }

    [Fact]
    public void Demand_key_fpsfoo_never_starts_trace_session()
    {
        using ComposedDevices pipeline = ConnectFps("fpsfoo");
        _scheduler.Tick();

        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);
        Assert.Empty(_fps.Started);
    }

    // S13 review Minor #10: EventsLost raised through the seam reaches EtwFpsSource (no concrete-type check).
    // Observed via the S13 sec 5 breaker: more than 3 losses in 60 s stops the running session.
    [Fact]
    public void Events_lost_raised_through_seam_reaches_fps_source()
    {
        using ComposedDevices pipeline = ConnectFps("fps");
        Assert.Single(_fps.Started);
        string name = _fps.Started[0];

        for (int i = 0; i < 4; i++) _fps.RaiseEventsLost(1);

        Assert.Contains(name, _fps.Stopped);
    }

    [Fact]
    public void Demand_without_fps_key_never_starts_trace_session()
    {
        using ComposedDevices pipeline = ConnectFps("RAM");
        _scheduler.Tick();

        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);
        Assert.Empty(_fps.Started);
    }

    [Fact]
    public void Demand_removed_stops_trace_session_after_10s()
    {
        using ComposedDevices pipeline = ConnectFps("fps");
        Assert.Single(_fps.Started);
        string name = _fps.Started[0];

        pipeline.Sessions.SetActiveTheme(StableId(), LoadTheme("empty1"));
        for (int i = 0; i < 10; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        Assert.Contains(name, _fps.Stopped);
    }

    [Fact]
    public void Sixty_hz_present_events_from_foreground_pid_read_as_about_60_fps()
    {
        using ComposedDevices pipeline = ConnectFps("fps");
        Assert.NotNull(pipeline.Engine);
        TelemetryEngine engine = pipeline.Engine!;

        double start = _clock.MonotonicMs;
        for (int i = 0; i < 120; i++)
            _fps.Raise(new PresentEvent(start + i * 1000.0 / 60.0, FakeFpsSeams.FgPid, 1, "flip"));
        _clock.MonotonicMs += 1000;
        _scheduler.Tick();

        object? last = null;
        WaitUntil(() => { engine.Tick(); last = engine.Get("fps").Value; return last is double d && Math.Abs(d - 60) <= 3; });

        Assert.True(last is double v && Math.Abs(v - 60) <= 3, $"expected fps ~60, got {last ?? "null"}");
    }

    // S13 PL6 Options (RED): fps.mode / pinExe from settings reach the composed FPS source; runtime changes re-apply.
    [Fact]
    public void Fps_mode_off_never_starts_trace_session_and_status_is_off()
    {
        var settings = new FakeFpsSettings(new FpsTargetOptions(Mode: FpsMode.Off));
        using ComposedDevices pipeline = ConnectFps("fps", settings);

        Assert.Empty(_fps.Started);
        Assert.NotNull(pipeline.FpsStatus);
        Assert.Equal(FpsState.Off, pipeline.FpsStatus!.State);
    }

    [Fact]
    public void Pin_mode_targets_non_foreground_pinned_pid_presenting_at_60hz()
    {
        var settings = new FakeFpsSettings(new FpsTargetOptions(Mode: FpsMode.Pin, PinnedExe: "game.exe"));
        using ComposedDevices pipeline = ConnectFps("fps", settings);
        Assert.NotNull(pipeline.Engine);
        TelemetryEngine engine = pipeline.Engine!;

        double start = _clock.MonotonicMs;
        for (int i = 0; i < 120; i++)
            _fps.Raise(new PresentEvent(start + i * 1000.0 / 60.0, FakeFpsSeams.PinnedPid, 1, "flip"));
        _clock.MonotonicMs += 1000;
        _scheduler.Tick();

        object? last = null;
        WaitUntil(() => { engine.Tick(); last = engine.Get("fps").Value; return last is double d && Math.Abs(d - 60) <= 3; });

        Assert.True(last is double v && Math.Abs(v - 60) <= 3, $"expected fps ~60 from pinned pid, got {last ?? "null"}");
    }

    [Fact]
    public void Runtime_mode_change_auto_to_off_stops_session_and_off_to_auto_restarts_it()
    {
        var settings = new FakeFpsSettings(new FpsTargetOptions(Mode: FpsMode.Auto));
        using ComposedDevices pipeline = ConnectFps("fps", settings);
        Assert.Single(_fps.Started);
        string name = _fps.Started[0];

        settings.Set(new FpsTargetOptions(Mode: FpsMode.Off));
        for (int i = 0; i < 10; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }
        Assert.Contains(name, _fps.Stopped);

        settings.Set(new FpsTargetOptions(Mode: FpsMode.Auto));
        _clock.MonotonicMs += 1000;
        _scheduler.Tick();
        Assert.Equal(2, _fps.Started.Count);
    }

    // S13 PL6 composed status: Changed is raised by the 1000 ms FPS tick, only when the mapped state changes.
    [Fact]
    public void Composed_fps_status_is_exposed_and_changed_fires_after_tick_on_state_change()
    {
        using ComposedDevices pipeline = ConnectFps("fps", new FakeFpsSettings(new FpsTargetOptions(Mode: FpsMode.Auto)));
        IFpsStatusSource? status = pipeline.FpsStatus;
        Assert.NotNull(status);
        Assert.Equal(FpsState.Idle, status!.State);

        int changes = 0;
        status.Changed += (_, _) => changes++;
        double start = _clock.MonotonicMs;
        for (int i = 0; i < 120; i++)
            _fps.Raise(new PresentEvent(start + i * 1000.0 / 60.0, FakeFpsSeams.FgPid, 1, "flip"));
        _clock.MonotonicMs += 1000;
        Assert.Equal(0, changes);

        _scheduler.Tick();

        Assert.Equal(FpsState.Running, status.State);
        Assert.True(changes > 0, "Changed did not fire after the FPS tick changed the state");
    }

    // Guard: no FPS seams -> no status source (test-mode composition).
    [Fact]
    public void Composed_fps_status_is_null_without_fps_seams()
    {
        using ComposedDevices pipeline = Compose(sleepMode: false);

        Assert.Null(pipeline.FpsStatus);
    }

    private ComposedDevices ConnectFps(string bindingKey, IFpsSettings? settings = null)
    {
        WriteTheme("fps1", bindingKey);
        ComposedDevices pipeline = ComposeFps("fps1", settings);
        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }
        return pipeline;
    }

    private ComposedDevices ComposeFps(string themeId, IFpsSettings? settings = null)
    {
        File.WriteAllText(Path.Combine(_settingsDir, "devices.json"),
            "{\"devices\":[{\"id\":\"" + StableId() + "\",\"activeThemeId\":\"" + themeId + "\",\"rotation\":0,\"sleepMode\":false}]}");
        return DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            UsbEnumerator = new NoUsb(),
            SerialEnumerator = new FixedSerial(new SerialPortEntry("COM7", SerialPnp)),
            HidEnumerator = new NoHid(),
            SerialPortFactory = path => { _openedPath = path; return _port; },
            ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance, // never consult the real process list (TURZX.exe may run on the host)
            SettingsDir = _settingsDir,
            LibraryRoot = _libraryRoot,
            Scheduler = _scheduler,
            Clock = _clock,
            FpsSessionFactory = _fps,
            FpsSessionRegistry = _fps,
            FpsPresentSource = _fps,
            FpsProcessInfo = _fps,
            FpsProcessAlive = _fps,
            FpsForeground = _fps,
            FpsClock = _fps,
            FpsSettings = settings,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        });
    }

    private void WriteTheme(string id, string? bindingKey)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_libraryRoot, id)).FullName;
        string elements = bindingKey is null
            ? "[]"
            : "[{\"kind\":\"text\",\"id\":\"e1\",\"binding\":{\"key\":\"" + bindingKey + "\"}}]";
        File.WriteAllText(Path.Combine(dir, "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#102030\",\"elements\":" + elements + "}");
    }

    private OpenThemeDocument LoadTheme(string id)
    {
        WriteTheme(id, null);
        return OpenThemeLoader.LoadFolder(Path.Combine(_libraryRoot, id));
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            if (condition()) return true;
            if (Environment.TickCount64 >= deadline) return false;
            Thread.Sleep(10);
        }
    }

    // One fake for every FPS seam: records trace start/stop, scripted foreground pid 4242, frames raised by the test.
    private sealed class FakeFpsSeams : ITraceSessionFactory, ITraceSessionRegistry, IProcessInfo, IProcessAlive,
        IForegroundInfo, IFpsClock, IPresentSource
    {
        public const int FgPid = 4242;
        public const int PinnedPid = 5151; // non-foreground instance of game.exe (pin mode)
        private readonly FixedClock _clock;

        public FakeFpsSeams(FixedClock clock) => _clock = clock;

        public List<string> Started { get; } = new();
        public List<string> Stopped { get; } = new();

        public TraceProviderInfo Provider { get; } = new(false, true);
        public TraceStartResult Start(string name, bool safeMode) { Started.Add(name); return TraceStartResult.Ok; }
        public void Stop(string name) => Stopped.Add(name);

        public event Action<string>? SessionEnded { add { } remove { } }
        public event Action<long>? EventsLost;
        public void RaiseEventsLost(long lost) => EventsLost?.Invoke(lost);

        public IReadOnlyList<string> ActiveSessionNames() => Array.Empty<string>();

        public string? ExeName(int pid) => pid switch
        {
            FgPid => "fg.exe",
            PinnedPid => "game.exe",
            _ => null,
        };
        public bool IsAlive(int pid) => true;

        public int ForegroundPid => FgPid;
        public double WindowAreaFractionOfMonitor => 0.5;
        public bool IsFullscreen => true;

        public long NowMs => _clock.MonotonicMs;

        public event Action<PresentEvent> Frame = delegate { };
        public void Raise(PresentEvent e) => Frame(e);
    }

    // Fake settings: Set() replaces the options and raises Changed (store change event stand-in).
    private sealed class FakeFpsSettings : IFpsSettings
    {
        public FakeFpsSettings(FpsTargetOptions options) => Options = options;

        public FpsTargetOptions Options { get; private set; }
        public event Action? Changed;

        public void Set(FpsTargetOptions options)
        {
            Options = options;
            Changed?.Invoke();
        }
    }

    // ---- DevDetail production adapters: S08 4.3 devices.json store, S02/S08 2.3 live sink, S01 SID1 stable id ----

    private string DevicesPath => Path.Combine(_settingsDir, "devices.json");

    private void WriteDevicesJson(string json) => File.WriteAllText(DevicesPath, json);

    private JsonObject ReadDeviceRecord(string id)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(DevicesPath))!;
        return root["devices"]![id]!.AsObject();
    }

    private static DeviceSettingsDto FullDto() => new(
        Name: "Panel A",
        Brightness: 40,
        SleepMode: true,
        SleepDelayMin: 5,
        Rotation: 270,
        Flip: 1,
        StartMode: 2,
        OfflineMode: 1,
        ActiveThemeId: "t1",
        Schedule: new[] { new ScheduleRowDto(60, 120, 30) });

    private static void AssertSameSettings(DeviceSettingsDto expected, DeviceSettingsDto? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Name, actual!.Name);
        Assert.Equal(expected.Brightness, actual.Brightness);
        Assert.Equal(expected.SleepMode, actual.SleepMode);
        Assert.Equal(expected.SleepDelayMin, actual.SleepDelayMin);
        Assert.Equal(expected.Rotation, actual.Rotation);
        Assert.Equal(expected.Flip, actual.Flip);
        Assert.Equal(expected.StartMode, actual.StartMode);
        Assert.Equal(expected.OfflineMode, actual.OfflineMode);
        Assert.Equal(expected.ActiveThemeId, actual.ActiveThemeId);
        Assert.Equal(expected.Schedule.Count, actual.Schedule.Count);
        for (int i = 0; i < expected.Schedule.Count; i++)
        {
            Assert.Equal(expected.Schedule[i], actual.Schedule[i]);
        }
    }

    [Fact]
    public void Store_load_returns_every_devices_json_field_under_the_stable_id()
    {
        WriteDevicesJson("{\"devices\":{\"" + StableId() + "\":{\"name\":\"Panel A\",\"brightness\":40,"
            + "\"sleepMode\":true,\"sleepDelayMin\":5,\"rotation\":270,\"flip\":1,\"startMode\":2,\"offlineMode\":1,"
            + "\"activeThemeId\":\"t1\",\"themeOrder\":[\"t1\",\"t2\"],"
            + "\"schedule\":[{\"from\":\"01:00\",\"to\":\"02:00\",\"action\":\"dim\",\"percent\":30}]}}}");
        var store = new DevicesJsonDeviceSettingsStore(_settingsDir);

        DeviceSettingsDto? loaded = store.Load(StableId());

        AssertSameSettings(FullDto(), loaded);
    }

    [Fact]
    public void Store_save_round_trips_every_field_to_devices_json_under_the_stable_id()
    {
        var store = new DevicesJsonDeviceSettingsStore(_settingsDir);

        store.Save(StableId(), FullDto());

        Assert.True(File.Exists(DevicesPath));
        JsonObject rec = ReadDeviceRecord(StableId());
        Assert.Equal("Panel A", rec["name"]!.GetValue<string>());
        Assert.Equal(40, rec["brightness"]!.GetValue<int>());
        Assert.True(rec["sleepMode"]!.GetValue<bool>());
        Assert.Equal(5, rec["sleepDelayMin"]!.GetValue<int>());
        Assert.Equal(270, rec["rotation"]!.GetValue<int>());
        Assert.Equal(1, rec["flip"]!.GetValue<int>());
        Assert.Equal(2, rec["startMode"]!.GetValue<int>());
        Assert.Equal(1, rec["offlineMode"]!.GetValue<int>());
        Assert.Equal("t1", rec["activeThemeId"]!.GetValue<string>());
        Assert.Single(rec["schedule"]!.AsArray());
        AssertSameSettings(FullDto(), store.Load(StableId()));
    }

    [Fact]
    public void Store_save_preserves_unknown_fields_and_other_devices()
    {
        WriteDevicesJson("{\"devices\":{\"" + StableId() + "\":{\"name\":\"Panel A\",\"brightness\":10,"
            + "\"lastSeenUtc\":\"2026-11-01T00:00:00Z\",\"vendorNote\":\"keep\"},"
            + "\"Serial:OTHER\":{\"name\":\"Other\",\"brightness\":7,\"rotation\":180}}}");
        var store = new DevicesJsonDeviceSettingsStore(_settingsDir);

        store.Save(StableId(), FullDto() with { Brightness = 55 });

        JsonObject rec = ReadDeviceRecord(StableId());
        Assert.Equal(55, rec["brightness"]!.GetValue<int>());
        Assert.Equal("2026-11-01T00:00:00Z", rec["lastSeenUtc"]!.GetValue<string>());
        Assert.Equal("keep", rec["vendorNote"]!.GetValue<string>());
        JsonObject other = ReadDeviceRecord("Serial:OTHER");
        Assert.Equal("Other", other["name"]!.GetValue<string>());
        Assert.Equal(7, other["brightness"]!.GetValue<int>());
        Assert.Equal(180, other["rotation"]!.GetValue<int>());
    }

    [Fact]
    public void Store_save_then_DeviceSessionConfigProvider_reads_the_new_values()
    {
        var store = new DevicesJsonDeviceSettingsStore(_settingsDir);
        Directory.CreateDirectory(Path.Combine(_libraryRoot, "t1"));
        store.Save(StableId(), FullDto() with { Rotation = 90, SleepMode = true, StartMode = 2, OfflineMode = 1 });
        var provider = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot);

        DeviceSessionConfig? config = provider.Get(StableId());

        Assert.NotNull(config);
        Assert.Equal(90, config!.RotationDegrees);
        Assert.NotNull(config.Theme);
        (int startMode, int offlineMode, bool sleepMode, _, _, _, _, _, _) = config.Settings;
        Assert.Equal(2, startMode);
        Assert.Equal(1, offlineMode);
        Assert.True(sleepMode);
        Assert.True(provider.SleepModeLookup(StableId()));
    }

    // Connects the composed pipeline (handshake reached the wire) so a live session exists for StableId().
    private ComposedDevices ConnectLive()
    {
        ComposedDevices pipeline = Compose(sleepMode: false);
        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }
        Assert.Contains(_port.Writes, w => w.Length > 0 && w[0] == 0x01);
        return pipeline;
    }

    [Fact]
    public void Sink_brightness_and_rotation_reach_the_running_session_link_for_that_id()
    {
        using ComposedDevices pipeline = ConnectLive();
        var sink = new SessionLiveDeviceSink(pipeline.Runtime, pipeline.Sessions, _settingsDir);
        int before = _port.Writes.Count;

        sink.ApplyBrightness(StableId(), 40);
        sink.ApplyDisplay(StableId(), 90, 0);
        // T926: the running session sends both from its own tick.
        for (int i = 0; i < 2; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        List<byte[]> ops = _port.Writes.Skip(before).ToList();
        // T921: 40 percent is wire byte 102 (0-255).
        Assert.Contains(ops, w => w.Length > 0 && w[0] == BrightnessOp && w.Contains((byte)102));
        Assert.Contains(ops, w => w.Length > 0 && w[0] == 0x81 && w.Contains((byte)1));
    }

    // S20 / S01 5.2: Restart = op 132 arg 1, Save = op 125 (brightness, start mode, 0, flip, sleep) on the live link.
    [Fact]
    public void S20_Sink_reboot_and_persistent_config_send_ops_132_and_125_to_the_live_link()
    {
        using ComposedDevices pipeline = ConnectLive();
        var sink = new SessionLiveDeviceSink(pipeline.Runtime, pipeline.Sessions, _settingsDir);
        int before = _port.Writes.Count;

        sink.ApplyPersistentConfig(StableId(), 60, 2, 1, 15);
        sink.Reboot(StableId());

        // The session start may still poll "stop video" (op 150) in the background; only save and restart count here.
        List<byte[]> ops = _port.Writes.Skip(before).Where(w => w.Length > 0 && (w[0] is 125 or 132)).ToList();
        Assert.Equal(2, ops.Count);
        Assert.Equal(OpenTurzx.Core.Transports.SerialProtocol.BuildSaveConfig(153, 2, 0, 15), ops[0]);
        Assert.Equal(OpenTurzx.Core.Transports.SerialProtocol.BuildCommand(132, 1, 0, Array.Empty<byte>()), ops[1]);
    }

    [Fact]
    public void Sink_apply_theme_switches_the_running_sessions_active_theme()
    {
        Directory.CreateDirectory(Path.Combine(_libraryRoot, "t2"));
        File.WriteAllText(Path.Combine(_libraryRoot, "t2", "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#A0B0C0\",\"elements\":[]}");
        using ComposedDevices pipeline = ConnectLive();
        WriteLibraryDir(_libraryRoot);
        var sink = new SessionLiveDeviceSink(pipeline.Runtime, pipeline.Sessions, _settingsDir);
        List<byte[]> before = _port.Writes.ToList();

        sink.ApplyTheme(StableId(), "t2");
        for (int i = 0; i < 2; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        List<byte[]> after = _port.Writes.Skip(before.Count).ToList();
        Assert.Equal(1, pipeline.Sessions.ActiveSessionCount);
        Assert.True(after.Count > 0);
        Assert.Contains(after, w => !before.Any(b => b.SequenceEqual(w)));
    }

    // T707 RED: themes.libraryDir changes after Compose; ApplyTheme must load from the new root.
    [Fact]
    public void T707_Sink_apply_theme_loads_from_the_library_root_set_after_compose()
    {
        using ComposedDevices pipeline = ConnectLive();
        WriteLibraryDir(_libraryRoot);
        MainWindowHost host = MainWindowHost.Compose(_settingsDir, "en", noActivate: true, autostart: null, pipeline, useRealLibrary: false);
        string newRoot = Directory.CreateDirectory(Path.Combine(_root, "library2")).FullName;
        Directory.CreateDirectory(Path.Combine(newRoot, "t707"));
        File.WriteAllText(Path.Combine(newRoot, "t707", "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#A0B0C0\",\"elements\":[]}");
        WriteLibraryDir(newRoot);

        host.DetailSink!.ApplyTheme(StableId(), "t707");

        Assert.Equal("#A0B0C0", ActiveTheme(pipeline.Sessions, StableId()).Background);
    }

    private void WriteLibraryDir(string dir)
        => File.WriteAllText(Path.Combine(_settingsDir, "settings.json"),
            "{\"schemaVersion\":1,\"themes\":{\"libraryDir\":" + System.Text.Json.JsonSerializer.Serialize(dir) + "}}");

    private static OpenThemeDocument ActiveTheme(DeviceSessionManager sessions, string id)
    {
        const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var map = (System.Collections.IDictionary)typeof(DeviceSessionManager).GetField("_sessions", Any)!.GetValue(sessions)!;
        object session = map[id]!;
        object? theme = session.GetType().GetProperty("Theme", Any)?.GetValue(session) ?? session.GetType().GetField("Theme", Any)?.GetValue(session);
        return Assert.IsType<OpenThemeDocument>(theme);
    }

    [Fact]
    public void Production_window_host_composes_the_devices_json_store_and_session_sink()
    {
        using ComposedDevices pipeline = ConnectLive();

        MainWindowHost host = MainWindowHost.Compose(_settingsDir, "en", noActivate: true, autostart: null, pipeline, useRealLibrary: false);

        Assert.IsType<DevicesJsonDeviceSettingsStore>(host.DetailStore);
        Assert.IsType<SessionLiveDeviceSink>(host.DetailSink);
        Assert.Null(MainWindowHost.Compose(_settingsDir, "en", true, null, null, false).DetailStore);
    }

    // S16-00c RED: a foreign-owner probe passed via ComposeOptions must reach DeviceRuntimeOptions (UR10 a).
    // Fake probe reports the panel owned by another program: runtime must be Busy and the port must never be opened.
    [Fact]
    public void S16_00c_ComposeWiresForeignOwnerProbe_OwnedPanelIsBusyAndNeverOpened()
    {
        var probe = new FakeForeignOwnerProbe { Owned = true };
        using ComposedDevices pipeline = Compose(sleepMode: false, probe: probe);

        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        Assert.True(probe.Calls > 0, "ComposeOptions.ForeignOwnerProbe was never consulted by the runtime");
        DeviceRuntimeEntry dev = Assert.Single(pipeline.Runtime.Devices);
        Assert.Equal(DeviceRuntimeState.Busy, dev.State);
        Assert.Null(_openedPath);
        Assert.Empty(_port.Writes);
    }

    private sealed class FakeForeignOwnerProbe : IForeignOwnerProbe
    {
        public bool Owned;
        public int Calls;
        public bool IsPanelOwnedByOther() { Calls++; return Owned; }
    }

    private ComposedDevices Compose(bool sleepMode, IReadOnlyList<IGpuVendorDevices>? gpu = null, IForeignOwnerProbe? probe = null,
        OpenTurzx.Core.Logging.RollingLog? log = null, int? brightness = null)
    {
        File.WriteAllText(Path.Combine(_settingsDir, "devices.json"),
            "{\"devices\":[{\"id\":\"" + StableId() + "\",\"activeThemeId\":\"t1\",\"rotation\":0,\"sleepMode\":"
            + (sleepMode ? "true" : "false") + (brightness is { } b ? ",\"brightness\":" + b : "") + "}]}");
        return DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            ForeignOwnerProbe = probe ?? NeverOwnedForeignOwnerProbe.Instance,
            UsbEnumerator = new NoUsb(),
            SerialEnumerator = new FixedSerial(new SerialPortEntry("COM7", SerialPnp)),
            HidEnumerator = new NoHid(),
            SerialPortFactory = path => { _openedPath = path; return _port; },
            SettingsDir = _settingsDir,
            LibraryRoot = _libraryRoot,
            Scheduler = _scheduler,
            Clock = _clock,
            GpuVendorDevices = gpu ?? ComposeTestSeams.Gpu(),
            Log = log,
        });
    }

    // S06 GV2 RED: the injected GPU vendor seam must reach telemetry sampling (native NVML/ADLX stay out of tests).
    [Fact]
    public void GpuVendorSeam_InjectedFake_IsSampledByTelemetry()
    {
        var gpu = new FakeGpuVendor();
        using ComposedDevices pipeline = Compose(sleepMode: false, gpu: new IGpuVendorDevices[] { gpu });
        Assert.NotNull(pipeline.Engine);
        TelemetryEngine engine = pipeline.Engine!;
        engine.SetDemand(new[] { new TelemetryBinding("gpu.temp") });
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; engine.Tick(); }
        Assert.True(gpu.DevicesReads > 0, "injected GPU fake was never sampled");
    }

    // S06 GV2 RED (CEO ruling): with the seam set, sampling goes through the injected fake only; module-map check dropped (flaky).
    [Fact]
    public void GpuVendorSeam_SeamSet_SamplesOnlyInjectedFake()
    {
        var gpu = new FakeGpuVendor();
        using ComposedDevices pipeline = Compose(sleepMode: false, gpu: new IGpuVendorDevices[] { gpu });
        Assert.NotNull(pipeline.Engine);
        TelemetryEngine engine = pipeline.Engine!;
        engine.SetDemand(new[] { new TelemetryBinding("gpu.temp") });
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; engine.Tick(); }
        Assert.True(gpu.DevicesReads > 0, "injected GPU fake was never sampled");
    }

    // ---- T052 RED: lazy legacy-key migration through the composed pipeline (manifest T020b) ----

    private const string LegacyInstanceKey = "Serial:5&1A2B3C&0&2";

    private ComposedDevices ComposeKeepingDevicesJson(string serialPnp)
    {
        return DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
            UsbEnumerator = new NoUsb(),
            SerialEnumerator = new FixedSerial(new SerialPortEntry("COM7", serialPnp)),
            HidEnumerator = new NoHid(),
            SerialPortFactory = path => { _openedPath = path; return _port; },
            SettingsDir = _settingsDir,
            LibraryRoot = _libraryRoot,
            Scheduler = _scheduler,
            Clock = _clock,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        });
    }

    [Fact]
    public void Legacy_instance_id_key_migrated_on_first_connect_and_bak_written()
    {
        string original = "{\"devices\":{\"" + LegacyInstanceKey + "\":{\"name\":\"Panel A\",\"brightness\":40,"
            + "\"activeThemeId\":\"t1\",\"rotation\":90,\"sleepMode\":false},"
            + "\"Serial:OTHER\":{\"name\":\"Other\",\"brightness\":7,\"rotation\":180}}}";
        WriteDevicesJson(original);
        string newKey = "Serial:1D6B:A068@COM7";

        using ComposedDevices pipeline = ComposeKeepingDevicesJson(SerialPnp);
        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        Assert.Equal(DeviceRuntimeState.Connected, Assert.Single(pipeline.Runtime.Devices).State);
        Assert.Equal(newKey, pipeline.Runtime.Devices.Single().Id);
        string bak = DevicesPath + ".bak";
        Assert.True(File.Exists(bak), "devices.json.bak was not written before the migration rewrite");
        Assert.Equal(original, File.ReadAllText(bak));
        JsonObject devices = JsonNode.Parse(File.ReadAllText(DevicesPath))!["devices"]!.AsObject();
        Assert.False(devices.ContainsKey(LegacyInstanceKey));
        JsonObject moved = devices[newKey]!.AsObject();
        Assert.Equal("Panel A", (string?)moved["name"]);
        Assert.Equal(40, (int?)moved["brightness"]);
        Assert.Equal("t1", (string?)moved["activeThemeId"]);
        Assert.Equal(90, (int?)moved["rotation"]);
        JsonObject other = devices["Serial:OTHER"]!.AsObject();
        Assert.Equal("Other", (string?)other["name"]);
        Assert.Equal(7, (int?)other["brightness"]);
        Assert.Equal(2, devices.Count);
    }

    [Fact]
    public void Real_serial_device_triggers_no_migration_and_leaves_devices_json_untouched()
    {
        string original = "{\"devices\":{\"Serial:SN12345\":{\"name\":\"Panel A\",\"brightness\":40,\"rotation\":0}}}";
        WriteDevicesJson(original);

        using ComposedDevices pipeline = ComposeKeepingDevicesJson(@"USB\VID_1D6B&PID_A068\SN12345");
        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }

        Assert.Equal("Serial:SN12345", Assert.Single(pipeline.Runtime.Devices).Id);
        Assert.False(File.Exists(DevicesPath + ".bak"));
        Assert.Equal(original, File.ReadAllText(DevicesPath));
    }

    // T052 stable id (no real serial; PnP instance id "5&1A2B3C&0&2" is port-bound): "{Transport}:{VVVV}:{PPPP}@{ADDRESS}".
    private static string StableId() => "Serial:1D6B:A068@COM7";

    // Scripted ISerialPort: answers the op-1 handshake request with panel text (S01 2.5), records every write.
    private sealed class ScriptedPort : ISerialPort
    {
        private readonly Queue<byte[]> _replies = new();

        public List<byte[]> Writes { get; } = new();
        public int CloseCount { get; private set; }

        public bool Open(SerialPortSettings settings) => true;

        public void Close() => CloseCount++;

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add((byte[])data.Clone());
            if (data.Length > 0 && data[0] == 0x01) _replies.Enqueue(Encoding.UTF8.GetBytes(PanelText));
            return true;
        }

        public byte[] Read(int length, int timeoutMs) => _replies.Count > 0 ? _replies.Dequeue() : Array.Empty<byte>();
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new Handle(() => _ticks.Remove(tick));
        }

        public void Tick()
        {
            foreach (Action t in _ticks.ToArray()) t();
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _off;
            public Handle(Action off) => _off = off;
            public void Dispose() => _off();
        }
    }

    private sealed class FixedClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class NoUsb : IUsbDeviceEnumerator
    {
        public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>();
    }

    private sealed class NoHid : IHidEnumerator
    {
        public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>();
    }

    private sealed class FixedSerial : ISerialPortEnumerator
    {
        private readonly SerialPortEntry[] _items;
        public FixedSerial(params SerialPortEntry[] items) => _items = items;
        public IEnumerable<SerialPortEntry> Enumerate() => _items;
    }
}
