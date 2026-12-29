// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 SC-7 RED: per-device display options on the Device page (S09 sec 3.2/3.3, A30, SC1-SC3; S08 4.3 RO1/RO6/RO7/RO9, SCOPE4).
// Tier-1 per R1: off-screen non-activating window, UIA Toggle and visual-tree reads only. No input emulation.
[Collection("Views")]
public class S09ScPerDeviceDisplayRedTests
{
    private static readonly string[] RemovedSettingsIds =
    {
        "Set.Display.HideData",
        "Set.Display.OfflineClock",
        "Set.Display.BurnPrevent",
    };

    private static readonly string[] RemovedLangKeys =
    {
        "set.playback.loop.label",
        "set.playback.random.label",
        "set.playback.cycleseconds.label",
        "dev.detail.theme.order.label",
        "set.display.hidedata.label",
        "set.display.offlineclock.label",
        "set.display.burnprevent.label",
    };

    private static readonly string[] AddedLangKeys =
    {
        "dev.detail.theme.randomatstart.label",
        "dev.detail.hidedata.label",
        "dev.detail.offlineclock.label",
        "dev.detail.burnprevent.label",
        "dev.detail.section.identity",
        "dev.detail.section.output",
        "dev.detail.section.power",
        "dev.detail.section.displaydata",
        "dev.detail.section.theme",
    };

    [Fact]
    public void A30_SettingsPageHasNoIdForHideDataOfflineClockOrBurnPrevent()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDetail(ui, new[] { Device("dev-1", "88inch") }, SeededStore(Settings("Panel A")), 0);
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");

        var ids = ui.Invoke(() => UiTree.Walk(window)).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(RemovedSettingsIds, id => ids.Contains(id));

