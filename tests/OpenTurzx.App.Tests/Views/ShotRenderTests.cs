// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.ViewModels;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T703: renders one page in one theme to SHOT_OUT (driven by tools\Shot.ps1). Without SHOT_OUT it is a documented no-op.
[Collection("Views")]
[Trait("Category", "Shot")]
public class ShotRenderTests
{
    [Fact]
    public void Render_Page_To_Png()
    {
        var path = ReadEnv("SHOT_OUT");
        if (string.IsNullOrWhiteSpace(path))
        {
            Assert.True(true, "SHOT_OUT unset - explicit no-op");
            return;
        }

        var theme = ReadEnv("SHOT_THEME");
        if (theme is not ("dark" or "light")) Assert.Fail($"SHOT_THEME must be dark or light, got '{theme}'.");
        using var ui = new UiSession();
        var lang = ReadEnv("SHOT_LANG");
        if (string.IsNullOrWhiteSpace(lang)) lang = "cs";
        var win = Build(ui, ReadEnv("SHOT_PAGE"), theme == "dark" ? ThemeMode.Dark : ThemeMode.Light, lang);
        ui.Invoke(() => { SavePng(win, path); return true; });
        Assert.True(new FileInfo(path).Length > 0, path);
    }

    private static string ReadEnv(string name) => Environment.GetEnvironmentVariable(name) ?? "";

    private static Window Build(UiSession ui, string page, ThemeMode mode, string lang = "cs")
    {
        if (page is "Info" or "Settings" or "SysInfo")
        {
            var main = T072InfoLayoutTests.Open(ui, mode, src: new SeedSource(), lang: lang);
            UiNavigation.InvokeControl(ui, main, "Nav." + page);
            ui.Invoke(() => T072InfoLayoutTests.Settle(main));
            return main;
        }

        if (page is not ("Device" or "Editor" or "Weather"))
            Assert.Fail($"Unknown SHOT_PAGE '{page}'. Supported: Info, Device, Settings, SysInfo, Editor, Weather.");

        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        var dialogs = new FakeDialogService();
        DeviceListViewModel? list = null;
        Func<Window> factory;
        if (page == "Weather")
        {
            var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
            factory = () => new WeatherWindow(vm, loc);
        }
        else if (page == "Editor")
        {
            factory = () =>
            {
                var doc = new EditorDocument(new OpenThemeDocument { Name = "Sample", Canvas = new OpenCanvas { Width = 480, Height = 320 } }, new Clock());
                var elements = new List<OpenElement>();
                var y = 20;
                foreach (var kind in new[] { "label", "ring", "bar" })
                {
                    var el = ElementFactory.Create(doc, kind)!;
                    el.Y = y; y += 100;
                    if (el is OpenRingElement r) r.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
                    if (el is OpenBarElement b) b.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
                    if (el is OpenLabelElement l) l.Text = "CPU";
                    elements.Add(el);
                }
                doc.Model.Elements = elements;
                doc.Selection.SelectOnly(elements[1].Id);
                return new EditorWindow(doc, "Sample") { Width = 1440, Height = 900 };
            };
        }
        else
        {
            InfoLoc.Shared = loc;
            var store = new FakeDeviceSettingsStore();
            store.Seed("dev-1", new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>(), HideData: false));
            var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) });
            list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
            var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(new[]
            {
                "1.2_ENGv309", "2.AMD", "3.aorus", "4.APEX", "5.AresGif1", "6.2_ENGv309", "7.AresVid1", "8.Assassin's Creed",
            }), dialogs);
            var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
            var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
            factory = () => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
        }

        var window = ui.ShowOffscreen(() =>
        {
            var w = factory();
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        if (list is not null)
        {
            UiNavigation.InvokeControl(ui, window, "Nav.Device");
            ui.Invoke(() => { list.Select(0); return true; });
        }

        ui.Invoke(() => T072InfoLayoutTests.Settle(window));
        return window;
    }

    private static void SavePng(Window win, string path)
    {
        if (win.ActualWidth <= 0 || win.ActualHeight <= 0) T072InfoLayoutTests.Settle(win);
        if (win.ActualWidth <= 0 || win.ActualHeight <= 0) Assert.Fail("Window has zero size after layout.");
        win.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(win.ActualWidth), (int)Math.Ceiling(win.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(win);
        rtb.Freeze();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }
}
