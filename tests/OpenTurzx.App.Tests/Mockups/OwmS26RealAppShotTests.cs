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

// S26 REAL app capture (v4): the actual MainWindow (Settings page, cs, 1140x800) with the real FansPopup opened by
// invoking Set.Fans.Open. No PrintWindow: the window root and the popup Child are both rendered through
// RenderTargetBitmap.Render(FrameworkElement); the popup Child is composited at its on-screen offset relative to the
// window (window.PointFromScreen(child.PointToScreen(0,0))). Six fake motherboard fan sensors feed the popup.
// No input emulation: Invoke pattern only, off-screen window (UiSession.ShowOffscreen).
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
// Targets are read from the same dir: s26-fans-role-{light,dark}-v2.png.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS26RealAppShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string Lang = "cs";
    private const int WinW = 1140;
    private const int WinH = 800;
    private const int Gap = 24;
    private const int LabelBand = 36;
    private const int ExpectedFanRows = 6;

    // Fake motherboard fan sensors: CPU Fan, CPU OPT, Pump, System Fan #1..#3 (6 entries -> 6 role rows in the popup).
    private static readonly string[] FanSensorKeys = { "cpu.fan", "fan.cpuopt", "fan.pump", "fan.case1", "fan.case2", "fan.case3" };

    [Fact]
    public void Render_S26_Real_App_Fans_Popup_Light_Cs_1140x800()
    {
        RenderTheme(ThemeMode.Light, "s26-real-light-v5.png", "s26-compare-light-v5.png", "s26-fans-role-light-v2.png");
    }

    [Fact]
    public void Render_S26_Real_App_Fans_Popup_Dark_Cs_1140x800()
    {
        RenderTheme(ThemeMode.Dark, "s26-real-dark-v5.png", "s26-compare-dark-v5.png", "s26-fans-role-dark-v2.png");
    }

    private static void RenderTheme(ThemeMode mode, string realFile, string compareFile, string targetFile)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory.");
        Directory.CreateDirectory(dir!);
        var targetPath = Path.Combine(dir!, targetFile);
        Assert.True(File.Exists(targetPath), $"Target shot missing: {targetPath}");

        var real = CaptureRealWindowWithPopup(mode, out var popupOpen, out var popupSize, out var rowCount);
        Assert.True(popupOpen, "Set.Fans.Open must set FansPopup.IsOpen = true.");
        Assert.True(popupSize.Width > 0 && popupSize.Height > 0, "FansPopup Child must have a rendered size.");
        Assert.Equal(ExpectedFanRows, rowCount);
        Assert.True(CountLitPixels(real) > 1000, "Captured main window is blank (RenderTargetBitmap returned no content).");

        var realPath = Path.Combine(dir!, realFile);
        SavePng(real, realPath);
        Assert.True(new FileInfo(realPath).Length > 0, "Real PNG must be written and non-empty.");

        var target = LoadPng(targetPath);
        var compare = SideBySide(target, real);
        var comparePath = Path.Combine(dir!, compareFile);
        SavePng(compare, comparePath);
        Assert.Equal(target.PixelWidth + Gap + real.PixelWidth, compare.PixelWidth);
        Assert.True(new FileInfo(comparePath).Length > 0, "Compare PNG must be written and non-empty.");
    }

    private static BitmapSource CaptureRealWindowWithPopup(ThemeMode mode, out bool popupOpen, out Size popupSize, out int rowCount)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = Lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new FanSensors());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = WinW, Height = WinH };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");

        var result = ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            UiNavigation.InvokeControl(ui, window, "Set.Fans.Open");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var popup = FindPopup(window);
            var open = popup is not null && popup.IsOpen;
            var child = popup?.Child as FrameworkElement;
            var rows = child is null ? 0 : CountFanRows(child);
            var mainBmp = Render(window);
            if (child is null || !open)
            {
                return (Bmp: (BitmapSource)mainBmp, Open: open, Size: Size.Empty, Rows: rows);
            }

            child.UpdateLayout();
            var childBmp = Render(child);
            // Popup is Placement=Relative to FansBtn (XAML); OnFansOpen sets the offsets. Origin in window DIPs = button origin + offsets.
            // PointToScreen on the popup child is logged for comparison only (it is not reliable for an off-screen popup root).
            var btn = FindById(window, "Set.Fans.Open") ?? throw new InvalidOperationException("Set.Fans.Open not found");
            var btnOrigin = btn.TransformToAncestor(window).Transform(new Point(0, 0));
            var origin = new Point(btnOrigin.X + popup!.HorizontalOffset, btnOrigin.Y + popup.VerticalOffset);
            var screenOrigin = window.PointFromScreen(child.PointToScreen(new Point(0, 0)));
            Console.WriteLine($"[S26 v4] popup origin via offsets=({origin.X},{origin.Y}) via PointToScreen=({screenOrigin.X},{screenOrigin.Y})");
            var composed = Compose(mainBmp, childBmp, origin.X, origin.Y);
            return (Bmp: composed, Open: open, Size: new Size(child.ActualWidth, child.ActualHeight), Rows: rows);
        });

        popupOpen = result.Open;
        popupSize = result.Size;
        rowCount = result.Rows;
        return result.Bmp;
    }

    private static int CountFanRows(DependencyObject root)
    {
        int n = 0;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (c is ComboBox cb && (AutomationProperties.GetAutomationId(cb) ?? "").StartsWith("Set.Fans.Role.", StringComparison.Ordinal)) n++;
            n += CountFanRows(c);
        }
        return n;
    }

    private static FrameworkElement? FindById(DependencyObject root, string automationId)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == automationId) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var f = FindById(c, automationId);
            if (f is not null) return f;
        }
        return null;
    }

    private static Popup? FindPopup(DependencyObject root)
    {
        if (root is Popup p && p.Name == "FansPopup") return p;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var f = FindPopup(c);
            if (f is not null) return f;
        }
        return null;
    }

    private static RenderTargetBitmap Render(FrameworkElement el)
    {
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        rtb.Freeze();
        return rtb;
    }

    private static BitmapSource Compose(BitmapSource main, BitmapSource overlay, double x, double y)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(main, new Rect(0, 0, main.PixelWidth, main.PixelHeight));
            dc.DrawImage(overlay, new Rect(x, y, overlay.PixelWidth, overlay.PixelHeight));
        }
        return RenderVisual(dv, main.PixelWidth, main.PixelHeight);
    }

    private static BitmapSource SideBySide(BitmapSource target, BitmapSource real)
    {
        int w = target.PixelWidth + Gap + real.PixelWidth;
        int h = LabelBand + Math.Max(target.PixelHeight, real.PixelHeight);
        var typeface = new Typeface("Segoe UI");
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawImage(target, new Rect(0, LabelBand, target.PixelWidth, target.PixelHeight));
            dc.DrawImage(real, new Rect(target.PixelWidth + Gap, LabelBand, real.PixelWidth, real.PixelHeight));
            dc.DrawText(new FormattedText("TARGET", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 16, Brushes.Black, 1.0), new Point(8, 8));
            dc.DrawText(new FormattedText("REAL", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, 16, Brushes.Black, 1.0), new Point(target.PixelWidth + Gap + 8, 8));
        }
        return RenderVisual(dv, w, h);
    }

    private static BitmapSource RenderVisual(Visual v, int w, int h)
    {
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(v);
        rtb.Freeze();
        return rtb;
    }

    private static BitmapSource LoadPng(string path)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.UriSource = new Uri(path);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    private static int CountLitPixels(BitmapSource src)
    {
        var conv = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int stride = conv.PixelWidth * 4;
        var buf = new byte[stride * conv.PixelHeight];
        conv.CopyPixels(buf, stride, 0);
        int lit = 0;
        for (int i = 0; i < buf.Length; i += 4)
        {
            if ((buf[i] | buf[i + 1] | buf[i + 2]) != 0) lit++;
        }
        return lit;
    }

    private static void SavePng(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private sealed class FanSensors : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => FanSensorKeys;
    }
}
