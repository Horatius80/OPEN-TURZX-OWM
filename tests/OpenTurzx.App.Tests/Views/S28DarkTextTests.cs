// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S28 dark palette, text ink (docs/specs/S28-dark-palette.md line 9: "Text everywhere D6D6D6 soft grey. Never pure white").
// Dark body text currently ships as F2F4F8 (Themes/Dark.xaml S18.Br.FF000000). RED until dark text ink = D6D6D6.
// Rail items are excluded (white on the blue rail stays). Off-screen, non-activating window; no UIA focus, no input.
[Collection("Views")]
public class S28DarkTextTests
{
    private const long Mb = 1024 * 1024;
    private const string DeviceId = "dev-1";
    private const string PageDevice = "Device";
    private const string PageSub = "Sub";
    private const string PageSettings = "Settings";
    private static readonly Color InkTarget = Color.FromRgb(0xD6, 0xD6, 0xD6);

    [Theory]
    [InlineData(PageSettings, "label", "Sitove rozhrani")]
    [InlineData(PageSettings, "checkbox", "Set.General.Autostart")]
    [InlineData(PageDevice, "label", "Motivy")]
    [InlineData(PageSettings, "combo", "Set.Sensors.Gpu")]
    [InlineData(PageSub, "label", "Rezim startu")]
    public void S28_Dark_TextInk_IsSoftGrey_D6D6D6(string page, string kind, string key)
    {
        var raw = GrabText(ThemeMode.Dark, page, kind, key);
        var ink = BrightestInk(raw);
        Assert.True(NearColor(ink, InkTarget, 8),
            $"{kind} '{key}' on {page} page: brightest ink rendered {Hex(ink)}, expected D6D6D6 +-8 (box {raw.W}x{raw.H}).");
    }

    [Fact]
    public void S28_Light_SettingsLabel_KeepsDarkInkOnLightSurface()
    {
        var raw = GrabText(ThemeMode.Light, PageSettings, "label", "Sitove rozhrani");
        var (darkest, brightest) = InkRange(raw);
        Assert.True(darkest < 0.2,
            $"light label darkest ink luminance {darkest:F3}, expected dark ink (< 0.2) on light surface.");
        Assert.True(brightest > 0.5,
            $"light label surface luminance {brightest:F3}, expected light surface (> 0.5).");
    }

    // ---- capture: whole window to a memory buffer, cropped to the element box (element-only RTB renders transparent) ----

    private sealed record Raw(byte[] Px, int W, int H);

    private static Raw GrabText(ThemeMode mode, string page, string kind, string key)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, page);
        return ui.Invoke(() =>
        {
            var el = Locate(win, kind, key);
            Assert.NotNull(el); // element must be found before any pixel is read
            var target = el!;
            if (target is ComboBox combo)
            {
                // Closed combo must show a selected value, otherwise the box holds only the face colour.
                if (combo.Items.Count == 0 && combo.ItemsSource is null) combo.Items.Add("GPU Core");
                if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
            }
            target.UpdateLayout();
            target.BringIntoView();
            Pump(win);
            int ww = (int)Math.Ceiling(win.ActualWidth), wh = (int)Math.Ceiling(win.ActualHeight);
            var full = new RenderTargetBitmap(ww, wh, 96, 96, PixelFormats.Pbgra32);
            full.Render(win);
            var all = new byte[ww * wh * 4];
            full.CopyPixels(all, ww * 4, 0);
            var box = target.TransformToAncestor(win).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight));
            // Skip the checkbox tick box (left) and the combo arrow zone (right) so only caption/value ink is measured.
            int left = kind == "checkbox" ? 22 : 0;
            int right = target is ComboBox ? 24 : 0;
            int x0 = Math.Max(0, (int)Math.Floor(box.X)) + left;
            int y0 = Math.Max(0, (int)Math.Floor(box.Y));
            int x1 = Math.Min(ww, (int)Math.Ceiling(box.Right)) - right;
            int y1 = Math.Min(wh, (int)Math.Ceiling(box.Bottom));
            int w = x1 - x0, h = y1 - y0;
            Assert.True(w > 0 && h > 0, $"{kind} '{key}' rendered crop {w}x{h}, expected non-empty.");
            var px = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(all, ((y0 + y) * ww + x0) * 4, px, y * w * 4, w * 4);
            return new Raw(px, w, h);
        });
    }

    private static FrameworkElement? Locate(Window win, string kind, string key)
    {
        var all = Walk(win).ToList();
        if (kind == "combo")
            return all.OfType<ComboBox>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == key);
        if (kind == "checkbox")
            return all.OfType<CheckBox>().FirstOrDefault(c => c.IsVisible && AutomationProperties.GetAutomationId(c) == key);
        var text = all.OfType<TextBlock>().FirstOrDefault(t => t.IsVisible && Fold(t.Text) == Fold(key));
        if (text is not null) return text;
        return all.OfType<ContentControl>().FirstOrDefault(c => c.IsVisible && c.Content is string s && Fold(s) == Fold(key));
    }

    // ---- analysis ----

    private static Color BrightestInk(Raw r)
    {
        Color best = Pixel(r, 0, 0);
        int bestSum = -1;
        for (int y = 0; y < r.H; y++)
            for (int x = 0; x < r.W; x++)
            {
                var c = Pixel(r, x, y);
                int sum = c.R + c.G + c.B;
                if (sum > bestSum) { bestSum = sum; best = c; }
            }
        return best;
    }

    private static (double Darkest, double Brightest) InkRange(Raw r)
    {
        double lo = double.MaxValue, hi = double.MinValue;
        for (int y = 0; y < r.H; y++)
            for (int x = 0; x < r.W; x++)
            {
                double l = Lum(Pixel(r, x, y));
                lo = Math.Min(lo, l);
                hi = Math.Max(hi, l);
            }
        return (lo, hi);
    }

    private static Color Pixel(Raw r, int x, int y)
    {
        int o = (y * r.W + x) * 4;
        // Pbgra32 byte order: B, G, R, A (window is opaque).
        return Color.FromRgb(r.Px[o + 2], r.Px[o + 1], r.Px[o]);
    }

    private static bool NearColor(Color c, Color target, int tol) =>
        Math.Abs(c.R - target.R) <= tol && Math.Abs(c.G - target.G) <= tol && Math.Abs(c.B - target.B) <= tol;

    private static double Lum(Color c)
    {
        static double Lin(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // Diacritic-insensitive match so "Sitove rozhrani" finds "Síťové rozhraní" and "Rezim startu" finds "Režim startu".
    private static string Fold(string? s) =>
        new string((s ?? string.Empty).Normalize(NormalizationForm.FormD)
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray())
            .Trim().ToLowerInvariant();

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        yield return d;
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    private static Window Build(UiSession ui, ThemeMode mode, string page)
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
        if (page == PageSettings)
        {
            UiNavigation.InvokeControl(ui, win, "Nav.Settings");
            ui.Invoke(() => { Pump(win); return true; });
            return win;
        }
        UiNavigation.InvokeControl(ui, win, "Nav.Device");
        ui.Invoke(() => { list.Select(0); Pump(win); return true; });
        if (page == PageSub)
        {
            UiNavigation.InvokeControl(ui, win, "DevDetail.Btn.Device");
            ui.Invoke(() => { Pump(win); return true; });
        }
        return win;
    }
}
