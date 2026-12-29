// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// Faze3C step 1 mockups (T036). On demand: OPENTURZX_SCREENSHOT_DIR=<dir>. Scratch harness, not product code.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public partial class Faze3CShotTests
{
    private static string Dir()
    {
        var d = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(d));
        Directory.CreateDirectory(d!);
        return d!;
    }

    private static LocalizationService Loc()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        return loc;
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var f = Find(c, id);
            if (f is not null) return f;
        }
        return null;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in All<T>(c)) yield return x;
    }

    private static void Save(Window w, string file, string caption, bool before)
    {
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(w);
        SavePng(rtb, file, caption, before);
    }

    private static void SavePng(BitmapSource src, string file, string caption, bool before)
    {
        var ft = new FormattedText(caption, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 14, Brushes.White, 1.0);
        double w = Math.Max(src.PixelWidth, ft.Width + 24), strip = 30;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x30, 0x30, 0x30)), null, new Rect(0, 0, w, strip + src.PixelHeight));
            dc.DrawRectangle(new SolidColorBrush(before ? Color.FromRgb(0x9A, 0x5B, 0x00) : Color.FromRgb(0x1B, 0x6E, 0x2E)), null, new Rect(0, 0, w, strip));
            dc.DrawText(ft, new Point(12, (strip - ft.Height) / 2));
            dc.DrawImage(src, new Rect(0, strip, src.PixelWidth, src.PixelHeight));
        }
        var rtb = new RenderTargetBitmap((int)w, (int)(strip + src.PixelHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(Dir(), file));
        enc.Save(fs);
    }

    private static Window Settings(UiSession ui, LocalizationService loc)
    {
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new Fans());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return window;
    }

    [Fact]
    public void Item1_Language()
    {
        using var ui = new UiSession();
        var loc = Loc();
        var wx = ui.ShowOffscreen(() =>
        {
            var w = new OpenTurzx.App.Views.WeatherWindow(new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()), loc);
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            return w;
        });
        ui.Invoke(() => { Save(wx, "1-before-weather.png", "BEFORE (REAL) - Weather window: app Language combo + weather-data Language combo", true); return 0; });
        ui.Invoke(() =>
        {
            ((FrameworkElement)Find(wx, "Set.General.Language")!.Parent).Visibility = Visibility.Collapsed;
            Save(wx, "1-after-weather.png", "AFTER (TARGET) - Weather window: app Language combo removed (weather-data language stays)", false);
            return 0;
        });
        var win = Settings(ui, loc);
        ui.Invoke(() => { Save(win, "1-before-settings.png", "BEFORE (REAL) - Settings page: no Language combo, only 'Language & Weather' button", true); return 0; });
        foreach (var opt in new[] { "A", "B" })
        {
            ui.Invoke(() =>
            {
                var btn = (Button)Find(win, "Set.General.LangWeather")!;
                var canvas = (Canvas)btn.Parent;
                var combo = new ComboBox { Style = (Style)btn.FindResource("S20.Combo"), Height = 27 };
                foreach (var n in new[] { "Auto", "Cestina", "Deutsch", "English", "Francais" }) combo.Items.Add(n);
                combo.SelectedIndex = 3;
                Canvas.SetTop(combo, 271);
                if (opt == "A") { btn.Width = 180; Canvas.SetLeft(combo, 693); combo.Width = 179; }
                else { btn.Visibility = Visibility.Collapsed; Canvas.SetLeft(combo, 497); combo.Width = 372; }
                canvas.Children.Add(combo);
                Save(win, $"1-after-settings-{opt}.png", opt == "A"
                    ? "AFTER (TARGET) option A - Settings: Language combo beside the 'Language & Weather' button (same row)"
                    : "AFTER (TARGET) option B - Settings: Language combo replaces the button row (Weather opens via 'Search')", false);
                canvas.Children.Remove(combo); btn.Visibility = Visibility.Visible; btn.Width = 372;
                return 0;
            });
        }
    }

    private sealed class Fans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => new[] { "cpu.fan" };
    }
}
