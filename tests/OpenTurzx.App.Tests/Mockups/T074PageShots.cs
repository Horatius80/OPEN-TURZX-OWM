// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// T074 step 2: new-app page captures for the old|new sheet. On demand: tools\test.ps1 -Screenshots (env OPENTURZX_SCREENSHOT_DIR).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class T074PageShots
{
    [Fact] public void Settings_Dark() => MainPage(ThemeMode.Dark, "Nav.Settings", "settings");
    [Fact] public void Settings_Light() => MainPage(ThemeMode.Light, "Nav.Settings", "settings");
    [Fact] public void Device_Dark() => MainPage(ThemeMode.Dark, "Nav.Device", "device");
    [Fact] public void Device_Light() => MainPage(ThemeMode.Light, "Nav.Device", "device");
    [Fact] public void SysInfo_Dark() => MainPage(ThemeMode.Dark, "Nav.SysInfo", "sysinfo");
    [Fact] public void SysInfo_Light() => MainPage(ThemeMode.Light, "Nav.SysInfo", "sysinfo");
    [Fact] public void Weather_Dark() => Weather(ThemeMode.Dark);
    [Fact] public void Weather_Light() => Weather(ThemeMode.Light);
    [Fact] public void Editor_Dark() => Editor(ThemeMode.Dark);
    [Fact] public void Editor_Light() => Editor(ThemeMode.Light);

    private static string Dir()
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir), "Set OPENTURZX_SCREENSHOT_DIR.");
        Directory.CreateDirectory(dir!);
        return dir!;
    }

    private static void Save(UiSession ui, Window win, string page, ThemeMode mode)
    {
        var bmp = ui.Invoke(() =>
        {
            win.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(win.ActualWidth), (int)Math.Ceiling(win.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(win);
            rtb.Freeze();
            return (BitmapSource)rtb;
        });
        var path = Path.Combine(Dir(), $"T074-new-{page}-{(mode == ThemeMode.Dark ? "dark" : "light")}.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(new FileInfo(path).Length > 0, path);
    }

    private static void MainPage(ThemeMode mode, string nav, string page)
    {
        Dir();
        using var ui = new UiSession();
        var win = T072InfoLayoutTests.Open(ui, mode, src: new SeedSource());
        UiNavigation.InvokeControl(ui, win, nav);
        ui.Invoke(() => T072InfoLayoutTests.Settle(win));
        Save(ui, win, page, mode);
    }

    private static LocalizationService Loc()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json")))
                return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d.FullName, "lang"), Setting = "cs" });
        throw new InvalidOperationException("lang dir not found");
    }

    private static void Weather(ThemeMode mode)
    {
        Dir();
        using var ui = new UiSession();
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var loc = Loc();
        var win = ui.ShowOffscreen(() =>
        {
            var w = new WeatherWindow(vm, loc);
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        ui.Invoke(() => T072InfoLayoutTests.Settle(win));
        Save(ui, win, "weather", mode);
    }

    private static void Editor(ThemeMode mode)
    {
        Dir();
        using var ui = new UiSession();
        var win = ui.ShowOffscreen(() =>
        {
            var doc = new EditorDocument(new OpenThemeDocument { Name = "Sample", Canvas = new OpenCanvas { Width = 480, Height = 320 } }, new Clock());
            var list = new List<OpenElement>();
            var y = 20;
            foreach (var kind in new[] { "label", "ring", "bar" })
            {
                var el = ElementFactory.Create(doc, kind)!;
                el.Y = y; y += 100;
                if (el is OpenRingElement r) r.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
                if (el is OpenBarElement b) b.Binding = new OpenBinding { Key = "CPULOAD", Sub = "", Max = 100 };
                if (el is OpenLabelElement l) l.Text = "CPU";
                list.Add(el);
            }
            doc.Model.Elements = list;
            doc.Selection.SelectOnly(list[1].Id);
            var w = new EditorWindow(doc, "Sample") { Width = 1440, Height = 900 };
            ThemeManager.Apply(mode, w.Resources);
            return (Window)w;
        });
        ui.Invoke(() => T072InfoLayoutTests.Settle(win));
        Save(ui, win, "editor", mode);
    }

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }
}
