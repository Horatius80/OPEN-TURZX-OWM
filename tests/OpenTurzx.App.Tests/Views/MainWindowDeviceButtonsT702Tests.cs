// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T702: Device page bottom row Desktop mode, Device, Refresh, Clear cache (look approved 2026-12-23).
[Collection("Views")]
public class MainWindowDeviceButtonsT702Tests
{
    private const string DeviceId = "dev-1";
    private const string Desktop = "DevDetail.DesktopMode";
    private const string Clear = "DevDetail.Btn.ClearCache";
    private static readonly string[] Row = { "DevDetail.Btn.Device", "DevDetail.Btn.Refresh", Clear };
    private static readonly string[] Langs = { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" };

    private sealed class CountingOps : IDeviceFileOps
    {
        public List<string> Cleared { get; } = new();
        public Task<DeviceStorage?> ReadStorageAsync(string id) => Task.FromResult<DeviceStorage?>(null);
        public Task<IReadOnlyList<string>> ListAsync(string id, string root) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<bool> UploadAsync(string id, string root, string localPath) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, string root, string name) => Task.FromResult(false);
        public Task<bool> PlayAsync(string id, string root, string name) => Task.FromResult(false);
        public Task StopAsync(string id) => Task.CompletedTask;
        public bool IsSupported(string id) => true;
        public Task<bool> ClearCacheAsync(string id) { Cleared.Add(id); return Task.FromResult(true); }
    }

    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return Path.Combine(d!.FullName, "lang");
    }

    private static Window Open(UiSession ui, ThemeMode mode, string lang = "cs", DeviceConnectionState state = DeviceConnectionState.Connected, FakeDialogService? dialogs = null, IDeviceFileOps? ops = null, Action<FakeDeviceSource>? onDevices = null)
    {
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = LangDir(), Setting = lang });
        InfoLoc.Shared = loc;
        dialogs ??= new FakeDialogService();
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>()));
        var devices = new FakeDeviceSource(new DeviceInfo(DeviceId, "TURZX 88inch", state, 0, IsDesktopCapable: true));
        onDevices?.Invoke(devices);
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock()) { FileOps = ops };
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });
        return window;
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    private static FrameworkElement Need(Window w, string id)
    {
        var el = Walk((FrameworkElement)w.Content).OfType<FrameworkElement>()
            .FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    private static Rect ScreenRect(FrameworkElement e, Window w)
    {
        var o = e.PointToScreen(new Point(0, 0));
        var r = ((FrameworkElement)w.Content).PointToScreen(new Point(0, 0));
        return new Rect(o.X - r.X, o.Y - r.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void Near(double actual, double expected, string what) =>
        Assert.True(Math.Abs(actual - expected) <= 1, $"{what}: actual {actual:0.##}, expected {expected}+-1");

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void BottomRow_ApprovedOrderAndBounds(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = Open(ui, mode);
        ui.Invoke(() =>
        {
            var r = Row.Select(id => ScreenRect(Need(w, id), w)).ToArray();
            double[] left = { 665, 771, 877 };
            double[] width = { 94, 94, 126 };
            for (var i = 0; i < Row.Length; i++)
            {
                Near(r[i].Left, left[i], Row[i] + " x");
                Near(r[i].Top, 726, Row[i] + " y");
                Near(r[i].Width, width[i], Row[i] + " w");
                Near(r[i].Height, 38, Row[i] + " h");
            }

            Near(r[2].Right, ScreenRect(Need(w, "DevDetail.Btn.StopStart"), w).Right, "Clear cache right = Run right");
            var sw = ScreenRect(Need(w, "DevDetail.UiSwitch"), w);
            var dm = ScreenRect(Need(w, Desktop), w);
            Assert.True(sw.Right < dm.Left, $"Show data switch {sw} overlaps Desktop mode {dm}");
            Assert.True(dm.Right < r[0].Left, $"Desktop mode {dm} overlaps Device {r[0]}");
            Assert.True(Need(w, Desktop).IsEnabled);
            Assert.True(Need(w, Clear).IsEnabled);
            return true;
        });
    }

    [Fact]
    public void DisconnectedDevice_BothDisabled()
    {
        using var ui = new UiSession();
        var w = Open(ui, ThemeMode.Light, state: DeviceConnectionState.Disconnected);
        ui.Invoke(() =>
        {
            Assert.False(Need(w, Desktop).IsEnabled);
            Assert.False(Need(w, Clear).IsEnabled);
            return true;
        });
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void ClearCache_Click_CallsOpsOnlyWhenConfirmed(bool answer, int calls)
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService { Answer = answer };
        var ops = new CountingOps();
        FakeDeviceSource? source = null;
        var w = Open(ui, ThemeMode.Light, dialogs: dialogs, ops: ops, onDevices: d => source = d);
        int subscribers = source!.ChangedSubscribers;
        ui.Invoke(() =>
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(Need(w, Clear));
            ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
            return true;
        });
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        Assert.Equal("dev.sub.clear.title", Assert.Single(dialogs.Requests).Title);
        Assert.Equal(calls, ops.Cleared.Count);
        Assert.Equal(subscribers, source.ChangedSubscribers);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void BottomRow_LabelsFit_AllLanguages(ThemeMode mode)
    {
        foreach (var lang in Langs)
        {
            using var ui = new UiSession();
            var w = Open(ui, mode, lang);
            ui.Invoke(() =>
            {
                foreach (var id in Row)
                {
                    var button = Need(w, id);
                    var text = Assert.Single(Walk(button).OfType<TextBlock>());
                    var probe = new TextBlock { Text = text.Text, FontSize = text.FontSize, FontFamily = text.FontFamily, FontWeight = text.FontWeight };
                    probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(probe.DesiredSize.Width <= button.ActualWidth, $"{lang} {id} '{text.Text}': {probe.DesiredSize.Width:0.#} > {button.ActualWidth}");
                }

                return true;
            });
        }
    }
}
