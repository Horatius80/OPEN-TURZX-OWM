// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 SCOPE3 / SCOPE11 RED end to end: the real MainWindow composed like production (MainWindowHost.Compose,
// the path AppBootstrap uses) is driven through the UIA SelectionItem pattern (no input emulation, off-screen).
// Selecting Imperial must persist display.units and must reach a running session without reconnect.
// RED: MainWindowHost never calls DisplayUnitsLive.Wire, so the session keeps Fahrenheit=false.
[Collection("Views")]
public sealed class S08ScopeUnitsE2ERedTests : IDisposable
{
    private const string Theme = """{"schemaVersion":"1.0","name":"Units","canvas":{"width":640,"height":480},"elements":[]}""";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s08-units-e2e", Guid.NewGuid().ToString("N"));
    private string SettingsDir => Path.Combine(_dir, "settings");
    private string LibraryRoot => Path.Combine(_dir, "themes");

    public S08ScopeUnitsE2ERedTests()
    {
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(Path.Combine(LibraryRoot, "t1"));
        File.WriteAllText(Path.Combine(LibraryRoot, "t1", "theme.json"), Theme);
        File.WriteAllText(Path.Combine(SettingsDir, "settings.json"), """{"schemaVersion":1,"display":{"units":"metric"}}""");
        File.WriteAllText(Path.Combine(SettingsDir, "devices.json"),
            """{"devices":{"Wch:SN-1":{"name":"A","brightness":100,"activeThemeId":"t1"},"Wch:SN-2":{"name":"B","brightness":100,"activeThemeId":"t1"}}}""");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Selecting_Imperial_in_production_window_persists_and_reaches_running_session_without_reconnect()
    {
        var found = new List<DeviceCandidate>();
        var runtimeSched = new ManualScheduler();
        var sessionSched = new ManualScheduler();
        var runtime = new DeviceRuntime(() => found.ToList(), _ => new FakeLink(), runtimeSched);
        var provider = new DeviceSessionConfigProvider(SettingsDir, LibraryRoot);
        var factoryOptions = new List<FrameRenderOptions>();
        var manager = new DeviceSessionManager(runtime, provider.Get,
            (doc, opts) => { factoryOptions.Add(opts); return new FakeSource { Doc = doc }; },
            sessionSched, new ManualClock(sessionSched));

        runtime.StartDiscovery();
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, "SN-1", ""));
        found.Add(new DeviceCandidate(TransportChoice.Wch, 0x1234, 0x5678, "SN-2", ""));
        runtimeSched.Advance(TimeSpan.FromSeconds(2));
        sessionSched.Advance(TimeSpan.FromSeconds(3));
        Assert.Equal(2, manager.ActiveSessionCount);
        Assert.All(factoryOptions, o => Assert.False(o.Fahrenheit, "precondition: metric at session start"));

        var composed = new ComposedDevices(runtime, manager);
        var host = MainWindowHost.Compose(SettingsDir, "en", noActivate: true, autostart: null, devices: composed, useRealLibrary: false);

        using var ui = UiSession.OnApplicationThread();
        Window window = ui.Invoke(() =>
        {
            host.Show();
            var field = typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic);
            var shown = field?.GetValue(host) as Window;
            Assert.True(shown is not null, "MainWindowHost.Show must create the MainWindow (S08 SCOPE3 e2e).");
            return shown!;
        });

        UiNavigation.InvokeControl(ui, window, "Nav.Settings");

        int before = factoryOptions.Count;
        ui.Invoke(() => { SelectImperial(window); return true; });

        string settingsPath = Path.Combine(SettingsDir, "settings.json");
        bool persisted = WaitFor(() => File.Exists(settingsPath) && ReadUnits(settingsPath) == "imperial", TimeSpan.FromSeconds(5));
        Assert.True(persisted, "settings.json must hold display.units \"imperial\" after selecting Imperial (S08 SCOPE3 e2e).");

        sessionSched.Advance(TimeSpan.FromSeconds(2));
        int imperialSources = factoryOptions.Skip(before).Count(o => o.Fahrenheit);
        Assert.True(imperialSources == manager.ActiveSessionCount,
            $"production must call DisplayUnitsLive.Wire: each running session must render Fahrenheit after the save without reconnect; got {imperialSources} imperial source(s) for {manager.ActiveSessionCount} session(s).");
    }

    private static void SelectImperial(Window window)
    {
        window.UpdateLayout();
        AutomationPeer? units = FindPeer(UIElementAutomationPeer.CreatePeerForElement(window), "Set.Display.Units");
        Assert.True(units is not null, "Set.Display.Units must be present on the Set page (S09 sec 4).");
        // S21 sec 1: Units is a Fahrenheit CheckBox (checked = imperial); starts Off (metric).
        var toggle = units!.GetPattern(PatternInterface.Toggle) as IToggleProvider;
        Assert.True(toggle is not null, "Set.Display.Units must expose UIA Toggle as a CheckBox (S21 sec 1) (S08 SCOPE3 e2e).");
        Assert.True(toggle!.ToggleState == ToggleState.Off, $"Set.Display.Units must start Off (metric); got {toggle.ToggleState}.");
        toggle.Toggle();
        window.UpdateLayout();
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        Assert.True(toggle.ToggleState == ToggleState.On, $"Set.Display.Units must be On (imperial) after Toggle; got {toggle.ToggleState}.");
    }

    private static AutomationPeer? FindPeer(AutomationPeer peer, string id) =>
        FindDescendant(peer, p => p.GetAutomationId() == id);

    private static AutomationPeer? FindDescendant(AutomationPeer peer, Func<AutomationPeer, bool> match)
    {
        if (match(peer)) return peer;
        peer.ResetChildrenCache();
        var children = peer.GetChildren();
        if (children is null) return null;
        foreach (var child in children)
        {
            AutomationPeer? hit = FindDescendant(child, match);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static string? ReadUnits(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.TryGetProperty("display", out var display)
            && display.TryGetProperty("units", out var units) ? units.GetString() : null;
    }

    private static bool WaitFor(Func<bool> condition, TimeSpan limit)
    {
        var deadline = DateTime.UtcNow + limit;
        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return true;
            System.Threading.Thread.Sleep(50);
        }
        return condition();
    }

    // Manual scheduler: Advance runs due ticks in due-time order; nothing runs on wall-clock time.
    private sealed class ManualScheduler : IDeviceScheduler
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

    private sealed class ManualClock : ITimeSource
    {
        private readonly ManualScheduler _s;
        public ManualClock(ManualScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    private sealed class FakeLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName => "88inch";
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class FakeSource : IFrameSource
    {
        public OpenThemeDocument Doc { get; init; } = new();
        public Bgra32Image RenderNext() => new(64, 32, new uint[64 * 32]);
    }
}
