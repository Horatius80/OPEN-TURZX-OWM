// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S18 review fixes: device state refresh, UiSwitchVisible notification, cached commands, theme combo re-entrancy.
public class S18VmFixTests
{
    private sealed class CountingApplier : IThemeDeviceApplier
    {
        public int Calls;
        public void ApplyManual(string deviceId, string themeId) => Calls++;
    }

    private static (FakeDeviceSource Src, DeviceDetailViewModel Detail, List<string> Raised) Detail(DeviceConnectionState state, string name = "Panel A")
    {
        var src = new FakeDeviceSource(new DeviceInfo("dev-1", name, state, 0));
        var list = new DeviceListViewModel(src, new FakeDialogService());
        list.Select(0);
        var raised = new List<string>();
        list.Detail!.PropertyChanged += (_, e) => raised.Add(e.PropertyName ?? "");
        return (src, list.Detail!, raised);
    }

    [Fact]
    public void B_StateChange_FlipsDeviceEditable_AndRaises()
    {
        var (src, d, raised) = Detail(DeviceConnectionState.Connected);
        Assert.True(d.DeviceEditable);
        Assert.True(d.ClearCacheEnabled);
        src.Update(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0));
        Assert.False(d.DeviceAttached);
        Assert.False(d.DeviceEditable);
        Assert.Contains(nameof(DeviceDetailViewModel.DeviceEditable), raised);
        Assert.False(d.ClearCacheEnabled);
        Assert.Contains(nameof(DeviceDetailViewModel.ClearCacheEnabled), raised);
    }

    [Fact]
    public void C_ModelChange_RaisesUiSwitchVisible()
    {
        var (src, d, raised) = Detail(DeviceConnectionState.Connected);
        Assert.True(d.UiSwitchVisible);
        src.Update(new DeviceInfo("dev-1", "Panel 68inch", DeviceConnectionState.Connected, 0));
        Assert.False(d.UiSwitchVisible);
        Assert.Contains(nameof(DeviceDetailViewModel.UiSwitchVisible), raised);
    }

    [Theory]
    [InlineData("VID_1D6B&PID_A068", "Panel A", true)]
    [InlineData("VID_1CBE&PID_0068", "Panel A", true)]
    [InlineData("VID_1CBE&PID_A068", "Panel A", true)]
    [InlineData(" vid_1cbe&Pid_a068 ", "Panel A", true)]
    [InlineData("VID_1D6B&PID_A065", "Panel A", false)]
    [InlineData("", "88inch", false)]
    [InlineData(null, "88inch", false)]
    [InlineData(null, "68inch", true)]
    public void BurnPreventVisibility_IsKeyedOnDeviceCode_WithNameFallback(string? code, string name, bool visible)
    {
        var src = new FakeDeviceSource(new DeviceInfo("dev-1", name, DeviceConnectionState.Connected, 0, Code: code));
        var list = new DeviceListViewModel(src, new FakeDialogService());
        list.Select(0);

        Assert.Equal(visible, list.Detail!.BurnPreventVisible);
        Assert.Equal(!visible, list.Detail!.UiSwitchVisible);
    }

    [Fact]
    public void CodeChange_RaisesBurnPreventAndUiSwitchVisible()
    {
        var (src, d, raised) = Detail(DeviceConnectionState.Connected);
        Assert.False(d.BurnPreventVisible);
        src.Update(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0, Code: "VID_1D6B&PID_A068"));
        Assert.True(d.BurnPreventVisible);
        Assert.False(d.UiSwitchVisible);
        Assert.Contains(nameof(DeviceDetailViewModel.BurnPreventVisible), raised);
        Assert.Contains(nameof(DeviceDetailViewModel.UiSwitchVisible), raised);
    }

    private sealed class BurnPreventSink : ILiveDeviceSink
    {
        public List<(string Id, bool On)> Applies { get; } = new();
        public void ApplyBrightness(string id, int percent) { }
        public void ApplyDisplay(string id, int rotation, int flip) { }
        public void ApplyModes(string id, int startMode, int offlineMode) { }
        public void ApplyTheme(string id, string? themeId) { }
        public void ApplyBurnPrevent(string id, bool burnPrevent) => Applies.Add((id, burnPrevent));
    }

    [Fact]
    public void BurnPreventToggle_OnCodeOnlyDevice_WritesStoreAndSink()
    {
        var src = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0, Code: "VID_1CBE&PID_0068"));
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", new DeviceSettingsDto("Panel A", 40, true, 5, 90, 2, 1, 2, "theme-a", Array.Empty<ScheduleRowDto>(), false, true, true, false));
        var sink = new BurnPreventSink();
        var list = new DeviceListViewModel(src, new FakeDialogService(), store, sink, new FakeDebounceClock());
        list.Select(0);

        Assert.True(list.Detail!.BurnPreventVisible);
        list.Detail!.BurnPrevent = false;

        Assert.False(store.Saves[^1].Settings.BurnPrevent);
        Assert.Equal(("dev-1", false), Assert.Single(sink.Applies));
    }

    [Fact]
    public void D_MenuCommands_AreCached()
    {
        var devices = new FakeDeviceSource();
        var t = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("A"), new FakeDialogService());
        Assert.Same(t.ToggleEditMenuCommand, t.ToggleEditMenuCommand);
        Assert.Same(t.MenuNewCommand, t.MenuNewCommand);
        Assert.Same(t.MenuEditCommand, t.MenuEditCommand);
        Assert.Same(t.MenuOpenCommand, t.MenuOpenCommand);
    }

    [Fact]
    public void A_RebuildingThemeItems_DoesNotApplyTheme()
    {
        var src = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService { Answer = true };
        var applier = new CountingApplier();
        var themes = new ThemeLibraryViewModel(src, new FakeThemeLibrary("A", "B", "C"), dialogs, null, null, null, null, applier);
        var shell = new ShellModel(new DeviceListViewModel(src, dialogs), themes,
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UnixEpoch), null);
        var rebuilt = 0;
        // A combo may push a transient selection while its ItemsSource is rebuilt.
        shell.ThemeItems.CollectionChanged += (_, e) =>
        {
            if (e.NewItems is { Count: > 0 })
            {
                rebuilt++;
                shell.ActiveThemeItem = (ThemeItem)e.NewItems[0]!;
            }
        };

        themes.RefreshList();

        Assert.True(rebuilt > 0);
        Assert.Equal(0, applier.Calls);
        // a user selection afterwards still applies
        shell.ActiveThemeItem = shell.ThemeItems[1];
        Assert.Equal(1, applier.Calls);
    }
}