        var xaml = File.ReadAllText(RepoFile("src", "OpenTurzx.App", "Views", "SettingsView.xaml"));
        Assert.DoesNotContain("set.display.hidedata.label", xaml);
        Assert.DoesNotContain("set.display.offlineclock.label", xaml);
        Assert.DoesNotContain("set.display.burnprevent.label", xaml);
    }

    [Fact]
    public void DevDetail_NewCardIdsPresentWhenDeviceSelected()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDetail(ui, new[] { Device("dev-1", "88inch") }, SeededStore(Settings("Panel A")), 0);

        var ids = ui.Invoke(() => UiTree.Walk(window)).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("DevDetail.UiSwitch", ids);
        Assert.Contains("DevDetail.Theme.RandomAtStart", ids);
    }

    [Fact]
    public void DevDetail_HideDataSwitch_ReflectsAndWritesOnlyThatDeviceRecord()
    {
        using var ui = new UiSession();
        var store = SeededStore(Settings("Panel A", hideData: true));
        var (window, clock, _) = ShowDetail(ui, new[] { Device("dev-1", "88inch") }, store, 0);

        var toggle = ToggleOf(ui, window, "DevDetail.UiSwitch");
        Assert.Equal(ToggleState.Off, ui.Invoke(() => toggle.ToggleState)); // ShowUi = !HideData

        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.Equal("dev-1", store.Saves[^1].Id);
        Assert.False(store.Saves[^1].Settings.HideData);
    }

    [Fact]
    public void DevDetail_RandomAtStartSwitch_DefaultsOffAndWritesDeviceRecord()
    {
        using var ui = new UiSession();
        var store = SeededStore(Settings("Panel A"));
        var (window, clock, _) = ShowDetail(ui, new[] { Device("dev-1", "88inch") }, store, 0);

        var toggle = ToggleOf(ui, window, "DevDetail.Theme.RandomAtStart");
        Assert.Equal(ToggleState.Off, ui.Invoke(() => toggle.ToggleState));

        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.Equal("dev-1", store.Saves[^1].Id);
        Assert.True(store.Saves[^1].Settings.RandomThemeAtStart);
    }

    [Fact]
    public void DevDetail_OfflineClockVisibleAndWritesDeviceRecord_For46Inch207()
    {
        using var ui = new UiSession();
        var store = SeededStore(Settings("Panel A"));
        var (window, clock, _) = ShowDetail(ui, new[] { Device("dev-1", "46inch") }, store, 0);

        var element = ui.Invoke(() => DeviceViewTests.FindElement(window, "DevDetail.Display.OfflineClock"));
        Assert.NotNull(element);
        Assert.Equal(Visibility.Visible, ui.Invoke(() => element!.Visibility));

        var toggle = ToggleOf(ui, window, "DevDetail.Display.OfflineClock");
        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.Equal("dev-1", store.Saves[^1].Id);
        Assert.False(store.Saves[^1].Settings.OfflineClock);
    }

    [Fact]
    public void DevDetail_BurnPreventVisibleAndWritesDeviceRecord_For68Inch()
    {
        using var ui = new UiSession();
        var store = SeededStore(Settings("Panel A"));
        var (window, clock, _) = ShowDetail(ui, new[] { Device("dev-1", "68inch") }, store, 0);

        var element = ui.Invoke(() => DeviceViewTests.FindElement(window, "DevDetail.Display.BurnPrevent"));
        Assert.NotNull(element);
        Assert.Equal(Visibility.Visible, ui.Invoke(() => element!.Visibility));

        var toggle = ToggleOf(ui, window, "DevDetail.Display.BurnPrevent");
        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.Equal("dev-1", store.Saves[^1].Id);
        Assert.False(store.Saves[^1].Settings.BurnPrevent);
    }

    [Fact]
    public void DevDetail_BurnPreventVisibleAndWritesDeviceRecord_ForCodeOnlyDevice()
    {
        using var ui = new UiSession();
        var store = SeededStore(Settings("Panel A"));
        var device = Device("dev-1", "Panel A") with { Code = "VID_1D6B&PID_A068" };
        var (window, clock, _) = ShowDetail(ui, new[] { device }, store, 0);

        var element = ui.Invoke(() => DeviceViewTests.FindElement(window, "DevDetail.Display.BurnPrevent"));
        Assert.NotNull(element);
        Assert.Equal(Visibility.Visible, ui.Invoke(() => element!.Visibility));

        var toggle = ToggleOf(ui, window, "DevDetail.Display.BurnPrevent");
        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.Equal("dev-1", store.Saves[^1].Id);
        Assert.False(store.Saves[^1].Settings.BurnPrevent);
    }

    [Fact]
    public void DevDetail_OfflineClockAndBurnPreventHidden_For88Inch()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDetail(ui, new[] { Device("dev-1", "88inch") }, SeededStore(Settings("Panel A")), 0);

        // Anchor: the Display data card must be on the page, so this cannot pass on an empty page.
        var anchor = ui.Invoke(() => DeviceViewTests.FindElement(window, "DevDetail.UiSwitch"));
        Assert.NotNull(anchor);

        foreach (var id in new[] { "DevDetail.Display.OfflineClock", "DevDetail.Display.BurnPrevent" })
        {
            var element = ui.Invoke(() => DeviceViewTests.FindElement(window, id));
            var visibility = ui.Invoke(() => element?.Visibility ?? Visibility.Collapsed);
            Assert.True(visibility != Visibility.Visible, $"{id} must be hidden for 88inch (S08 RO7/RO9).");
        }
    }

    [Fact]
    public void DevDetail_TwoDevices_HideDataToggleLeavesOtherRecordUnchanged()
    {
        using var ui = new UiSession();
        var seed1 = Settings("Panel A");
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", seed1);
        store.Seed("dev-2", Settings("Panel B"));
        var (window, clock, _) = ShowDetail(
            ui, new[] { Device("dev-1", "88inch"), Device("dev-2", "88inch") }, store, 1);

        var toggle = ToggleOf(ui, window, "DevDetail.UiSwitch");
        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.NotEmpty(store.Saves);
        Assert.All(store.Saves, s => Assert.Equal("dev-2", s.Id));
        Assert.Equal(seed1, store.Load("dev-1"));
    }

    [Fact]
    public void DevDetail_HideDataToggle_ReachesLiveSinkWithoutReconnect()
    {
        using var ui = new UiSession();
        var (window, clock, sink) = ShowDetail(ui, new[] { Device("dev-1", "88inch") }, SeededStore(Settings("Panel A")), 0);

        var toggle = ToggleOf(ui, window, "DevDetail.UiSwitch");
        ui.Invoke(() => { toggle.Toggle(); return true; });
        ui.Invoke(() => { clock.Advance(5000); return true; });

        Assert.Contains(sink.HideDataApplies, e => e.Id == "dev-1" && e.Hide);
    }

    [Fact]
    public void SC3_RemovedLangKeysAbsentInEveryLocale_NewDevDetailKeysInEn()
    {
        var langDir = RepoFile("lang");
        var en = ReadKeys(Path.Combine(langDir, "en.json"));
        Assert.DoesNotContain(RemovedLangKeys, k => en.Contains(k));
        Assert.All(AddedLangKeys, k => Assert.Contains(k, en));

        foreach (var file in Directory.GetFiles(langDir, "*.json"))
        {
            var keys = ReadKeys(file);
            var stale = RemovedLangKeys.Where(k => keys.Contains(k)).ToList();
            Assert.True(stale.Count == 0, $"{Path.GetFileName(file)} still has: {string.Join(", ", stale)}");
        }
    }

    private static DeviceInfo Device(string id, string name) => new(id, name, DeviceConnectionState.Connected, 0);

    private static DeviceSettingsDto Settings(
        string name, bool hideData = false, bool offlineClock = true, bool burnPrevent = true, bool randomAtStart = false) =>
        new(name, 40, true, 5, 90, 2, 1, 2, "theme-a", new[] { new ScheduleRowDto(60, 120, 30) },
            hideData, offlineClock, burnPrevent, randomAtStart);

    private static FakeDeviceSettingsStore SeededStore(DeviceSettingsDto settings)
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", settings);
        return store;
    }

    // Shows MainWindow with a bound DeviceListViewModel, navigates to Device and selects the row (creates the detail VM).
    private static (Window Window, FakeDebounceClock Clock, FakeLiveDeviceSink Sink) ShowDetail(
        UiSession ui, DeviceInfo[] devices, FakeDeviceSettingsStore store, int selectIndex)
    {
        var source = new FakeDeviceSource(devices);
        var sink = new FakeLiveDeviceSink();
        var clock = new FakeDebounceClock();
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(source, dialogs, store, sink, clock);
        var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary("Alpha"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, DeviceViewTests.CreateLocalization()));
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(selectIndex); return true; });
        return (window, clock, sink);
    }

    private static IToggleProvider ToggleOf(UiSession ui, Window window, string id)
    {
        var toggle = ui.Invoke(() => FindPeer(window, id)?.GetPattern(PatternInterface.Toggle) as IToggleProvider);
        Assert.NotNull(toggle);
        return toggle!;
    }

    private static HashSet<string> ReadKeys(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
    }

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            {
                return Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
            }
        }

        throw new FileNotFoundException("OpenTurzx.sln not found above the test output folder.");
    }

    // Must run on the STA thread.
    private static AutomationPeer? FindPeer(Window window, string id)
    {
        window.UpdateLayout();
        var root = UIElementAutomationPeer.CreatePeerForElement(window);
        return root is null ? null : FindPeer(root, id);
    }

    private static AutomationPeer? FindPeer(AutomationPeer peer, string id)
    {
        if (peer.GetAutomationId() == id)
        {
            return peer;
        }

        peer.ResetChildrenCache();
        foreach (var child in peer.GetChildren() ?? new List<AutomationPeer>())
        {
            var hit = FindPeer(child, id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }
}

// S09 SC-7 RED: RO1 frame-level. Toggling the per-device HideData must rebuild that session's source with
// HideData=true and must not reconnect (no extra link Open). Drives the App seam SessionLiveDeviceSink (IVT to App.Tests).
public class S09Ro1FrameLevelRedTests
{
    private const string Serial = "SN-88";
    private const string Id = "Wch:SN-88";

    [Fact]
    public void RO1_ToggleHideData_RebuildsSessionSourceWithHideDataTrue_WithoutReconnect()
    {
        var runtimeScheduler = new ManualScheduler();
        var sessionScheduler = new ManualScheduler();
        var link = new RecordingLink();
        var found = new List<DeviceCandidate> { new(TransportChoice.Wch, 0x1234, 0x5678, Serial, "") };
        var runtime = new DeviceRuntime(() => found.ToList(), _ => link, runtimeScheduler);

        var factoryCalls = new List<FrameRenderOptions>();
        var initial = new FrameRenderOptions(HideData: false, Fahrenheit: false, OfflineClock: true, BurnPrevent: true);
        var theme = new OpenThemeDocument { Name = "Theme 88" };
        var sessions = new DeviceSessionManager(
            runtime,
            id => id == Id ? new DeviceSessionConfig(theme, 90, new FrameDeviceSettings(), Brightness: 40, RenderOptions: initial) : null,
            (_, options) =>
            {
                factoryCalls.Add(options);
                return new BlankSource();
            },
            sessionScheduler,
            new SchedulerClock(sessionScheduler));

        runtime.StartDiscovery();
        runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
        sessionScheduler.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(1, sessions.ActiveSessionCount);
        Assert.NotEmpty(factoryCalls);
        Assert.False(factoryCalls[^1].HideData);
        int buildsBefore = factoryCalls.Count;
        int opensBefore = link.OpenCount;

        ILiveDeviceSink sink = new SessionLiveDeviceSink(runtime, sessions, "unused-settings-dir");
        sink.ApplyHideData(Id, true);
        sessionScheduler.Advance(TimeSpan.FromSeconds(3));

        Assert.True(factoryCalls.Count > buildsBefore, "RO1: toggling HideData must rebuild the session source.");
        Assert.True(factoryCalls[^1].HideData, "RO1: the rebuilt source must carry HideData=true.");
        Assert.Equal(opensBefore, link.OpenCount);
    }

    // S09 RO8 / S08 SCOPE3: toggling burnPrevent on a running 68inch session must apply live, no reconnect.
    [Fact]
    public void RO8_ToggleBurnPrevent_AppliesToRunningSession_WithoutReconnect()
    {
        var runtimeScheduler = new ManualScheduler();
        var sessionScheduler = new ManualScheduler();
        var link = new RecordingLink();
        var found = new List<DeviceCandidate> { new(TransportChoice.Wch, 0x1234, 0x5678, Serial, "") };
        var runtime = new DeviceRuntime(() => found.ToList(), _ => link, runtimeScheduler);

        var factoryCalls = new List<FrameRenderOptions>();
        var initial = new FrameRenderOptions(HideData: false, Fahrenheit: false, OfflineClock: true, BurnPrevent: false);
        var theme = new OpenThemeDocument { Name = "Theme 68" };
        var sessions = new DeviceSessionManager(
            runtime,
            id => id == Id ? new DeviceSessionConfig(theme, 90, new FrameDeviceSettings(), Brightness: 40, RenderOptions: initial) : null,
            (_, options) =>
            {
                factoryCalls.Add(options);
                return new BlankSource();
            },
            sessionScheduler,
            new SchedulerClock(sessionScheduler));

        runtime.StartDiscovery();
        runtimeScheduler.Advance(TimeSpan.FromSeconds(2));
        sessionScheduler.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal(1, sessions.ActiveSessionCount);
        Assert.NotEmpty(factoryCalls);
        Assert.False(factoryCalls[^1].BurnPrevent);
        int buildsBefore = factoryCalls.Count;
        int opensBefore = link.OpenCount;

        ILiveDeviceSink sink = new SessionLiveDeviceSink(runtime, sessions, "unused-settings-dir");
        sink.ApplyBurnPrevent(Id, true);
        sessionScheduler.Advance(TimeSpan.FromSeconds(3));

        Assert.True(factoryCalls.Count > buildsBefore, "RO8: toggling BurnPrevent must reach the running session source.");
        Assert.True(factoryCalls[^1].BurnPrevent, "RO8: the running session must pick up BurnPrevent=true without reconnect.");
        Assert.Equal(opensBefore, link.OpenCount);
    }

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

    private sealed class SchedulerClock : ITimeSource
    {
        private readonly ManualScheduler _s;
        public SchedulerClock(ManualScheduler s) => _s = s;
        public long MonotonicMs => (long)_s.Now.TotalMilliseconds;
    }

    private sealed class RecordingLink : IDeviceLink, IDeviceIdentity
    {
        public string? PanelName => "88inch";
        public string? RomVersion => null;
        public DeviceTransportKind Kind => DeviceTransportKind.Wch;
        public int MinPeriodMs => 0;
        private readonly List<string> _log = new();
        public int OpenCount => _log.Count(e => e == "open");

        public bool Open() { _log.Add("open"); return true; }
        public void Close() => _log.Add("close");
        public bool SetBrightness(int percent) { _log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { _log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() { _log.Add("poweroff"); return true; }
        public bool Wake() { _log.Add("wake"); return true; }
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    private sealed class BlankSource : IFrameSource
    {
        public Bgra32Image RenderNext() => new(64, 32, new uint[64 * 32]);
    }
}
