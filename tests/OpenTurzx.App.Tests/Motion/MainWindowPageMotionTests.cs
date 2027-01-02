// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Motion;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Motion;

// T952: main window pages fade in on navigation. Off-screen only. UiMotion state is static, hence the "Views" collection.
[Collection("Views")]
public class MainWindowPageMotionTests
{
    private JsonNode? _value;

    private void Run(bool on, Action<MainWindow> body)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        using var ui = UiSession.OnApplicationThread();
        InfoLoc.Shared = loc;
        var devices = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, new FakeDeviceSettingsStore(), new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        _value = JsonValue.Create(on);
        try
        {
            ui.Invoke(() => { UiMotion.Attach(() => _value); return true; });
            var window = (MainWindow)ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 });
            ui.Invoke(() => { Pump(window); body(window); return true; });
        }
        finally
        {
            _value = null;
            ui.Invoke(() => { UiMotion.Attach(() => _value); return true; });
        }
    }

    private static void Pump(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void PumpUntil(Func<bool> done, int limitMs = 3000)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < limitMs)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    private static void Show(MainWindow w, int page) =>
        typeof(MainWindow).GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, new object[] { page });

    private static FrameworkElement Page(MainWindow w, int page)
    {
        var pages = ((Grid)w.Content).Children.OfType<Grid>().First().Children;
        return page switch
        {
            0 => pages.OfType<InfoView>().First(),
            1 => pages.OfType<GroupBox>().First(),
            2 => pages.OfType<SettingsView>().First(),
            _ => pages.OfType<SysInfoView>().First(),
        };
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(0)]
    public void MainWindowPageMotion_on_new_page_fades_to_opaque(int target) => Run(true, w =>
    {
        if (target == 0) Show(w, 2);
        var page = Page(w, target);
        var opacity = DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(UIElement));
        var fading = new List<double>(); // values under the clock only: ShowPage's own write of 0 does not count
        EventHandler record = (_, _) => { if (page.HasAnimatedProperties) fading.Add(page.Opacity); };
        opacity.AddValueChanged(page, record);
        try
        {
            Show(w, target);
            Assert.True(page.HasAnimatedProperties);
            // Recorded, not sampled: a held UI thread can end the fade between two polls.
            PumpUntil(() => fading.Any(v => v < 1) || !page.HasAnimatedProperties); // the clock applies its from value on its first tick
            Assert.Contains(fading, v => v < 1);
            Assert.Equal(1.0, page.ReadLocalValue(UIElement.OpacityProperty));
            Assert.True(page.IsHitTestVisible);
            PumpUntil(() => !page.HasAnimatedProperties);
            Assert.False(page.HasAnimatedProperties);
            Assert.Equal(1.0, page.Opacity);
        }
        finally
        {
            opacity.RemoveValueChanged(page, record);
        }
    });

    [Fact]
    public void MainWindowPageMotion_off_sets_final_state_at_once() => Run(false, w =>
    {
        foreach (var target in new[] { 1, 2, 3, 0 })
        {
            Show(w, target);
            var page = Page(w, target);
            Assert.False(page.HasAnimatedProperties);
            Assert.Equal(1.0, page.Opacity);
        }
    });

    [Fact]
    public void MainWindowPageMotion_first_start_and_same_page_have_no_effect() => Run(true, w =>
    {
        Assert.False(Page(w, 0).HasAnimatedProperties);
        Show(w, 0);
        Assert.False(Page(w, 0).HasAnimatedProperties);
        w.ShowSettings();
        var set = Page(w, 2);
        PumpUntil(() => !set.HasAnimatedProperties);
        w.ShowSettings();
        Assert.False(set.HasAnimatedProperties);
        Assert.Equal(1.0, set.Opacity);
    });

    [Fact]
    public void MainWindowPageMotion_hidden_window_has_no_effect() => Run(true, w =>
    {
        w.Hide();
        Show(w, 2);
        Assert.False(Page(w, 2).HasAnimatedProperties);
        Assert.Equal(1.0, Page(w, 2).Opacity);
    });
}
