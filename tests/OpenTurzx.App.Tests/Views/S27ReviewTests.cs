// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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

// S27 review, user on-site review 2026-11-19 (docs/specs/S27-look-picks.md "User 2026-11-19"; S28 "Rail (left panel) in dark").
// RED tests: every test asserts the element is found before any pixel or font is read; failures report the got values.
// Off-screen, non-activating window via UiSession.ShowOffscreen; combos opened programmatically; pixels via RenderTargetBitmap.
[Collection("Views")]
public class S27ReviewTests
{
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;
    private const string PageDevice = "Device";
    private const string PageSub = "Sub";
    private const string PageSettings = "Settings";

    private sealed record Snap(byte[] Px, int W, int H, Rect Box);
    private sealed record Probe(double FontSize, int Items, Color Selected, Color Hover, double[] Sizes, double Closed);

    // ---- 1. Rail (left panel) gradient: light keeps the current look; dark = header tokens (Info.HdrSys top, Info.HdrRam bottom) ----

    [Fact]
    public void S27_Rail_Light_Gradient_KeepsCurrentLook()
    {
        using var ui = new UiSession();
        var win = Build(ui, ThemeMode.Light, PageDevice);
        var (top, bottom) = ui.Invoke(() => Ends(win));
        Assert.True(Near(top, Rgb("1A5091"), 8),
            $"light rail top rendered {Hex(top)}, expected 1A5091 +-8.");
        Assert.True(Near(bottom, Rgb("A789CF"), 8),
            $"light rail bottom rendered {Hex(bottom)}, expected A789CF +-8.");
        // CEO ruling 11-19 (S27-look-picks.md): light look approved as is; the white-vs-bottom contrast >= 4.5 assert is dropped (dark keeps it).
    }

    [Fact]
    public void S27_Rail_Dark_Gradient_MatchesHeaderTokens()
    {
        using var ui = new UiSession();
        var win = Build(ui, ThemeMode.Dark, PageDevice);
        var (top, bottom, expTop, expBottom) = ui.Invoke(() =>
        {
            var sys = win.TryFindResource("Info.HdrSys") as SolidColorBrush;
            var ram = win.TryFindResource("Info.HdrRam") as SolidColorBrush;
            Assert.NotNull(sys); // token must resolve before the rail is compared with it
            Assert.NotNull(ram);
            var (t, b) = Ends(win);
            return (t, b, sys!.Color, ram!.Color);
        });
        Assert.True(Near(top, expTop, 4),
            $"dark rail top rendered {Hex(top)}, expected Info.HdrSys {Hex(expTop)} +-4 (header strip token).");
        Assert.True(Near(bottom, expBottom, 4),
            $"dark rail bottom rendered {Hex(bottom)}, expected Info.HdrRam {Hex(expBottom)} +-4 (RAM header token).");
    }

