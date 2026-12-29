// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// RED (S28 dark palette A, Device main page): the theme preview neighbour boxes are still light (E6E8EC)
// and the page is not 202020. Rendered pixels from a RenderTargetBitmap of the off-screen MainWindow
// (UiSession, ShowActivated=false, Left/Top=-32000). Same seeded 88inch setup as OwmStep5DeviceLightDarkShotTests.
[Collection("Views")]
public class DeviceDarkPreviewS28Tests
{
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;

    [Fact]
    public void S28_Dark_DevicePreview_NeighbourBoxesAreDark()
    {
        using var ui = new UiSession();
        var sc = Build(ui, ThemeMode.Dark);
        // Thumbnail boxes sit left/right of the preview centre row (8 % / 92 % of the preview width).
        var left = ui.Invoke(() => PixelAt(sc.Root, new Point(sc.Preview.X + 0.08 * sc.Preview.Width, sc.Preview.Y + 0.5 * sc.Preview.Height)));
        var right = ui.Invoke(() => PixelAt(sc.Root, new Point(sc.Preview.X + 0.92 * sc.Preview.Width, sc.Preview.Y + 0.5 * sc.Preview.Height)));
        Assert.True(Luminance(left) < 0.2,
            $"left preview neighbour box rendered {Hex(left)} luminance {Luminance(left):F3}, expected < 0.2 (S28 dark box 3C3C3C/4A4A4A, not E6E8EC).");
        Assert.True(Luminance(right) < 0.2,
            $"right preview neighbour box rendered {Hex(right)} luminance {Luminance(right):F3}, expected < 0.2 (S28 dark box 3C3C3C/4A4A4A, not E6E8EC).");
    }

    [Fact]
    public void S28_Dark_DevicePage_Background_Is202020()
    {
        using var ui = new UiSession();
        var sc = Build(ui, ThemeMode.Dark);
        var p = ui.Invoke(() => PixelAt(sc.Root, new Point(sc.Root.ActualWidth - 3, sc.Root.ActualHeight - 3)));
        Assert.True(p.A == 0xFF, $"page sample alpha {p.A}, expected opaque.");
        Assert.True(Math.Abs(p.R - 0x20) <= 3 && Math.Abs(p.G - 0x20) <= 3 && Math.Abs(p.B - 0x20) <= 3,
            $"device page rendered {Hex(p)}, expected #202020 +-3 per channel (S28 page background).");
    }

    // RED (S28 caption): the dark window caption-button area (top-right of the 1140x800 window) is still 1F2229 (Tok.Caption.Bg, Dark.xaml:45);
    // S28 page chrome must be 202020.
    [Fact]
    public void S28_Dark_CaptionButtonArea_Is202020()
    {
        using var ui = new UiSession();
        var sc = Build(ui, ThemeMode.Dark);
        var p = ui.Invoke(() => PixelAt(sc.Root, new Point(1080, 20)));
        Assert.True(p.A == 0xFF, $"caption sample alpha {p.A}, expected opaque.");
        Assert.True(Math.Abs(p.R - 0x20) <= 3 && Math.Abs(p.G - 0x20) <= 3 && Math.Abs(p.B - 0x20) <= 3,
            $"caption button area rendered {Hex(p)}, expected #202020 +-3 per channel (S28 caption; source Tok.Caption.Bg in Themes/Dark.xaml:45).");
    }

    // ---- helpers ----

    private sealed record Scene(Window Win, FrameworkElement Root, Rect Preview);

    private static Scene Build(UiSession ui, ThemeMode mode)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var storage = new DeviceStorage((long)(66.43 * Mb), (long)(29.72 * Mb), 0, 0, "chs_88inch.dev1_rom1.90");
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0, storage) });
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, "1.2_ENGv309", Array.Empty<ScheduleRowDto>()));
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.Device");
        ui.Invoke(() => { list.Select(0); Pump(win); return true; });
        return ui.Invoke(() =>
        {
            Pump(win);
            var root = (FrameworkElement)win.Content;
            var pv = Walk(win).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "DevDetail.Preview");
            var preview = pv.TransformToAncestor(root).TransformBounds(new Rect(0, 0, pv.ActualWidth, pv.ActualHeight));
            return new Scene(win, root, preview);
        });
    }

    private static Color PixelAt(FrameworkElement root, Point p)
    {
        int w = (int)Math.Ceiling(root.ActualWidth);
        int h = (int)Math.Ceiling(root.ActualHeight);
        int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y);
        if (x < 0 || y < 0 || x >= w || y >= h)
            throw new InvalidOperationException($"sample ({x},{y}) outside {w}x{h}");
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        // Pbgra32 byte order: B, G, R, A.
        return Color.FromArgb(px[3], px[2], px[1], px[0]);
    }

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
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

    private static double Luminance(Color c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static string Hex(Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
}
