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
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S28 dark palette, combo drop-downs (user 2026-11-19: "also check combo dropdowns in dark mode").
// Each combo is opened programmatically (ComboBox.IsDropDownOpen = true on the UI thread; no UIA Expand, no focus,
// no activation). The popup Child is rendered via RenderTargetBitmap from the off-screen, non-activating window
// (UiSession.ShowOffscreen). Spec docs/specs/S28-dark-palette.md: popup bg 2B2B2B, border 5A5A5A, item text ink >= 4.5:1.
// Screenshots: set OPENTURZX_SCREENSHOT_DIR=<absolute dir> to save each popup PNG and sheet.png (same convention as the shot tests).
[Collection("Views")]
public class ComboDropDownDarkS28Tests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;
    private const string PageDevice = "Device";
    private const string PageSub = "Sub";
    private const string PageSettings = "Settings";

    private static readonly (string Page, string Id)[] DarkTargets =
    {
        (PageDevice, "DevDetail.Theme.Active"),   // Motivy: thumbnail popup, bg only
        (PageSub, "DevSub.StartMode"),            // Rezim startu
        (PageSub, "DevSub.SleepMinutes"),         // Spanek
        (PageSub, "DevSub.Folder.Combo"),         // folder combo
        (PageSettings, "Set.Sensors.Netcard"),    // sensor combo (representative)
        (PageSettings, "Set.Sensors.Gpu"),        // sensor combo (GPU)
        (PageSettings, "Set.Weather.CityList"),   // city combo
    };

    private static readonly Color PopupBg = Color.FromRgb(0x2B, 0x2B, 0x2B);
    private static readonly Color HoverTok = Color.FromRgb(0x38, 0x38, 0x38);
    private static readonly Color SelectedTok = Color.FromRgb(0x1A, 0x50, 0x91);

    [Theory]
    [InlineData(PageDevice, "DevDetail.Theme.Active")]
    [InlineData(PageSub, "DevSub.StartMode")]
    [InlineData(PageSub, "DevSub.SleepMinutes")]
    [InlineData(PageSub, "DevSub.Folder.Combo")]
    [InlineData(PageSettings, "Set.Sensors.Netcard")]
    [InlineData(PageSettings, "Set.Sensors.Gpu")]
    [InlineData(PageSettings, "Set.Weather.CityList")]
    public void S28_Dark_ComboPopup_MatchesPalette(string page, string id)
    {
        var raw = Grab(ThemeMode.Dark, page, id);
        if (id == "Set.Weather.CityList")
            Assert.Equal(2, raw.Items);
        var st = Analyze(raw);
        Save(raw, "dark", id);
        // Bg is sampled off the highlighted/selected row when a free pixel exists; otherwise the highlighted row IS the bg.
        if (st.Spare)
            Assert.True(NearColor(st.Bg, PopupBg, 3),
                $"{id} popup bg rendered {Hex(st.Bg)}, expected 2B2B2B +-3 (sampled off highlighted row; popup {raw.W}x{raw.H}, items {raw.Items}).");
        else
            Assert.True(NearColor(st.Bg, HoverTok, 3) || NearColor(st.Bg, SelectedTok, 3),
                $"{id} popup has no free pixel; highlighted row rendered {Hex(st.Bg)}, expected hover 383838 or selected 1A5091 +-3 (items {raw.Items}).");
        Assert.True(NearBorder(st.Edge) || NearColor(st.Edge, st.Bg, 3),
            $"{id} popup edge rendered {Hex(st.Edge)}, expected border 5A5A5A +-6 or no border (bg {Hex(st.Bg)}).");
        Assert.True(st.InkRatio >= 4.5,
            $"{id} item text ink {Hex(st.Ink)} on {Hex(st.Bg)} contrast {st.InkRatio:F2}, expected >= 4.5 (items {raw.Items}, spare {st.Spare}).");
    }

    [Fact]
    [Trait("Category", "Screenshots")]
    public void S28_Dark_ComboSheet_TilesEveryDropDown()
    {
        var raws = DarkTargets.Select(t => Grab(ThemeMode.Dark, t.Page, t.Id)).ToList();
        Assert.Equal(DarkTargets.Length, raws.Count);
        Assert.All(raws, r => Assert.True(r.W > 0 && r.H > 0, $"empty popup render {r.W}x{r.H}."));
        var dir = Environment.GetEnvironmentVariable(EnvVar) ?? string.Empty;
        // xUnit 2 has no dynamic skip: an unset dir fails loudly instead of passing silently.
        Assert.False(string.IsNullOrWhiteSpace(dir), $"{EnvVar} unset: sheet.png not written. Set it to an absolute directory.");
        Directory.CreateDirectory(dir);
        var png = Sheet(raws);
        var path = Path.Combine(dir, "sheet.png");
        File.WriteAllBytes(path, png);
        Assert.True(new FileInfo(path).Length > 0, $"sheet not written to {path}.");
    }

    // ---- S28 control faces: closed combo face + TextBox interior (spec: control surface 2B2B2B +-3) ----

    private static readonly Color ControlSurface = Color.FromRgb(0x2B, 0x2B, 0x2B);

    [Theory]
    [InlineData(PageDevice, "DevDetail.Theme.Active")]
    [InlineData(PageSub, "DevSub.StartMode")]
    [InlineData(PageSub, "DevSub.SleepMinutes")]
    [InlineData(PageSub, "DevSub.Folder.Combo")]
    [InlineData(PageSettings, "Set.Sensors.Netcard")]
    [InlineData(PageSettings, "Set.Sensors.Gpu")]
    [InlineData(PageSettings, "Set.Weather.CityList")]
    public void S28_Dark_ClosedComboFace_IsControlSurface(string page, string id)
    {
        var raw = GrabFace(ThemeMode.Dark, page, id);
        // Sample the face interior, excluding the 3-px border and the right-hand arrow zone (24 px).
        var face = FaceMode(raw, 3, 3, raw.W - 24, raw.H - 3);
        Assert.True(NearColor(face, ControlSurface, 3),
            $"{id} closed combo face rendered {Hex(face)}, expected control surface 2B2B2B +-3 (source: S18.ComboFace in Themes/Dark.xaml = 262A33).");
    }

    [Theory]
    [InlineData(PageSettings, "Set.Model.Cpu")]
    [InlineData(PageSettings, "Set.Model.Gpu")]
    [InlineData(PageSettings, "Set.Model.Ram")]
    [InlineData(PageSettings, "Set.Weather.CityInput")]
    [InlineData(PageSettings, "Set.General.AutostartDelay")]
    public void S28_Dark_TextBoxInterior_IsControlSurface(string page, string id)
    {
        var raw = GrabFace(ThemeMode.Dark, page, id);
        // Sample the interior with a 3-px inset so the border is excluded; text pixels are a minority of the mode.
        var surface = FaceMode(raw, 3, 3, raw.W - 3, raw.H - 3);
        Assert.True(NearColor(surface, ControlSurface, 3),
            $"{id} TextBox interior rendered {Hex(surface)}, expected control surface 2B2B2B +-3 (blue-tinted 262A33 in dark = palette miss).");
    }

    [Fact]
    public void S28_Light_ClosedComboFace_KeepsLightSurface()
    {
        var raw = GrabFace(ThemeMode.Light, PageSub, "DevSub.StartMode");
        var face = FaceMode(raw, 3, 3, raw.W - 24, raw.H - 3);
        Assert.True(Lum(face) > 0.85,
            $"light closed combo face rendered {Hex(face)}, expected a light surface (luminance > 0.85; S18.ComboFace light = F2F2F2..FFFFFF).");
    }

    [Fact]
    public void S28_Light_TextBoxInterior_KeepsLightSurface()
    {
        var raw = GrabFace(ThemeMode.Light, PageSettings, "Set.Model.Cpu");
        var surface = FaceMode(raw, 3, 3, raw.W - 3, raw.H - 3);
        Assert.True(Lum(surface) > 0.85,
            $"light TextBox interior rendered {Hex(surface)}, expected a light surface (luminance > 0.85).");
    }

    private static Raw GrabFace(ThemeMode mode, string page, string id)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, page);
        return ui.Invoke(() =>
        {
            var el = Walk(win).OfType<FrameworkElement>()
                .FirstOrDefault(e => (e is ComboBox || e is TextBox) && AutomationProperties.GetAutomationId(e) == id);
            Assert.NotNull(el); // element must be found before any pixel is read
            el!.UpdateLayout();
            el.BringIntoView();
            Pump(win);
            // Render the whole window into a memory buffer, then crop to the element bounds (element-only RTB came out transparent).
            win.UpdateLayout();
            int ww = (int)Math.Ceiling(win.ActualWidth), wh = (int)Math.Ceiling(win.ActualHeight);
            var full = new RenderTargetBitmap(ww, wh, 96, 96, PixelFormats.Pbgra32);
            full.Render(win);
            var all = new byte[ww * wh * 4];
            full.CopyPixels(all, ww * 4, 0);
            var box = el.TransformToAncestor(win).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            int x0 = Math.Max(0, (int)Math.Floor(box.X)), y0 = Math.Max(0, (int)Math.Floor(box.Y));
            int w = Math.Min(ww, (int)Math.Ceiling(box.Right)) - x0, h = Math.Min(wh, (int)Math.Ceiling(box.Bottom)) - y0;
            Assert.True(w > 0 && h > 0, $"{id} rendered size {w}x{h}, expected non-empty.");
            var px = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(all, ((y0 + y) * ww + x0) * 4, px, y * w * 4, w * 4);
            return new Raw(px, w, h, 0, Array.Empty<Rect>());
        });
    }

    private static Color FaceMode(Raw r, int x0, int y0, int x1, int y1)
    {
        var counts = new Dictionary<int, int>();
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                var c = Pixel(r, x, y);
                int k = (c.R << 16) | (c.G << 8) | c.B;
                counts[k] = counts.GetValueOrDefault(k) + 1;
            }
        Assert.NotEmpty(counts);
        int key = counts.OrderByDescending(kv => kv.Value).First().Key;
        return Color.FromRgb((byte)(key >> 16), (byte)(key >> 8), (byte)key);
    }

    // ---- city search stubs ----

    private sealed class StubCitySearch : ICitySearch
    {
        public Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct) =>
            Task.FromResult(new CitySearchOutcome(CitySearchStatus.Found, new[]
            {
                new CityResult("Praha, CZ", 50.0755, 14.4378),
                new CityResult("Praha, OK, US", 35.4867, -96.6850),
            }));
    }

    private sealed class StubCitySink : IWeatherSettingsSink
    {
        public bool HasKey => true;

        public void SaveKey(string apiKey) => throw new InvalidOperationException("SaveKey not expected in this fixture.");

        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) =>
            throw new InvalidOperationException("SaveSettings not expected in this fixture.");
    }

    // ---- capture ----

    private sealed record Raw(byte[] Px, int W, int H, int Items, Rect[] Hl);

    private sealed record Stats(Color Bg, Color Edge, Color Ink, double InkRatio, bool Spare);

    private static Raw Grab(ThemeMode mode, string page, string id)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, page);
        return ui.Invoke(() =>
        {
            var combo = Walk(win).OfType<ComboBox>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == id)
                ?? throw new InvalidOperationException($"missing combo {id} on {page} page");
            // Empty settings combos (city search results, sensor lists) get fixture rows so the popup has items to measure.
            if (combo.ItemsSource is null && combo.Items.Count == 0)
            {
                combo.Items.Add("CPU Package");
                combo.Items.Add("GPU Core");
            }
            combo.IsDropDownOpen = true;
            Pump(win);
            SettleFade(win);
            var pop = Walk(combo).Concat(Walk(win)).OfType<Popup>().FirstOrDefault(p => p.IsOpen && p.Child is not null)
                ?? throw new InvalidOperationException($"{id}: no open popup after IsDropDownOpen = true");
            var child = pop.Child as FrameworkElement
                ?? throw new InvalidOperationException($"{id}: popup child is not a FrameworkElement");
            child.UpdateLayout();
            int w = (int)Math.Ceiling(child.ActualWidth), h = (int)Math.Ceiling(child.ActualHeight);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(child);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            var hl = new List<Rect>();
            for (int i = 0; i < combo.Items.Count; i++)
                if (combo.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem cbi && cbi.IsVisible && (cbi.IsHighlighted || cbi.IsSelected))
                    hl.Add(cbi.TransformToAncestor(child).TransformBounds(new Rect(0, 0, cbi.ActualWidth, cbi.ActualHeight)));
            var raw = new Raw(px, w, h, combo.Items.Count, hl.ToArray());
            combo.IsDropDownOpen = false;
            Pump(win);
            return raw;
        });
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
        // T697 5cc4248a bound the city combo to Settings.CityResults (empty array, not null): feed two results through
        // the real search so the popup has rows. The stub task is completed (synchronous); the text is reset so the
        // CityInput face stays unchanged.
        settings.AttachCitySearch(new StubCitySearch(), new StubCitySink(), () => "cs");
        settings.CitySearchText = "Praha";
        settings.SearchCityAsync().GetAwaiter().GetResult();
        settings.CitySearchText = string.Empty;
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

    // ---- analysis ----

    private static Stats Analyze(Raw r)
    {
        // Popup bg = most frequent colour inside a 2-px inset, on pixels NOT covered by a highlighted/selected ItemContainer.
        // If no such pixel exists (single-item popup), the dominant colour is the highlighted row itself (Spare = false).
        var free = new Dictionary<int, int>();
        var covered = new Dictionary<int, int>();
        for (int y = 2; y < r.H - 2; y++)
            for (int x = 2; x < r.W - 2; x++)
            {
                var c = Pixel(r, x, y);
                int k = (c.R << 16) | (c.G << 8) | c.B;
                var bucket = IsCovered(r, x, y) ? covered : free;
                bucket[k] = bucket.GetValueOrDefault(k) + 1;
            }
        bool spare = free.Count > 0;
        var pool = spare ? free : covered;
        Assert.NotEmpty(pool);
        int key = pool.OrderByDescending(kv => kv.Value).First().Key;
        var bg = Color.FromRgb((byte)(key >> 16), (byte)(key >> 8), (byte)key);
        double lb = Lum(bg);
        // Item text ink = interior pixel with the highest contrast ratio against the popup bg.
        var ink = bg;
        double best = 1.0;
        for (int y = 2; y < r.H - 2; y++)
            for (int x = 2; x < r.W - 2; x++)
            {
                var c = Pixel(r, x, y);
                double ratio = Ratio(Lum(c), lb);
                if (ratio > best) { best = ratio; ink = c; }
            }
        return new Stats(bg, Pixel(r, 0, r.H / 2), ink, best, spare);
    }

    private static bool IsCovered(Raw r, int x, int y)
    {
        double px = x + 0.5, py = y + 0.5;
        foreach (var h in r.Hl)
            if (px >= h.Left && px <= h.Right && py >= h.Top && py <= h.Bottom) return true;
        return false;
    }

    private static Color Pixel(Raw r, int x, int y)
    {
        int o = (y * r.W + x) * 4;
        // Pbgra32 byte order: B, G, R, A (popup is opaque inside the inset).
        return Color.FromRgb(r.Px[o + 2], r.Px[o + 1], r.Px[o]);
    }

    private static bool NearBorder(Color c) =>
        Math.Abs(c.R - 0x5A) <= 6 && Math.Abs(c.G - 0x5A) <= 6 && Math.Abs(c.B - 0x5A) <= 6;

    private static bool NearColor(Color c, Color bg, int tol) =>
        Math.Abs(c.R - bg.R) <= tol && Math.Abs(c.G - bg.G) <= tol && Math.Abs(c.B - bg.B) <= tol;

    private static double Ratio(double a, double b) => (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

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

    // ---- output ----

    private static void Save(Raw raw, string theme, string id)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        var bs = BitmapSource.Create(raw.W, raw.H, 96, 96, PixelFormats.Pbgra32, null, raw.Px, raw.W * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bs));
        using var fs = File.Create(Path.Combine(dir, $"{theme}-{id}.png"));
        enc.Save(fs);
    }

    private static byte[] Sheet(List<Raw> raws)
    {
        var sources = raws.Select(r =>
        {
            var bs = BitmapSource.Create(r.W, r.H, 96, 96, PixelFormats.Pbgra32, null, r.Px, r.W * 4);
            bs.Freeze();
            return bs;
        }).ToList();
        const int pad = 16, cols = 4;
        int cellW = sources.Max(s => s.PixelWidth) + pad;
        int cellH = sources.Max(s => s.PixelHeight) + pad;
        int rows = (sources.Count + cols - 1) / cols;
        int width = cols * cellW + pad, height = rows * cellH + pad;
        using var ui = new UiSession();
        return ui.Invoke(() =>
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), null, new Rect(0, 0, width, height));
                for (int i = 0; i < sources.Count; i++)
                {
                    int x = pad + (i % cols) * cellW, y = pad + (i / cols) * cellH;
                    dc.DrawImage(sources[i], new Rect(x, y, sources[i].PixelWidth, sources[i].PixelHeight));
                }
            }
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        });
    }

    // ---- helpers ----

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    private static void SettleFade(Window win)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 250) Pump(win);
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
}