    // Logo, nav text, footer text: dark = dimmed white D6D6D6 (no pure white); light = white.
    [Theory]
    [InlineData(ThemeMode.Light, "Rail.Brand")]
    [InlineData(ThemeMode.Light, "Nav.Info")]
    [InlineData(ThemeMode.Light, "Rail.Version")]
    [InlineData(ThemeMode.Dark, "Rail.Brand")]
    [InlineData(ThemeMode.Dark, "Nav.Info")]
    [InlineData(ThemeMode.Dark, "Rail.Version")]
    public void S27_Rail_TextInk_DarkDimmedWhite_LightWhite(ThemeMode mode, string id)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageDevice);
        var brightest = ui.Invoke(() =>
        {
            var el = Walk(win).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
            Assert.NotNull(el); // element must be found before any pixel is read
            var text = el is TextBlock tb ? tb : Walk(el!).OfType<TextBlock>().FirstOrDefault();
            Assert.NotNull(text); // rail text block must exist under the element
            return Brightest(Crop(win, text!));
        });
        var expect = mode == ThemeMode.Dark ? Rgb("D6D6D6") : Colors.White;
        // Rail.Version is small Light-weight text: thin strokes never reach full ink (measured F2F1F7 light / C8C7CC dark), so +-16 there.
        var tol = id == "Rail.Version" ? 16 : 8;
        Assert.True(Near(brightest, expect, tol),
            $"{mode} {id} text brightest ink {Hex(brightest)}, expected {Hex(expect)} +-{tol}.");
    }

    private static (Color Top, Color Bottom) Ends(Window win)
    {
        var rail = Walk(win).OfType<RailView>().FirstOrDefault();
        Assert.NotNull(rail); // rail must be found before any pixel is read
        var s = Crop(win, rail!);
        // Middle column, clear of nav text and icons; y 5 and H-5 are the two gradient ends.
        return (At(s, s.W / 2, 5), At(s, s.W / 2, s.H - 5));
    }

    private static Color Brightest(Snap s)
    {
        Color best = Colors.Black;
        int bestSum = -1;
        for (int y = 0; y < s.H; y++)
            for (int x = 0; x < s.W; x++)
            {
                var c = At(s, x, y);
                int sum = c.R + c.G + c.B;
                if (sum > bestSum) { bestSum = sum; best = c; }
            }
        return best;
    }

    // ---- 2. T13 (user 2026-11-20 font weights; S27 spec): Regular vs Light, light + dark ----

    private const string RegularFile = "RobotoCondensedBook-Regular.ttf";
    private const string LightFile = "RobotoCondensedSemiLight-Regular.ttf";

    private static string FontFileOf(FrameworkElement e) => e switch
    {
        TextBlock t => FontFile(t),
        TextBox x => FontFile(x),
        Control c => new Typeface(c.FontFamily, c.FontStyle, c.FontWeight, c.FontStretch).TryGetGlyphTypeface(out var gt) ? gt!.FontUri.ToString() : "no glyph typeface",
        _ => "unsupported element " + e.GetType().Name,
    };

    private static void AssertFont(ThemeMode mode, string expectFile, IEnumerable<string> ids, Func<Window, string, FrameworkElement?> find, UiSession ui, Window win)
    {
        var got = ui.Invoke(() => ids.Select(id =>
        {
            var el = find(win, id);
            Assert.NotNull(el); // element must be found before its font is read
            return (Id: id, File: Path.GetFileName(FontFileOf(el!)));
        }).ToList());
        Assert.NotEmpty(got);
        var bad = got.Where(g => !g.File.Equals(expectFile, StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(bad.Count == 0, $"{mode}: expected {expectFile}; wrong: {string.Join(", ", bad.Select(b => $"{b.Id}={b.File}"))}.");
    }

    private static FrameworkElement? ById(Window w, string id) =>
        Walk(w).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static FrameworkElement? ByName(Window w, string name) =>
        Walk(w).OfType<RailView>().FirstOrDefault()?.FindName(name) as TextBlock;

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void S27_SettingsLeftLabels_UseRobotoCondensedRegular(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageSettings);
        var got = ui.Invoke(() =>
        {
            var labels = Walk(win).OfType<TextBlock>().Where(t => Equals(t.Tag, "LblCol")).ToList();
            Assert.NotEmpty(labels); // labels must be found before weight or font is read
            return labels.Select(l => (l.Text, Weight: l.FontWeight.ToString(), File: FontFile(l))).ToList();
        });
        Assert.True(got.All(g => g.Weight == "Normal" && g.File.EndsWith(RegularFile, StringComparison.OrdinalIgnoreCase)),
            $"settings left labels (mode {mode}) expected Normal + {RegularFile}; got {string.Join("; ", got.Take(3).Select(g => $"{g.Weight}/{Path.GetFileName(g.File)}"))} (n={got.Count}).");
    }

    // Right-column labels need AutomationIds (implementer adds): Set.Weather.CityInput.Label, Set.Weather.CitySelect.Label,
    // Set.Weather.CityCurrent.Label, Set.General.AutostartDelay.Label; Set.Theme.Heading exists.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void S27_SettingsRightColumn_LabelsRegular(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageSettings);
        AssertFont(mode, RegularFile, new[] { "Set.Weather.CityInput.Label", "Set.Weather.CitySelect.Label", "Set.Weather.CityCurrent.Label",
            "Set.General.AutostartDelay.Label", "Set.Theme.Heading" }, ById, ui, win);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void S27_SettingsButtons_AllRegular(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageSettings);
        AssertFont(mode, RegularFile, new[] { "Set.Weather.CitySearch", "Set.General.LangWeather", "Set.General.Gallery",
            "Set.Save", "Set.Fans.Open", "Set.DownloadLog", "Set.ClearCache" }, ById, ui, win);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void S27_SettingsValuesAndCheckCaptions_StayLight(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageSettings);
        AssertFont(mode, LightFile, new[] { "Set.Model.Cpu", "Set.Model.Gpu", "Set.Model.Ram", "Set.Weather.CityInput", "Set.General.AutostartDelay",
            "Set.Sensors.Gpu", "Set.Sensors.Netcard", "Set.Net.Unit", "Set.Weather.CityList", "Set.Weather.CityCurrent",
            "Set.General.Autostart", "Set.General.Compat", "Set.Sensors.HideDisks", "Set.General.MsgOnBoot", "Set.Display.ShortNames", "Set.Display.Units",
            "Set.General.Theme.Light", "Set.General.Theme.Dark", "Set.General.Theme.System",
            "Set.Model.Cpu.Auto", "Set.Model.Gpu.Auto", "Set.Model.Ram.Auto" }, ById, ui, win);
    }

    // Rail x:Names: LblInfo, LblSettings, LblSysInfo (nav labels); Version, Credits, Created (footers).
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void S27_RailTexts_Light(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageDevice);
        AssertFont(mode, LightFile, new[] { "LblInfo", "LblSettings", "LblSysInfo", "Version", "Credits", "Created" }, ByName, ui, win);
    }

    // ---- T10 colours: Set.DownloadLog via theme resources (implementer: new brush keys per theme) ----

    [Theory]
    [InlineData(ThemeMode.Light, "Set.DownloadLog", "4AA8C4")]
    [InlineData(ThemeMode.Dark, "Set.DownloadLog", "86ADE6")]
    public void T10_ShortcutAndLogButtons_Colours(ThemeMode mode, string id, string bg)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, PageSettings);
        var (b, f, other) = ui.Invoke(() =>
        {
            var btn = ById(win, id) as Button;
            Assert.NotNull(btn); // button must be found before brushes are read
            var save = ById(win, "Set.Save") as Button;
            Assert.NotNull(save);
            return (btn!.Background as SolidColorBrush, btn.Foreground as SolidColorBrush, save!.Background as SolidColorBrush);
        });
        Assert.NotNull(b);
        Assert.NotNull(f);
        Assert.True(Near(b!.Color, Rgb(bg), 1), $"{mode} {id} Background {Hex(b.Color)}, expected #{bg}.");
        Assert.True(Near(f!.Color, Rgb("101820"), 1), $"{mode} {id} Foreground {Hex(f.Color)}, expected #101820.");
        Assert.True(other is null || !Near(other.Color, Rgb(bg), 1), $"{mode} Set.Save must keep its own brush, got {Hex(other!.Color)}.");
    }

    [Fact]
    public void T10_ShortcutAndLogButtons_ColoursDifferPerTheme()
    {
        Color Bg(ThemeMode m)
        {
            using var ui = new UiSession();
            var win = Build(ui, m, PageSettings);
            return ui.Invoke(() =>
            {
                var btn = ById(win, "Set.DownloadLog") as Button;
                Assert.NotNull(btn); // found before brush read
                return (btn!.Background as SolidColorBrush)?.Color ?? Colors.Transparent;
            });
        }
        var l = Bg(ThemeMode.Light);
        var d = Bg(ThemeMode.Dark);
        Assert.True(l != d, $"light {Hex(l)} and dark {Hex(d)} must differ (#4AA8C4 vs #86ADE6).");
        Assert.Equal(Rgb("4AA8C4"), l);
        Assert.Equal(Rgb("86ADE6"), d);
    }

    // ---- Fans button label: cs "Volby", en "Options", no ellipsis in any pack ----

    [Fact]
    public void Volby_FansButtonKey_NoEllipsisInAnyPack_CsVolby_EnOptions()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var files = Directory.GetFiles(Path.Combine(d!.FullName, "lang"), "*.json");
        Assert.Equal(10, files.Length);
        var vals = files.ToDictionary(f => Path.GetFileNameWithoutExtension(f)!, f =>
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            return doc.RootElement.TryGetProperty("set.fans.open", out var v) ? v.GetString() ?? "" : "<missing>";
        });
        Assert.Equal("Volby", vals["cs"]);
        Assert.Equal("Options", vals["en"]);
        var bad = vals.Where(kv => kv.Value.Contains('…') || kv.Value.Contains("...") || kv.Value == "<missing>").Select(kv => kv.Key + "=" + kv.Value).ToList();
        Assert.True(bad.Count == 0, "set.fans.open must have no ellipsis: " + string.Join(", ", bad));
    }

    // ---- 3. Drop-down lists: every popup item FontSize == closed Set.Sensors.Gpu face (one shared size, open == closed) ----

    [Theory]
    [InlineData(PageDevice, "DevDetail.Theme.Active")]
    [InlineData(PageSub, "DevSub.StartMode")]
    [InlineData(PageSettings, "Set.Sensors.Gpu")]
    public void S27_DropDownItemFontSize_AllItems_EqualClosedFace(string page, string id)
    {
        var p = Probe1(ThemeMode.Dark, page, id);
        Assert.True(p.Items > 0, $"{id} popup has no items (got {p.Items}).");
        Assert.True(p.Closed > 0, $"{id} closed combo face FontSize not read (got {p.Closed}).");
        Assert.True(p.Sizes.Length == p.Items,
            $"{id} item containers generated {p.Sizes.Length} of {p.Items} (sizes [{string.Join(", ", p.Sizes)}]).");
        Assert.True(p.Sizes.All(s => Math.Abs(s - p.Closed) < 0.01),
            $"{id} popup item FontSizes [{string.Join(", ", p.Sizes)}], expected all == closed face {p.Closed}.");
    }

    [Theory]
    [InlineData(PageDevice, "DevDetail.Theme.Active")]
    [InlineData(PageSub, "DevSub.StartMode")]
    [InlineData(PageSettings, "Set.Sensors.Gpu")]
    public void S27_Dark_DropDownItem_SelectedAndHoverColours(string page, string id)
    {
        var p = Probe1(ThemeMode.Dark, page, id);
        Assert.True(p.Items >= 2, $"{id}: need >= 2 items to sample a hovered non-selected row, got {p.Items}.");
        Assert.True(Near(p.Selected, Rgb("1A5091"), 3),
            $"{id} selected item rendered {Hex(p.Selected)}, expected 1A5091 +-3 (items {p.Items}).");
        Assert.True(Near(p.Hover, Rgb("383838"), 3),
            $"{id} hovered item rendered {Hex(p.Hover)}, expected 383838 +-3 (items {p.Items}).");
    }

    // ---- 4. Settings Model CPU/GPU/RAM: Auto ink centre vs TextBox border ink centre (light, 1140x800) ----

    [Theory]
    [InlineData("Set.Model.Cpu")]
    [InlineData("Set.Model.Gpu")]
    [InlineData("Set.Model.Ram")]
    public void S27_ModelAutoInk_CentredOnTextBox_Light(string row)
    {
        using var ui = new UiSession();
        var win = Build(ui, ThemeMode.Light, PageSettings);
        var (boxC, inkC) = ui.Invoke(() =>
        {
            var tb = Walk(win).OfType<TextBox>().FirstOrDefault(t => AutomationProperties.GetAutomationId(t) == row);
            Assert.NotNull(tb); // text box must be found before any pixel is read
            var cb = Walk(win).OfType<CheckBox>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == row + ".Auto");
            Assert.NotNull(cb); // Auto checkbox must be found before any pixel is read
            var ts = Crop(win, tb!);
            var cs = Crop(win, cb!);
            // TextBox border ink: left-edge columns 0..1 that differ from the interior colour.
            var interior = Mode(ts, 3);
            var (bt, bb) = InkRows(ts, 0, 1, interior, 12);
            Assert.True(bt >= 0, $"{row}: no border ink on TextBox left edge (interior {Hex(interior)}).");
            // Auto stack ink: checkbox glyph + caption, any pixel far from the page colour behind them.
            var bg = Mode(cs, 0);
            var (ct, cbm) = InkRows(cs, 0, cs.W - 1, bg, 40);
            Assert.True(ct >= 0, $"{row}: no Auto stack ink in {cs.W}x{cs.H} crop (bg {Hex(bg)}).");
            return (ts.Box.Y + (bt + bb + 1) / 2.0, cs.Box.Y + (ct + cbm + 1) / 2.0);
        });
        double dy = inkC - boxC;
        Assert.True(Math.Abs(dy) <= 0.5,
            $"{row}.Auto ink centre y {inkC:F1} vs TextBox border centre y {boxC:F1}: dy {dy:+0.0;-0.0} px, expected |dy| <= 0.5.");
    }

    // ---- helpers: probes, pixels, fonts ----

    private static Probe Probe1(ThemeMode mode, string page, string id)
    {
        using var ui = new UiSession();
        var win = Build(ui, mode, page);
        return ui.Invoke(() =>
        {
            var cb = Walk(win).OfType<ComboBox>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == id);
            Assert.NotNull(cb); // combo must be found before its popup is opened
            var combo = cb!;
            if (combo.ItemsSource is null && combo.Items.Count < 2) { combo.Items.Add("CPU Package"); combo.Items.Add("GPU Core"); }
            if (combo.SelectedIndex < 0 && combo.Items.Count > 0) combo.SelectedIndex = 0;
            combo.IsDropDownOpen = true;
            Pump(win);
            var pop = Walk(combo).Concat(Walk(win)).OfType<Popup>().FirstOrDefault(p => p.IsOpen && p.Child is not null);
            Assert.NotNull(pop); // open popup must exist before its items are read
            var child = (FrameworkElement)pop!.Child;
            var items = Enumerable.Range(0, combo.Items.Count).Select(i => combo.ItemContainerGenerator.ContainerFromIndex(i) as ComboBoxItem).ToList();
            int selIdx = items.FindIndex(x => x is not null && x.IsSelected);
            int hovIdx = Enumerable.Range(0, items.Count).FirstOrDefault(i => i != selIdx && items[i] is not null, -1);
            // Hover is pointer-driven in WPF; the ComboBoxItem highlight is set through its internal read-only key (no input).
            var key = typeof(ComboBoxItem).GetField("IsHighlightedPropertyKey", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null) as DependencyPropertyKey;
            if (key is not null && hovIdx >= 0 && items[hovIdx] is { } hov) hov.SetValue(key, true);
            Pump(win);
            // Bounded wait (<= 1 s) for the Sel overlay fade-in (Common.xaml:127, 0.1 s) so the sample is settled.
            var fadeClock = System.Diagnostics.Stopwatch.StartNew();
            while (fadeClock.ElapsedMilliseconds < 1000 &&
                   Walk(combo).Concat(Walk(win)).OfType<Border>().Any(b => b.Name == "Sel" && b.Opacity < 1))
                PumpFor(win, 20);
            child.UpdateLayout();
            int w = (int)Math.Ceiling(child.ActualWidth), h = (int)Math.Ceiling(child.ActualHeight);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(child);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            var snap = new Snap(px, w, h, Rect.Empty);
            Color Sample(int idx)
            {
                var r = items[idx]!.TransformToAncestor(child).TransformBounds(new Rect(0, 0, items[idx]!.ActualWidth, items[idx]!.ActualHeight));
                return At(snap, Math.Clamp((int)r.Right - 3, 0, w - 1), Math.Clamp((int)r.Y + 2, 0, h - 1));
            }
            var selC = selIdx >= 0 ? Sample(selIdx) : Colors.Black;
            var hovC = hovIdx >= 0 && items[hovIdx] is not null ? Sample(hovIdx) : Colors.Black;
            double fs = items.FirstOrDefault(x => x is not null)?.FontSize ?? 0;
            var sizes = items.Where(x => x is not null).Select(x => x!.FontSize).ToArray();
            var face = combo.Template.FindName("ContentSite", combo) as ContentPresenter;
            double closed = face is null ? 0 : TextElement.GetFontSize(face);
            return new Probe(fs, combo.Items.Count, selC, hovC, sizes, closed);
        });
    }

    private static Snap Crop(Window win, FrameworkElement el)
    {
        el.UpdateLayout();
        el.BringIntoView();
        Pump(win);
        win.UpdateLayout();
        int ww = (int)Math.Ceiling(win.ActualWidth), wh = (int)Math.Ceiling(win.ActualHeight);
        var full = new RenderTargetBitmap(ww, wh, 96, 96, PixelFormats.Pbgra32);
        full.Render(win);
        var all = new byte[ww * wh * 4];
        full.CopyPixels(all, ww * 4, 0);
        var box = el.TransformToAncestor(win).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        int x0 = Math.Max(0, (int)Math.Floor(box.X)), y0 = Math.Max(0, (int)Math.Floor(box.Y));
        int w = Math.Min(ww, (int)Math.Ceiling(box.Right)) - x0, h = Math.Min(wh, (int)Math.Ceiling(box.Bottom)) - y0;
        Assert.True(w > 0 && h > 0, $"{el.GetType().Name} rendered size {w}x{h}, expected non-empty.");
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            Buffer.BlockCopy(all, ((y0 + y) * ww + x0) * 4, px, y * w * 4, w * 4);
        return new Snap(px, w, h, new Rect(x0, y0, w, h));
    }

    private static Color At(Snap s, int x, int y)
    {
        int i = (y * s.W + x) * 4; // Pbgra32 byte order: B, G, R, A (opaque)
        return Color.FromRgb(s.Px[i + 2], s.Px[i + 1], s.Px[i]);
    }

    private static Color Mode(Snap s, int inset)
    {
        var counts = new Dictionary<int, int>();
        for (int y = inset; y < s.H - inset; y++)
            for (int x = inset; x < s.W - inset; x++)
            {
                var c = At(s, x, y);
                int k = (c.R << 16) | (c.G << 8) | c.B;
                counts[k] = counts.GetValueOrDefault(k) + 1;
            }
        var best = counts.OrderByDescending(kv => kv.Value).First().Key;
        return Color.FromRgb((byte)(best >> 16), (byte)(best >> 8), (byte)best);
    }

    private static (int Top, int Bottom) InkRows(Snap s, int x0, int x1, Color bg, int threshold)
    {
        int top = -1, bottom = -1;
        for (int y = 0; y < s.H; y++)
            for (int x = x0; x <= Math.Min(x1, s.W - 1); x++)
                if (Dist(At(s, x, y), bg) >= threshold)
                {
                    if (top < 0) top = y;
                    bottom = y;
                }
        return (top, bottom);
    }

    private static int Dist(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static Color Rgb(string hex) =>
        Color.FromRgb(Convert.ToByte(hex.Substring(0, 2), 16), Convert.ToByte(hex.Substring(2, 2), 16), Convert.ToByte(hex.Substring(4, 2), 16));

    private static bool Near(Color c, Color t, int tol) =>
        Math.Abs(c.R - t.R) <= tol && Math.Abs(c.G - t.G) <= tol && Math.Abs(c.B - t.B) <= tol;

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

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

    private static string FontFile(TextBlock t) =>
        new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch).TryGetGlyphTypeface(out var gt)
            ? gt!.FontUri.ToString() : "no glyph typeface";

    private static string FontFile(TextBox t) =>
        new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch).TryGetGlyphTypeface(out var gt)
            ? gt!.FontUri.ToString() : "no glyph typeface";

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

    private static void Pump(Window win) =>
        win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // Nested dispatcher frame for a fixed time so WPF animation clocks advance (a plain Invoke on the UI thread does not).
    private static void PumpFor(Window win, int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        yield return d;
        if (d is not Visual) yield break; // logical-only nodes (ColumnDefinition etc.) have no visual children
        var kids = new List<DependencyObject>();
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++) kids.Add(VisualTreeHelper.GetChild(d, i));
        foreach (var l in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            if (!kids.Contains(l)) kids.Add(l);
        foreach (var k in kids)
            foreach (var c in Walk(k))
                yield return c;
    }
}
