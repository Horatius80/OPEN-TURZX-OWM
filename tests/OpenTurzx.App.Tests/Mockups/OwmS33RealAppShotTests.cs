// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S33 settings shots (derived from S26 pattern). S26 REAL app capture (v4): the actual MainWindow (Settings page, cs, 1140x800) with the real FansPopup opened by
// invoking Set.Fans.Open. No PrintWindow: the window root and the popup Child are both rendered through
// RenderTargetBitmap.Render(FrameworkElement); the popup Child is composited at its on-screen offset relative to the
// window (window.PointFromScreen(child.PointToScreen(0,0))). Six fake motherboard fan sensors feed the popup.
// No input emulation: Invoke pattern only, off-screen window (UiSession.ShowOffscreen).
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
// Targets are read from the same dir: s26-fans-role-{light,dark}-v2.png.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS33RealAppShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const int Gap = 24;
    private const int LabelBand = 36;

    [Fact]
    public void Render_S33_Real_Settings_Light_Cs() => Run(ThemeMode.Light, "s33-real-light-v2.png", false, "s33-compare-light-v2.png", "s33-real-light-v1.png");

    [Fact]
    public void Render_S33_Real_Settings_Dark_Cs() => Run(ThemeMode.Dark, "s33-real-dark-v2.png", false, null, null);

    [Fact]
    public void Render_S33_Real_Settings_Light_NoButtons_Cs() => Run(ThemeMode.Light, "s33-real-light-nobtn-v1.png", true, null, null);

    private static void Run(ThemeMode mode, string file, bool collapse, string? compareFile, string? beforeFile)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Set {EnvVar}.");
        Directory.CreateDirectory(dir!);
        var real = Capture(mode, collapse);
        Assert.True(CountLit(real) > 1000, "blank capture");
        Save(real, Path.Combine(dir!, file));
        if (compareFile is null) return;
        var before = new BitmapImage();
        before.BeginInit(); before.CacheOption = BitmapCacheOption.OnLoad; before.UriSource = new Uri(Path.Combine(dir!, "..", "s33", beforeFile!)); before.EndInit(); before.Freeze();
        int w = before.PixelWidth + Gap + real.PixelWidth, h = LabelBand + Math.Max(before.PixelHeight, real.PixelHeight);
        var tf = new Typeface("Segoe UI");
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawImage(before, new Rect(0, LabelBand, before.PixelWidth, before.PixelHeight));
            dc.DrawImage(real, new Rect(before.PixelWidth + Gap, LabelBand, real.PixelWidth, real.PixelHeight));
            dc.DrawText(new FormattedText("BEFORE (v1)", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 16, Brushes.Black, 1.0), new Point(8, 8));
            dc.DrawText(new FormattedText("NOW", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, 16, Brushes.Black, 1.0), new Point(before.PixelWidth + Gap + 8, 8));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        Save(rtb, Path.Combine(dir!, compareFile));
    }

    private static BitmapSource Capture(ThemeMode mode, bool collapse)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new FanSensors());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            if (collapse)
            {
                foreach (var id in new[] { "Set.General.Gallery", "Set.Update.Enabled" })
                    (Find(window, id) ?? throw new InvalidOperationException(id)).Visibility = Visibility.Collapsed;
            }
            window.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(window);
            rtb.Freeze();
            return (BitmapSource)rtb;
        });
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

    private static int CountLit(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var buf = new byte[conv.PixelWidth * 4 * conv.PixelHeight];
        conv.CopyPixels(buf, conv.PixelWidth * 4, 0);
        int lit = 0;
        for (int i = 0; i < buf.Length; i += 4) if ((buf[i] | buf[i + 1] | buf[i + 2]) != 0) lit++;
        return lit;
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private sealed class FanSensors : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }
}
