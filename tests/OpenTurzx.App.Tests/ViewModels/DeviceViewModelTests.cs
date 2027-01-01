// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 sec 3.1, 6.1, acceptance A04-A06. Fakes: device list, theme library, dialog service, settings store.
public class DeviceViewModelTests
{
    [Fact]
    public void A04_NoDevice_ShowsEmptyState_AndDisablesApplyWithReason()
    {
        var devices = new FakeDeviceSource();
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs);
        themes.SelectTheme(0);

        Assert.True(list.EmptyVisible);
        Assert.True(list.RefreshEnabled);
        Assert.Empty(list.Rows);
        Assert.Null(list.Detail);
        Assert.False(themes.ApplyEnabled);
        Assert.False(string.IsNullOrWhiteSpace(themes.ApplyDisabledReason));
        Assert.False(string.IsNullOrWhiteSpace(themes.PreviewLiveStateKey));
    }

    private static DeviceDetailViewModel RunDetail(FakeLiveDeviceSink sink, IDialogService? dialogs = null)
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        return new DeviceDetailViewModel(info, dialogs ?? new FakeDialogService(), store, sink, new FakeDebounceClock(), new FakeDeviceSource(info));
    }

    [Fact]
    public void NewPage_RunningSession_ShowsRunning_AndToggleStopsIt()
    {
        var sink = new FakeLiveDeviceSink { Running = true };
        var dialogs = new FakeDialogService();
        var detail = RunDetail(sink, dialogs);

        Assert.True(detail.ThemeRunning);
        Assert.True(detail.BackgroundEnabled);
        Assert.True(detail.ControlsEditable);

        detail.ToggleRunCommand.Execute(null);

        Assert.Equal(new[] { "dev-1" }, sink.Stops);
        Assert.Empty(sink.Starts);
        Assert.Empty(dialogs.Requests);
        Assert.False(detail.ThemeRunning);
    }

    [Fact]
    public void RunningTheme_KeepsControlsEnabled_LocksOnlyClearCache()
    {
        var detail = RunDetail(new FakeLiveDeviceSink());
        var raised = new List<string?>();
        detail.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        Assert.True(detail.ClearCacheEnabled);

        detail.ThemeRunning = true;

        Assert.True(detail.ControlsEditable);
        Assert.True(detail.BackgroundEnabled);
        Assert.True(detail.DeviceEditable);
        Assert.False(detail.ClearCacheEnabled);
        Assert.Contains(nameof(DeviceDetailViewModel.ClearCacheEnabled), raised);
    }

    [Fact]
    public void NewPage_StoppedSession_ShowsStopped()
    {
        Assert.False(RunDetail(new FakeLiveDeviceSink { Running = false }).ThemeRunning);
    }

    [Fact]
    public void NewPage_NullSink_ShowsStopped_WithoutException()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));

        var detail = new DeviceDetailViewModel(info, new FakeDialogService(), store, null!, new FakeDebounceClock(), new FakeDeviceSource(info));

        Assert.False(detail.ThemeRunning);
    }

    [Fact]
    public void NewPage_ThrowingSink_ShowsStopped_WithoutException()
    {
        Assert.False(RunDetail(new FakeLiveDeviceSink { Running = true, ThrowOnQuery = true }).ThemeRunning);
    }

    [Fact]
    public void SinkWithoutRunStateQuery_DefaultsToStopped()
    {
        ILiveDeviceSink sink = new BareSink();

        Assert.False(sink.IsRunning("dev-1"));
    }

    private sealed class BareSink : ILiveDeviceSink
    {
        public void ApplyBrightness(string id, int percent) { }
        public void ApplyDisplay(string id, int rotation, int flip) { }
        public void ApplyModes(string id, int startMode, int offlineMode) { }
        public void ApplyTheme(string id, string? themeId) { }
    }

    [Fact]
    public void ToggleRun_WhenStopped_CallsSinkStartRun_AndSetsThemeRunning()
    {
        var sink = new FakeLiveDeviceSink();
        var dialogs = new FakeDialogService();
        var detail = RunDetail(sink, dialogs);

        detail.ToggleRunCommand.Execute(null);

        Assert.Equal(new ConfirmRequest("Dlg.Notice", "dev.run.tip.title", "dev.run.tip.msg", DialogButton.Ok), Assert.Single(dialogs.Requests));
        Assert.Equal(new[] { "dev-1" }, sink.Starts);
        Assert.Empty(sink.Stops);
        Assert.True(detail.ThemeRunning);
        Assert.True(detail.BackgroundEnabled);
        Assert.True(detail.ControlsEditable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToggleRun_StartRunFails_LeavesThemeRunningFalse(bool throws)
    {
        var sink = new FakeLiveDeviceSink { StartResult = false, ThrowOnStart = throws };
        var dialogs = new FakeDialogService();
        var detail = RunDetail(sink, dialogs);
        var raised = new List<string?>();
        detail.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        detail.ToggleRunCommand.Execute(null);

        Assert.Equal(new ConfirmRequest("Dlg.Notice", "dev.run.fail.title", "dev.run.fail.msg", DialogButton.Ok), Assert.Single(dialogs.Requests));
        Assert.Equal(new[] { "dev-1" }, sink.Starts);
        Assert.False(detail.ThemeRunning);
        Assert.True(detail.BackgroundEnabled);
        Assert.Empty(raised);
    }

    [Fact]
    public void ToggleRun_WhenRunning_CallsSinkStopRun_AndReenables()
    {
        var sink = new FakeLiveDeviceSink();
        var dialogs = new FakeDialogService();
        var detail = RunDetail(sink, dialogs);

        detail.ToggleRunCommand.Execute(null);
        dialogs.Requests.Clear();
        detail.ToggleRunCommand.Execute(null);

        Assert.Empty(dialogs.Requests);
        Assert.Single(sink.Starts);
        Assert.Equal(new[] { "dev-1" }, sink.Stops);
        Assert.False(detail.ThemeRunning);
        Assert.True(detail.ControlsEditable);
        Assert.Equal(detail.DeviceAttached, detail.DeviceEditable);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ToggleRun_WhileTipOpen_IgnoresSecondToggle(bool startResult)
    {
        var sink = new FakeLiveDeviceSink { StartResult = startResult };
        var dialogs = new PendingDialogService();
        var detail = RunDetail(sink, dialogs);

        detail.ToggleRunCommand.Execute(null);
        detail.ToggleRunCommand.Execute(null);

        Assert.Single(dialogs.Requests);
        Assert.Single(sink.Starts);
        Assert.Empty(sink.Stops);
        Assert.Equal(startResult, detail.ThemeRunning);

        dialogs.Close();
        detail.ToggleRunCommand.Execute(null);

        // closed tip releases the guard: a running theme stops, a failed start is retried
        Assert.Equal(startResult ? 1 : 0, sink.Stops.Count);
        Assert.Equal(startResult ? 1 : 2, sink.Starts.Count);
        Assert.False(detail.ThemeRunning);
    }

    [Fact]
    public void ToggleRun_WithNullSink_TogglesFlagOnly()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var dialogs = new FakeDialogService();
        var detail = new DeviceDetailViewModel(info, dialogs, null!, null!, new FakeDebounceClock(), new FakeDeviceSource(info));

        detail.ToggleRunCommand.Execute(null);
        Assert.Empty(dialogs.Requests);
        Assert.True(detail.ThemeRunning);

        detail.ToggleRunCommand.Execute(null);
        Assert.False(detail.ThemeRunning);
    }

    [Fact]
    public void A05_ConnectingDevice_DisablesRowControls_UntilConnected()
    {
        var connecting = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connecting, 0);
        var devices = new FakeDeviceSource(connecting);
        var list = new DeviceListViewModel(devices, new FakeDialogService());

        Assert.Single(list.Rows);
        Assert.Equal("dev.state.connecting", list.Rows[0].StateKey);
        Assert.False(list.Rows[0].ControlsEnabled);

        devices.Update(connecting with { State = DeviceConnectionState.Connected });

        Assert.True(list.Rows[0].ControlsEnabled);
    }

    [Fact]
    public void A06_TwoDevices_SelectionDrivesDetail_TargetRequired_EditsAreIsolated()
    {
        var devices = new FakeDeviceSource(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0),
            new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), dialogs);
        themes.SelectTheme(0);

        Assert.Equal(2, list.Rows.Count);

        list.Select(1);
        var second = list.Detail;
        Assert.NotNull(second);
        Assert.Equal("Panel B", second.Name);
        Assert.True(themes.TargetDeviceVisible);
        Assert.True(themes.TargetDeviceRequired);
        Assert.False(themes.ApplyEnabled);
        themes.SetTargetDevice("dev-2");
        Assert.True(themes.ApplyEnabled);

        list.Select(0);
        var first = list.Detail;
        Assert.NotNull(first);
        first.SetRotation(90);
        Assert.Equal(90, first.Rotation);

        list.Select(1);
        var secondAgain = list.Detail;
        Assert.NotNull(secondAgain);
        Assert.Equal("Panel B", secondAgain.Name);
        Assert.Equal(0, secondAgain.Rotation);
    }

    // S09 DevDetail.* rows 98-108 (binding); S02 sec 4 / 4.1 (value ranges).
    private static DeviceSettingsDto DefaultSettings(string name, int brightness) => new(
        name, brightness, false, 5, 0, 0, 0, 0, "alpha", Array.Empty<ScheduleRowDto>());

    private static FakeDeviceSource TwoDevices() => new(
        new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0),
        new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Connected, 0));

    private static DeviceListViewModel BuildList(FakeDeviceSource devices, FakeDeviceSettingsStore store,
        FakeLiveDeviceSink sink, FakeDebounceClock clock) =>
        new(devices, new FakeDialogService(), store, sink, clock);

    private static void AssertSavedFor(FakeDeviceSettingsStore store, string id, int count)
    {
        Assert.Equal(count, store.Saves.Count);
        Assert.Equal(id, store.Saves[^1].Id);
    }

    [Fact]
    public void DevDetail_Load_ShowsStoredValuesForSelectedDevice()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        store.Seed("dev-2", new DeviceSettingsDto("Panel B", 40, true, 15, 180, 1, 2, 1, "beta", new[] { new ScheduleRowDto(480, 1200, null) }));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());

        list.Select(1);
        var d = list.Detail;
        Assert.NotNull(d);

        Assert.Equal("Panel B", d.Name);
        Assert.Equal(40, d.Brightness);
        Assert.True(d.SleepMode);
        Assert.Equal(15, d.SleepDelayMin);
        Assert.Equal(180, d.Rotation);
        Assert.Equal(1, d.Flip);
        Assert.Equal(2, d.StartMode);
        Assert.Equal(1, d.OfflineMode);
        Assert.Equal("beta", d.ActiveThemeId);
        Assert.Single(d.Schedule);
        Assert.Contains("dev-2", store.LoadedIds);
    }

    [Fact]
    public void DevDetail_EachPropertyEdit_SavesForThatDeviceId()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        store.Seed("dev-2", DefaultSettings("Panel B", 40));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(1);
        var d = list.Detail;
        Assert.NotNull(d);

        d.SleepMode = true;
        AssertSavedFor(store, "dev-2", 1);
        Assert.True(store.Saves[^1].Settings.SleepMode);

        d.Flip = 1;
        AssertSavedFor(store, "dev-2", 2);
        Assert.Equal(1, store.Saves[^1].Settings.Flip);

        d.StartMode = 2;
        AssertSavedFor(store, "dev-2", 3);
        Assert.Equal(2, store.Saves[^1].Settings.StartMode);

        d.OfflineMode = 1;
        AssertSavedFor(store, "dev-2", 4);
        Assert.Equal(1, store.Saves[^1].Settings.OfflineMode);

        d.ActiveThemeId = "beta";
        AssertSavedFor(store, "dev-2", 5);
        Assert.Equal("beta", store.Saves[^1].Settings.ActiveThemeId);
    }

    [Fact]
    public void DeviceRotationBrightness_SliderDrag_SendsNothingUntilRelease()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var sink = new FakeLiveDeviceSink();
        var clock = new FakeDebounceClock();
        var list = BuildList(TwoDevices(), store, sink, clock);
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        d.Brightness = 30;
        clock.Advance(5000);
        Assert.Empty(sink.Brightness);
        Assert.Empty(store.Saves);

        d.ReleaseBrightness();
        Assert.Equal(("dev-1", 30), Assert.Single(sink.Brightness));
        Assert.Equal(30, store.Saves[^1].Settings.Brightness);
    }

    // A-044: a release that cannot reach the display ends in one OK-only notice.
    private static readonly ConfirmRequest BrightnessNotice =
        new("Dlg.Notice", "dev.detail.brightness.label", "dev.detail.brightness.fail.msg", DialogButton.Ok);

    private static DeviceDetailViewModel BrightnessDetail(DeviceConnectionState state, IDialogService dialogs,
        FakeDeviceSettingsStore store, FakeLiveDeviceSink? sink)
    {
        var info = new DeviceInfo("dev-1", "Panel A", state, 0);
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        return new DeviceDetailViewModel(info, dialogs, store, sink!, new FakeDebounceClock(), new FakeDeviceSource(info));
    }

    [Theory]
    [InlineData(DeviceConnectionState.Off)]
    [InlineData(DeviceConnectionState.Disconnected)]
    public void DevDetail_BrightnessRelease_DisplayNotAttached_ShowsOneOkNotice(DeviceConnectionState state)
    {
        var dialogs = new FakeDialogService();
        var store = new FakeDeviceSettingsStore();
        var sink = new FakeLiveDeviceSink();
        var d = BrightnessDetail(state, dialogs, store, sink);

        d.Brightness = 30;
        Assert.Empty(dialogs.Requests);
        d.ReleaseBrightness();

        Assert.Equal(BrightnessNotice, Assert.Single(dialogs.Requests));
        Assert.Equal(("dev-1", 30), Assert.Single(sink.Brightness));
        Assert.Equal(30, store.Saves[^1].Settings.Brightness);
    }

    [Fact]
    public void DevDetail_BrightnessRelease_WithoutEdit_ShowsNoNotice_AndEditNotifiesOnce()
    {
        var dialogs = new FakeDialogService();
        var d = BrightnessDetail(DeviceConnectionState.Disconnected, dialogs, new FakeDeviceSettingsStore(), new FakeLiveDeviceSink());

        d.ReleaseBrightness();
        Assert.Empty(dialogs.Requests);

        d.Brightness = 30;
        d.ReleaseBrightness();
        d.ReleaseBrightness();

        Assert.Equal(BrightnessNotice, Assert.Single(dialogs.Requests));
    }

    [Fact]
    public void DevDetail_BrightnessRelease_WhileNoticeOpen_DoesNotStackNotices()
    {
        var dialogs = new PendingDialogService();
        var d = BrightnessDetail(DeviceConnectionState.Disconnected, dialogs, new FakeDeviceSettingsStore(), new FakeLiveDeviceSink());

        d.Brightness = 30;
        d.ReleaseBrightness();
        d.Brightness = 40;
        d.ReleaseBrightness();

        Assert.Single(dialogs.Requests);
        dialogs.Close();
    }

    [Fact]
    public void DevDetail_BrightnessNotice_NotShownOnDragSuccessScheduleOrWithoutSink()
    {
        var dialogs = new FakeDialogService();
        var attached = BrightnessDetail(DeviceConnectionState.Connected, dialogs, new FakeDeviceSettingsStore(), new FakeLiveDeviceSink());
        attached.Brightness = 30;
        attached.ReleaseBrightness();

        var detached = BrightnessDetail(DeviceConnectionState.Disconnected, dialogs, new FakeDeviceSettingsStore(), new FakeLiveDeviceSink());
        detached.Brightness = 40;
        Assert.True(detached.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, 30) }, out _));

        var noSink = BrightnessDetail(DeviceConnectionState.Disconnected, dialogs, new FakeDeviceSettingsStore(), null);
        noSink.Brightness = 50;
        noSink.ReleaseBrightness();

        Assert.Empty(dialogs.Requests);
    }

    [Theory]
    [InlineData(150, 100)]
    [InlineData(-5, 0)]
    public void DeviceRotationBrightness_ValueIsClamped_AndSentOnRelease(int input, int expected)
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var sink = new FakeLiveDeviceSink();
        var list = BuildList(TwoDevices(), store, sink, new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail!;

        d.Brightness = input;
        d.ReleaseBrightness();

        Assert.Equal(expected, d.Brightness);
        Assert.Equal(("dev-1", expected), Assert.Single(sink.Brightness));
    }

    [Theory]
    [InlineData("88inch", new[] { 0, 180 })]
    [InlineData("24inch", new[] { 0, 180 })]
    [InlineData("Panel A", new[] { 0, 180 })]
    [InlineData("4inch", new[] { 0, 90, 180, 270 })]
    [InlineData("28inch", new[] { 0, 90, 180, 270 })]
    [InlineData("34inch", new[] { 0, 90, 180, 270 })]
    public void DeviceRotationBrightness_OptionsFollowSquareness(string model, int[] expected) =>
        Assert.Equal(expected, DeviceDetailViewModel.RotationOptions(model));

    [Fact]
    public void DeviceRotationBrightness_NonSquare_Rejects90_Accepts180()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var sink = new FakeLiveDeviceSink();
        var list = BuildList(TwoDevices(), store, sink, new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail!;

        Assert.Equal(new[] { 0, 180 }, d.RotationChoices);
        d.SetRotation(90);
        Assert.Equal(0, d.Rotation);
        Assert.Empty(store.Saves);
        Assert.Empty(sink.Displays);

        d.SetRotation(180);
        Assert.Equal(180, d.Rotation);
        Assert.Equal(180, store.Saves[^1].Settings.Rotation);
        Assert.Equal(("dev-1", 180, 0), Assert.Single(sink.Displays));
    }

    [Fact]
    public void DeviceRotationBrightness_Stored90OnNonSquare_IsKept()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10) with { Rotation = 90 });
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);

        Assert.Equal(90, list.Detail!.Rotation);
        Assert.Equal(new[] { 0, 180 }, list.Detail.RotationChoices);
        Assert.Empty(store.Saves);
    }

    [Fact]
    public void DeviceRotationBrightness_Runtime_ConnectedDevice_ReceivesOnce()
    {
        var link = new RecordingLink();
        var scheduler = new ManualScheduler();
        var runtime = new DeviceRuntime(() => new[] { RuntimeCandidate }, _ => link, scheduler);
        runtime.StartDiscovery();

        runtime.EnqueueBrightness(RuntimeId, 30);
        runtime.EnqueueRotation(RuntimeId, 180);
        scheduler.TickAll();

        Assert.Equal(new[] { "open", "brightness:30", "rotation:180" }, link.Log);
    }

    [Fact]
    public void DeviceRotationBrightness_Runtime_PendingCommands_FlushLatestPerKindOnConnect()
    {
        var link = new RecordingLink();
        var scheduler = new ManualScheduler();
        var runtime = new DeviceRuntime(() => new[] { RuntimeCandidate }, _ => link, scheduler);

        runtime.EnqueueBrightness(RuntimeId, 20);
        runtime.EnqueueBrightness(RuntimeId, 40);
        Assert.Empty(link.Log);
        runtime.StartDiscovery();
        scheduler.TickAll();

        Assert.Equal(new[] { "open", "brightness:40" }, link.Log);
    }

    [Fact]
    public void DeviceRotationBrightness_Runtime_RemovedDevice_DropsPending()
    {
        var link = new RecordingLink { OpenResult = false };
        var scheduler = new ManualScheduler();
        var found = new[] { RuntimeCandidate };
        var runtime = new DeviceRuntime(() => found, _ => link, scheduler);
        runtime.StartDiscovery();
        runtime.EnqueueRotation(RuntimeId, 180);

        found = Array.Empty<DeviceCandidate>();
        scheduler.TickAll();
        link.OpenResult = true;
        found = new[] { RuntimeCandidate };
        scheduler.TickAll();

        Assert.Equal(DeviceRuntimeState.Connected, Assert.Single(runtime.Devices).State);
        Assert.DoesNotContain("rotation:180", link.Log);
    }

    private const string RuntimeId = "Serial:SER-1";

    private static DeviceCandidate RuntimeCandidate => new(TransportChoice.Serial, 0x1A86, 0x5722, "SER-1", "addr-a");

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new MemoryStream();
        }

        public void TickAll()
        {
            foreach (var tick in _ticks.ToArray()) tick();
        }
    }

    private sealed class RecordingLink : IDeviceLink
    {
        public List<string> Log { get; } = new();
        public bool OpenResult { get; set; } = true;
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() { if (OpenResult) Log.Add("open"); return OpenResult; }
        public void Close() { }
        public bool SetBrightness(int percent) { Log.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) { Log.Add($"rotation:{degrees}"); return true; }
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    [Fact]
    public void DevDetail_Brightness_CommittedOnRelease_NotPerDragStep()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var sink = new FakeLiveDeviceSink();
        var list = BuildList(TwoDevices(), store, sink, new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        d.Brightness = 55;
        d.Brightness = 80;
        Assert.Empty(store.Saves);

        d.ReleaseBrightness();
        AssertSavedFor(store, "dev-1", 1);
        Assert.Equal(80, store.Saves[^1].Settings.Brightness);
        Assert.Contains(("dev-1", 80), sink.Brightness);
    }

    [Fact]
    public void DevDetail_Name_Trim1To40_UniqueAmongDevices_EmptyKeepsCurrentName()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        store.Seed("dev-2", DefaultSettings("Panel B", 40));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        d.Name = "  Kitchen  ";
        Assert.Equal("Kitchen", d.Name);
        AssertSavedFor(store, "dev-1", 1);
        Assert.Equal("Kitchen", store.Saves[^1].Settings.Name);

        d.Name = new string('x', 41);
        Assert.Equal("Kitchen", d.Name);
        Assert.Single(store.Saves);

        d.Name = new string('y', 40);
        Assert.Equal(new string('y', 40), d.Name);
        AssertSavedFor(store, "dev-1", 2);

        d.Name = "Panel B";
        Assert.Equal(new string('y', 40), d.Name);
        Assert.Equal(2, store.Saves.Count);

        d.Name = "   ";
        Assert.Equal(new string('y', 40), d.Name);
        Assert.Equal(2, store.Saves.Count);
    }

    private static (DeviceDetailViewModel Detail, FakeDialogService Dialogs, FakeDeviceSettingsStore Store) BuildRenameDetail()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        store.Seed("dev-2", DefaultSettings("Panel B", 40));
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(TwoDevices(), dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        Assert.NotNull(list.Detail);
        return (list.Detail, dialogs, store);
    }

    [Theory]
    [InlineData(null, "dev.detail.name.empty")]
    [InlineData("", "dev.detail.name.empty")]
    [InlineData("   ", "dev.detail.name.empty")]
    [InlineData("0123456789012345678901234567890123456789X", "dev.detail.name.error")]
    [InlineData("Panel B", "dev.detail.name.error")]
    public void T313_DevDetail_RejectedRename_KeepsName_NoSave_ShowsOneNotice(string? input, string messageKey)
    {
        var (d, dialogs, store) = BuildRenameDetail();
        var raised = new List<string?>();
        d.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        d.Name = input!;

        Assert.Equal("Panel A", d.Name);
        Assert.Contains("Name", raised);
        Assert.Empty(store.Saves);
        var request = Assert.Single(dialogs.Requests);
        Assert.Equal(new ConfirmRequest("Dlg.Notice", "dev.detail.name.label", messageKey, DialogButton.Ok), request);
    }

    [Fact]
    public void T313_DevDetail_ValidOrUnchangedRename_ShowsNoNotice()
    {
        var (d, dialogs, store) = BuildRenameDetail();

        d.Name = "Panel A";
        Assert.Empty(dialogs.Requests);
        Assert.Empty(store.Saves);

        d.Name = "  Kitchen ";
        Assert.Equal("Kitchen", d.Name);
        Assert.Single(store.Saves);
        Assert.Empty(dialogs.Requests);
    }

    // T380 (F:46 follow-up): the inline name error is gone (user-decisions.md:33); the pop-up notice is the only feedback.
    [Fact]
    public void T380_DevDetail_HasNoInlineNameErrorMembers()
    {
        var type = typeof(DeviceDetailViewModel);
        Assert.Null(type.GetProperty("NameError"));
        Assert.Null(type.GetProperty("NameErrorVisible"));
        Assert.Null(type.GetMethod("SetNameError", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public));
    }

    [Fact]
    public void T380_DevDetail_RejectedRename_StillShowsExactlyOneNotice()
    {
        var (d, dialogs, store) = BuildRenameDetail();
        d.Name = new string('x', 41);
        d.Name = "   ";
        d.Name = "Panel B";
        Assert.Equal("Panel A", d.Name);
        Assert.Empty(store.Saves);
        Assert.Equal(3, dialogs.Requests.Count);
        foreach (var request in dialogs.Requests)
        {
            Assert.Equal("Dlg.Notice", request.DialogId);
            Assert.Equal(DialogButton.Ok, request.DefaultButton);
        }
    }

    // T380: a fault inside the fire-and-forget notice task must be observed (no unobserved task exception); the name stays rejected.
    [Fact]
    public async Task T380_DevDetail_FaultingNoticeDialog_ObservesFault_KeepsName()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var dialogs = new FaultingDialogService();
        var list = new DeviceListViewModel(TwoDevices(), dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        var unobserved = new List<UnobservedTaskExceptionEventArgs?>();
        var handler = new EventHandler<UnobservedTaskExceptionEventArgs>((_, e) => { lock (unobserved) unobserved.Add(e); });
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += handler;
        try
        {
            d.Name = new string('x', 41);
            Assert.Equal("Panel A", d.Name);
            Assert.Empty(store.Saves);
            // Give the fire-and-forget task time to complete and the finalizer time to observe the fault.
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                await System.Threading.Tasks.Task.Delay(50);
                lock (unobserved) { if (unobserved.Count > 0) break; }
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.True(dialogs.Requests.Count == 1);
        }
        finally
        {
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    [Fact]
    public void DevDetail_SleepDelay_ClampedToWireByte_DisabledWhenSleepOff()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        Assert.False(d.SleepMode);
        Assert.False(d.SleepDelayEnabled);

        d.SleepMode = true;
        Assert.True(d.SleepDelayEnabled);

        // S02 has no explicit sleep-delay range; S01 op 125 carries it as one byte. Assumption flagged in report.
        d.SleepDelayMin = -5;
        Assert.Equal(0, d.SleepDelayMin);

        d.SleepDelayMin = 1000;
        Assert.Equal(255, d.SleepDelayMin);

        d.SleepMode = false;
        Assert.False(d.SleepDelayEnabled);
    }

    [Fact]
    public void DevDetail_Schedule_InvalidRowsRejectedInline_ValidRowAccepted()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", new DeviceSettingsDto("Panel A", 10, false, 5, 0, 0, 0, 0, "alpha", new[] { new ScheduleRowDto(480, 600, null) }));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(300, 300, null) }, out var e1));
        Assert.False(string.IsNullOrWhiteSpace(e1));

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, 101) }, out var e2));
        Assert.False(string.IsNullOrWhiteSpace(e2));

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, -1) }, out var e3));
        Assert.False(string.IsNullOrWhiteSpace(e3));

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(500, 700, 20) }, out var e4));
        Assert.False(string.IsNullOrWhiteSpace(e4));

        Assert.Empty(store.Saves);
        Assert.Single(d.Schedule);
        Assert.Equal(480, d.Schedule[0].FromMinute);

        Assert.True(d.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, 30), new ScheduleRowDto(600, 720, null) }, out var ok));
        Assert.Null(ok);
        AssertSavedFor(store, "dev-1", 1);
    }

    // S09 DD2 (2026-11-15): schedule errors are dedicated dev.error.schedule.* lang keys.
    [Fact]
    public void DevDetail_ScheduleInvalidWindow_ReturnsScheduleWindowKey()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(300, 300, null) }, out var e1));
        Assert.Equal("dev.error.schedule.window", e1);
        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(-1, 60, null) }, out var e2));
        Assert.Equal("dev.error.schedule.window", e2);
        Assert.Empty(store.Saves);
        Assert.Empty(d.Schedule);
    }

    [Fact]
    public void DevDetail_ScheduleInvalidDim_ReturnsScheduleDimKey()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, 101) }, out var e1));
        Assert.Equal("dev.error.schedule.dim", e1);
        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, -1) }, out var e2));
        Assert.Equal("dev.error.schedule.dim", e2);
        Assert.Empty(store.Saves);
        Assert.Empty(d.Schedule);
    }

    [Fact]
    public void DevDetail_ScheduleOverlap_StoredOrNewRows_ReturnsScheduleOverlapKey()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", new DeviceSettingsDto("Panel A", 10, false, 5, 0, 0, 0, 0, "alpha", new[] { new ScheduleRowDto(480, 600, null) }));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(500, 700, 20) }, out var e1));
        Assert.Equal("dev.error.schedule.overlap", e1);
        Assert.False(d.TrySetSchedule(new[] { new ScheduleRowDto(0, 300, null), new ScheduleRowDto(200, 400, null) }, out var e2));
        Assert.Equal("dev.error.schedule.overlap", e2);
        Assert.Empty(store.Saves);
        Assert.Single(d.Schedule);
    }

    [Fact]
    public void DevDetail_ScheduleUnavailable_NoStore_ReturnsScheduleUnavailableKey()
    {
        var info = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0);
        var vm = new DeviceDetailViewModel(info, new FakeDialogService(), null!, new FakeLiveDeviceSink(),
            new FakeDebounceClock(), new FakeDeviceSource(info));

        var ok = vm.TrySetSchedule(new[] { new ScheduleRowDto(0, 60, null) }, out var error);
        Assert.False(ok);
        Assert.Equal("dev.error.schedule.unavailable", error);
    }

    [Theory]
    [InlineData("dev.error.schedule.window")]
    [InlineData("dev.error.schedule.dim")]
    [InlineData("dev.error.schedule.overlap")]
    [InlineData("dev.error.schedule.unavailable")]
    public void DevDetail_ScheduleErrorKey_ExistsInEnJson_WithNonEmptyText(string key)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), "lang", "en.json")));
        Assert.True(doc.RootElement.TryGetProperty(key, out var value), "Missing lang key: " + key);
        Assert.False(string.IsNullOrWhiteSpace(value.GetString()), "Empty lang text: " + key);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) return dir.FullName;
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    [Fact]
    public void DevDetail_RotationFlipModesTheme_ReachLiveSink_ForSelectedDevice()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        store.Seed("dev-2", DefaultSettings("Panel B", 40));
        var sink = new FakeLiveDeviceSink();
        var square = new FakeDeviceSource(new DeviceInfo("dev-1", "4inch", DeviceConnectionState.Connected, 0));
        var list = BuildList(square, store, sink, new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);

        d.SetRotation(270);
        Assert.Equal(270, d.Rotation);
        Assert.Contains(("dev-1", 270, 0), sink.Displays);

        d.SetRotation(45);
        Assert.Equal(270, d.Rotation);
        Assert.DoesNotContain(("dev-1", 45, 0), sink.Displays);

        d.Flip = 1;
        Assert.Contains(("dev-1", 270, 1), sink.Displays);

        d.StartMode = 2;
        d.OfflineMode = 1;
        Assert.Contains(("dev-1", 2, 1), sink.Modes);

        d.ActiveThemeId = "beta";
        Assert.Contains(("dev-1", "beta"), sink.Themes);
    }

    [Fact]
    public void DevDetail_SwitchingDevice_ReloadsValuesFromStore()
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", DefaultSettings("Panel A", 10));
        store.Seed("dev-2", DefaultSettings("Panel B", 40));
        var list = BuildList(TwoDevices(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());

        list.Select(1);
        Assert.Equal(40, list.Detail?.Brightness);

        store.Seed("dev-1", DefaultSettings("Panel A", 77));
        list.Select(0);
        Assert.Equal("Panel A", list.Detail?.Name);
        Assert.Equal(77, list.Detail?.Brightness);
        Assert.Contains("dev-1", store.LoadedIds);

        list.Select(1);
        Assert.Equal("Panel B", list.Detail?.Name);
        Assert.Equal(40, list.Detail?.Brightness);
    }

    // T023: gallery "active" mark is per-display; never an implicit device[0] with 2+ displays.
    private static FakeDeviceSettingsStore ThemedStore(params string[] ids)
    {
        var store = new FakeDeviceSettingsStore();
        foreach (var id in ids)
            store.Seed(id, DefaultSettings("Panel " + id, 10) with { ActiveThemeId = "theme-" + id });
        return store;
    }

    private static DeviceInfo Dev(string id) => new(id, "Panel " + id, DeviceConnectionState.Connected, 0);

    [Fact]
    public void T023_TwoDevices_NoneSelected_GalleryMarksNoTheme_AndApplyStaysDisabled()
    {
        var store = ThemedStore("dev-1", "dev-2");
        var devices = TwoDevices();
        var list = BuildList(devices, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("Alpha"), new FakeDialogService());
        themes.SelectTheme(0);

        Assert.Null(list.SelectedDeviceId);
        Assert.Null(list.ActiveThemeIdForGallery);
        Assert.Empty(store.LoadedIds);
        Assert.False(themes.ApplyEnabled);
    }

    [Fact]
    public void T023_TwoDevices_SelectionDrivesGalleryMark_AndDeselectClearsIt()
    {
        var list = BuildList(TwoDevices(), ThemedStore("dev-1", "dev-2"), new FakeLiveDeviceSink(), new FakeDebounceClock());

        list.Select(0);
        Assert.Equal("theme-dev-1", list.ActiveThemeIdForGallery);
        list.Select(1);
        Assert.Equal("theme-dev-2", list.ActiveThemeIdForGallery);
        list.Select(-1);
        Assert.Null(list.ActiveThemeIdForGallery);
        list.Select(0);
        list.Select(5);
        Assert.Null(list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void T023_OneDevice_NoneSelected_MarksItsTheme_AndSelectKeepsIt()
    {
        var store = ThemedStore("dev-1");
        var list = BuildList(new FakeDeviceSource(Dev("dev-1")), store, new FakeLiveDeviceSink(), new FakeDebounceClock());

        Assert.Equal("theme-dev-1", list.ActiveThemeIdForGallery);
        list.Select(0);
        Assert.Equal("theme-dev-1", list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void T023_LoneOffDevice_StillMarksItsTheme()
    {
        var off = new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Off, 0);
        var list = BuildList(new FakeDeviceSource(off), ThemedStore("dev-1"), new FakeLiveDeviceSink(), new FakeDebounceClock());

        Assert.Equal("theme-dev-1", list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void T023_NoDevices_GalleryMarkIsNull_WithoutStoreRead()
    {
        var store = new FakeDeviceSettingsStore();
        var list = BuildList(new FakeDeviceSource(), store, new FakeLiveDeviceSink(), new FakeDebounceClock());

        Assert.Null(list.ActiveThemeIdForGallery);
        Assert.Empty(store.LoadedIds);
    }

    [Fact]
    public void T023_NoSettingsStore_OneDevice_GalleryMarkIsNull()
    {
        var list = new DeviceListViewModel(new FakeDeviceSource(Dev("dev-1")), new FakeDialogService());

        Assert.Null(list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void T023_SelectedDeviceForgotten_ThreeToTwo_GalleryMarkIsNull()
    {
        var devices = new FakeDeviceSource(Dev("dev-1"), Dev("dev-2"), Dev("dev-3"));
        var list = BuildList(devices, ThemedStore("dev-1", "dev-2", "dev-3"), new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(2);
        Assert.Equal("theme-dev-3", list.ActiveThemeIdForGallery);

        Assert.True(devices.Forget("dev-3"));
        devices.Update(Dev("dev-1"));

        Assert.Null(list.SelectedDeviceId);
        Assert.Equal(2, list.Rows.Count);
        Assert.Null(list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void T023_SelectedDeviceForgotten_TwoToOne_FallsBackToRemainingDevice()
    {
        var devices = TwoDevices();
        var list = BuildList(devices, ThemedStore("dev-1", "dev-2"), new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        Assert.Equal("theme-dev-1", list.ActiveThemeIdForGallery);

        Assert.True(devices.Forget("dev-1"));
        devices.Update(Dev("dev-2"));

        Assert.Null(list.SelectedDeviceId);
        Assert.Equal("theme-dev-2", list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void T023_SelectedDeviceGoesOff_SelectionAndMarkKept()
    {
        var devices = TwoDevices();
        var list = BuildList(devices, ThemedStore("dev-1", "dev-2"), new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(1);

        devices.Update(new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Off, 0));

        Assert.Equal("dev-2", list.SelectedDeviceId);
        Assert.Equal("theme-dev-2", list.ActiveThemeIdForGallery);
    }

    [Fact]
    public void DevDetail_PanelName_FromDeviceInfo_UpdatesOnChange_NameUnchanged()
    {
        DeviceInfo Info(string? panel) => new("dev-1", "Serial 1A86:5722", DeviceConnectionState.Connected, 0, PanelName: panel);
        var devices = new FakeDeviceSource(Info(null));
        var list = BuildList(devices, ThemedStore("dev-1"), new FakeLiveDeviceSink(), new FakeDebounceClock());
        list.Select(0);
        var d = list.Detail;
        Assert.NotNull(d);
        Assert.Equal("Serial 1A86:5722", d.PanelName);
        var raised = new List<string?>();
        d.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        devices.Update(Info("88inch"));

        Assert.Equal("88inch", d.PanelName);
        Assert.Contains(nameof(DeviceDetailViewModel.PanelName), raised);
        Assert.NotEqual("88inch", d.Name);
        var fresh = new DeviceDetailViewModel(Info("88inch"), new FakeDialogService(), null!, new FakeLiveDeviceSink(),
            new FakeDebounceClock(), devices);
        Assert.Equal("88inch", fresh.PanelName);
        Assert.Equal("Serial 1A86:5722", fresh.Name);
    }

    private static DeviceDetailViewModel DesktopDetail(DeviceInfo info)
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed(info.Id, DefaultSettings(info.Name, 10));
        return new DeviceDetailViewModel(info, new FakeDialogService(), store, new FakeLiveDeviceSink(), new FakeDebounceClock(), new FakeDeviceSource(info));
    }

    [Fact]
    public void Dm08_DesktopModeVisible_And_HidesRotationBrightnessWhenOn()
    {
        var nonCapable = DesktopDetail(new DeviceInfo("d1", "Std", DeviceConnectionState.Connected, 0));
        Assert.False(nonCapable.DesktopModeVisible);
        Assert.True(nonCapable.RotationAndBrightnessVisible);

        var capable = DesktopDetail(new DeviceInfo("d2", "Cap", DeviceConnectionState.Connected, 0, IsDesktopCapable: true));
        Assert.True(capable.DesktopModeVisible);
        Assert.False(capable.DesktopModeIsOn);
        Assert.True(capable.RotationAndBrightnessVisible);

        var hid = DesktopDetail(new DeviceInfo("d3", "Hid", DeviceConnectionState.Connected, 0, IsDesktopMode: true));
        Assert.True(hid.DesktopModeVisible);
        Assert.True(hid.DesktopModeIsOn);
        Assert.False(hid.RotationAndBrightnessVisible);
    }

    [Fact]
    public async Task Dm08_WarnCancel_SkipsDriverProbeAndOp150_UacCancelStaysOff()
    {
        var vm = DesktopDetail(new DeviceInfo("d1", "Cap", DeviceConnectionState.Connected, 0, IsDesktopCapable: true));
        bool probed = false, switched = false;
        vm.WarnBeforeEnableRequested = () => Task.FromResult(false);
        vm.IsDriverPresentProbe = () => { probed = true; return false; };
        vm.SwitchToDesktopAction = () => { switched = true; return true; };

        await vm.ToggleDesktopModeAsync();
        Assert.False(probed);
        Assert.False(switched);
        Assert.False(vm.DesktopModeIsOn);

        vm.WarnBeforeEnableRequested = () => Task.FromResult(true);
        vm.DriverInstallPromptRequested = () => Task.FromResult(false); // UAC declined / closed
        await vm.ToggleDesktopModeAsync();
        Assert.True(probed);
        Assert.False(switched);
        Assert.False(vm.DesktopModeIsOn);
    }

    [Fact]
    public async Task Dm08_20sDecline_Reverts_FailedReturnRaisesDialog_AndExportLogsWired()
    {
        var vm = DesktopDetail(new DeviceInfo("d1", "Cap", DeviceConnectionState.Connected, 0, IsDesktopCapable: true));
        int monitorCalls = 0;
        bool failedDlg = false, exported = false;
        vm.WarnBeforeEnableRequested = () => Task.FromResult(true);
        vm.IsDriverPresentProbe = () => true;
        vm.SwitchToDesktopAction = () => true;
        vm.Confirm20sRequested = () => Task.FromResult(false); // timeout/revert
        vm.SwitchToMonitorAction = () => ++monitorCalls >= 2; // fail first, succeed on retry
        vm.FailedReturnDialogRequested = () => { failedDlg = true; return Task.FromResult(true); };
        vm.ExportDesktopLogsRequested = () => exported = true;

        await vm.ToggleDesktopModeAsync();
        Assert.Equal(2, monitorCalls);
        Assert.True(failedDlg);
        Assert.False(vm.DesktopModeIsOn);

        vm.ExportDesktopLogsCommand.Execute(null);
        Assert.True(exported);
    }
}

internal sealed class FakeDeviceSource : IDeviceSource
{
    private readonly List<DeviceInfo> _devices;

    public FakeDeviceSource(params DeviceInfo[] devices)
    {
        _devices = devices.ToList();
    }

    public IReadOnlyList<DeviceInfo> Devices => _devices;

    public event EventHandler? Changed;

    public int ChangedSubscribers => Changed?.GetInvocationList().Length ?? 0;

    public bool Forget(string id) => _devices.RemoveAll(d => d.Id == id) > 0;

    public void Update(DeviceInfo info)
    {
        var index = _devices.FindIndex(d => d.Id == info.Id);
        _devices[index] = info;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeDialogService : IDialogService
{
    public List<ConfirmRequest> Requests { get; } = new();

    public bool Answer { get; set; }

    public Action? OnConfirm { get; set; }

    public Task<bool> ConfirmAsync(ConfirmRequest request)
    {
        Requests.Add(request);
        OnConfirm?.Invoke();
        return Task.FromResult(Answer);
    }
}

internal sealed class PendingDialogService : IDialogService
{
    private readonly TaskCompletionSource<bool> _open = new();

    public List<ConfirmRequest> Requests { get; } = new();

    public Task<bool> ConfirmAsync(ConfirmRequest request)
    {
        Requests.Add(request);
        return _open.Task;
    }

    // xUnit waits for async void callers, so every opened dialog must be completed before the test ends.
    public void Close() => _open.TrySetResult(false);
}

internal sealed class FaultingDialogService : IDialogService
{
    public List<ConfirmRequest> Requests { get; } = new();

    public Task<bool> ConfirmAsync(ConfirmRequest request)
    {
        Requests.Add(request);
        return Task.FromException<bool>(new InvalidOperationException("dialog fault"));
    }
}

internal sealed class FakeThemeLibrary : IThemeLibrary
{
    private readonly List<string> _themes;

    public FakeThemeLibrary(params string[] themes)
    {
        _themes = themes.ToList();
    }

    public IReadOnlyList<string> Themes => _themes;

}

internal sealed class FakeAppSettingsStore : IAppSettingsStore
{
    private readonly Dictionary<string, string> _values = new();

    public int WriteCount { get; private set; }

    public string? Read(string key) => _values.TryGetValue(key, out var value) ? value : null;

    public void Write(string key, string value)
    {
        _values[key] = value;
        WriteCount++;
    }
}

internal sealed class FakeDeviceSettingsStore : IDeviceSettingsStore
{
    private readonly Dictionary<string, DeviceSettingsDto> _values = new();

    public List<string> LoadedIds { get; } = new();

    public List<(string Id, DeviceSettingsDto Settings)> Saves { get; } = new();

    public void Seed(string id, DeviceSettingsDto settings) => _values[id] = settings;

    public DeviceSettingsDto Load(string stableId)
    {
        LoadedIds.Add(stableId);
        return _values[stableId];
    }

    public void Save(string stableId, DeviceSettingsDto settings)
    {
        Saves.Add((stableId, settings));
        _values[stableId] = settings;
    }
}

internal sealed class FakeLiveDeviceSink : ILiveDeviceSink
{
    public List<(string Id, int Percent)> Brightness { get; } = new();

    public List<(string Id, int Rotation, int Flip)> Displays { get; } = new();

    public List<(string Id, int StartMode, int OfflineMode)> Modes { get; } = new();

    public List<(string Id, string? ThemeId)> Themes { get; } = new();

    public List<(string Id, bool Hide)> HideDataApplies { get; } = new();

    public void ApplyBrightness(string id, int percent) => Brightness.Add((id, percent));

    public void ApplyDisplay(string id, int rotation, int flip) => Displays.Add((id, rotation, flip));

    public void ApplyModes(string id, int startMode, int offlineMode) => Modes.Add((id, startMode, offlineMode));

    public void ApplyTheme(string id, string? themeId) => Themes.Add((id, themeId));

    public void ApplyHideData(string id, bool hideData) => HideDataApplies.Add((id, hideData));

    public List<string> Reboots { get; } = new();

    public List<(string Id, int Brightness, int StartMode, int Flip, int SleepMin)> Persistent { get; } = new();

    public void Reboot(string id) => Reboots.Add(id);

    public bool PersistentResult { get; set; } = true;

    public bool ApplyPersistentConfig(string id, int brightness, int startMode, int flip, int sleepMin)
    {
        Persistent.Add((id, brightness, startMode, flip, sleepMin));
        return PersistentResult;
    }

    public List<string> Starts { get; } = new();

    public List<string> Stops { get; } = new();

    public bool StartResult { get; set; } = true;

    public bool ThrowOnStart { get; set; }

    public bool StartRun(string id)
    {
        Starts.Add(id);
        if (ThrowOnStart) throw new InvalidOperationException("start failed");
        return StartResult;
    }

    public void StopRun(string id) => Stops.Add(id);

    public bool Running { get; set; }

    public bool ThrowOnQuery { get; set; }

    public bool IsRunning(string id)
    {
        if (ThrowOnQuery) throw new InvalidOperationException("query failed");
        return Running;
    }
}

// Manual clock: a scheduled callback fires once Advance() reaches its due time.
internal sealed class FakeDebounceClock : IDebounceScheduler
{
    private long _now;
    private long _due;
    private Action? _pending;

    public void Schedule(int delayMs, Action callback)
    {
        _pending = callback;
        _due = _now + delayMs;
    }

    public void Advance(int ms)
    {
        _now += ms;
        if (_pending is null || _now < _due) return;
        var run = _pending;
        _pending = null;
        run();
    }
}
