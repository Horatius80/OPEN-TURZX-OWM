// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S17 Info page metrics: rendered ink boxes, window 1140x800, fake telemetry. s = card width / 264 (theme px 870x660 scale).
[Collection("Views")]
public class InfoMetricsS17Tests
{
    private sealed record Shot(int W, int H, byte[] Px, Window Win, double S, SettingsViewModel? Settings = null);

    private static Shot Render(UiSession ui, Src? src = null, bool shortNames = false)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var store = new FakeAppSettingsStore();
        if (shortNames) store.Write("info.shortNames", "true");
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            w.AttachInfo(src ?? new Src(), new NoTick());
            return w;
        });
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        return ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var w = (int)Math.Ceiling(root.ActualWidth);
            var h = (int)Math.Ceiling(root.ActualHeight);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            var card = Find<FrameworkElement>(root, "Info.Cpu.Card")!;
            return new Shot(w, h, px, window, Math.Min(card.ActualWidth / 264.0, card.ActualHeight / 426.0), settings);
        });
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

    private static T? Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Walk(root).OfType<T>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static Rect Bounds(FrameworkElement e, Window w) =>
        e.TransformToAncestor((Visual)w.Content).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    // Ink bounding box of "light" pixels (all channels > 225) inside r; null when none.
    private static Rect? Ink(Shot s, Rect r)
    {
        int x0 = Math.Max(0, (int)Math.Floor(r.Left)), x1 = Math.Min(s.W - 1, (int)Math.Ceiling(r.Right) - 1);
        int y0 = Math.Max(0, (int)Math.Floor(r.Top)), y1 = Math.Min(s.H - 1, (int)Math.Ceiling(r.Bottom) - 1);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var o = ((y * s.W) + x) * 4;
                if (s.Px[o] > 225 && s.Px[o + 1] > 225 && s.Px[o + 2] > 225)
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            }
        }

        return maxX < 0 ? null : new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    // v4 (docs/specs/S23-info-header.md "Approved look: v4"): "%" ink top = hero digit top; tag baseline = old "%" baseline (digit baseline - 3 S).
    [Fact]
    public void V4_PercentInkTop_EqualsDigitInkTop_TagBaselineAtOldPercentBaseline()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var (digits, pct, tag, header) = ui.Invoke(() =>
        {
            var card = Find<FrameworkElement>((FrameworkElement)shot.Win.Content, "Info.Cpu.Card")!;
            var hb = Bounds((FrameworkElement)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)card).Child).Children[0], shot.Win);
            var host = Find<FrameworkElement>((FrameworkElement)shot.Win.Content, "Info.Cpu.Load")!;
            var blocks = Walk(host).OfType<System.Windows.Controls.TextBlock>().ToArray();
            Assert.Equal(2, blocks.Length);
            var typeLabel = Walk(card).OfType<System.Windows.Controls.TextBlock>().First(t => Equals(t.Tag, "TypeLabel"));
            return (Bounds(blocks[0], shot.Win), Bounds(blocks[1], shot.Win), Bounds(typeLabel, shot.Win), hb);
        });
        // Clip below the name block: name line 2 sits in the hero's column band above y172 and would be read as digit ink.
        var nameBottom = V4Names(ui, shot, "Cpu")[0].NameInkBottom;
        var below = new Rect(header.Left, nameBottom, header.Width, header.Bottom - nameBottom);
        var dInk = Ink(shot, Rect.Intersect(Rect.Intersect(digits, header), below));
        var pInk = Ink(shot, Rect.Intersect(Rect.Intersect(pct, header), below));
        var tInk = Ink(shot, Rect.Intersect(tag, header));
        Assert.True(dInk is not null, "no digit ink");
        Assert.True(pInk is not null, "no percent ink");
        Assert.True(tInk is not null, "no tag ink");
        Assert.True(Math.Abs(dInk!.Value.Height - (60 * shot.S)) <= 1.5, $"digit ink h={dInk.Value.Height} d={dInk} p={pInk} t={tInk} dB={digits} pB={pct} hdr={header} S={shot.S}");
        Near(pInk!.Value.Top, dInk.Value.Top, 1, "percent ink top == digit ink top");
        Near(tInk!.Value.Bottom, dInk.Value.Bottom - (3 * shot.S), 1, "tag baseline == old percent baseline");
    }

    // v4: name line-1 cap top at y120, cap 15 px (= tag cap), line-1 baseline -> line-2 cap top gap 9 px; wrapped names.
    [Fact]
    public void V4_NameLine1_CapTop120_Cap15_TagCap15_WrappedLineGap9()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var r = V4Names(ui, shot, "Cpu", "Gpu", "Ram");
        Assert.Equal(3, r.Count);
        foreach (var w in r)
        {
            Near(w.Cap1Top, 120 * shot.S, 1, $"{w.Card} name cap top");
            Near(w.Cap1Bottom - w.Cap1Top, 15 * shot.S, 1, $"{w.Card} name cap height");
            Near(w.TagBottom - w.TagTop, 15 * shot.S, 1, $"{w.Card} tag cap height");
        }

        var wrapped = r.Where(w => w.Cap2Top is not null).ToArray();
        Assert.True(wrapped.Length > 0, "no wrapped name in default render");
        foreach (var w in wrapped)
            Near(w.Cap2Top!.Value - w.Cap1Bottom, 9 * shot.S, 1, $"{w.Card} line1 baseline -> line2 cap top gap");
    }

    // v4: single-line names (no split pattern matches) -> cap top y120, tag cap 15 px (tag sits bottom-right, not top-aligned), no second line.
    [Fact]
    public void V4_SingleLineName_CapTop120_TagCap15_NoSecondLine()
    {
        using var ui = new UiSession();
        var shot = Render(ui, new Src("Snapdragon X Elite", "Mali G710", 32));
        var r = V4Names(ui, shot, "Cpu", "Gpu", "Ram");
        Assert.Equal(3, r.Count);
        foreach (var w in r)
        {
            Near(w.Cap1Top, 120 * shot.S, 1, $"{w.Card} name cap top");
            Near(w.TagBottom - w.TagTop, 15 * shot.S, 1, $"{w.Card} tag cap height");
            Assert.True(w.Cap2Top is null, $"{w.Card}: unexpected second line at {w.Cap2Top}");
        }
    }

    // v4: short names through the existing ModelNameLines split ("Intel Core i5"/"12400", "AMD Radeon"/"RX 7600"): cap tops at y120, cap 15 px, equal to tag.
    [Fact]
    public void V4_ShortSplitNames_CapTop120_Cap15_TagCap15()
    {
        using var ui = new UiSession();
        var shot = Render(ui, new Src("Intel Core i5-12400", "AMD Radeon RX 7600", 32));
        var r = V4Names(ui, shot, "Cpu", "Gpu", "Ram");
        Assert.Equal(3, r.Count);
        foreach (var w in r)
        {
            Near(w.Cap1Top, 120 * shot.S, 1, $"{w.Card} name cap top");
            Near(w.Cap1Bottom - w.Cap1Top, 15 * shot.S, 1, $"{w.Card} name cap height");
            Near(w.TagBottom - w.TagTop, 15 * shot.S, 1, $"{w.Card} tag cap height");
        }
    }

    // v4 headers: all three cards share name cap top (y120) and cap height (15 px); hero ink lies below the name block.
    [Fact]
    public void V4_Headers_NameCap120_Cap15_SameAcrossCards_HeroBelowName()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var r = V4Names(ui, shot, "Cpu", "Gpu", "Ram");
        Assert.Equal(3, r.Count);
        foreach (var w in r)
        {
            Near(w.Cap1Top, 120 * shot.S, 1, $"{w.Card} name cap top");
            Near(w.Cap1Bottom - w.Cap1Top, 15 * shot.S, 1, $"{w.Card} name cap height");
            Assert.True(w.HeroTop is not null, $"{w.Card}: no hero ink below name");
            Assert.True(w.HeroTop!.Value > w.NameInkBottom, $"{w.Card}: hero overlaps name ({w.HeroTop} <= {w.NameInkBottom})");
        }

        Near(r[1].Cap1Top, r[0].Cap1Top, 1, "Gpu name cap top == Cpu");
        Near(r[2].Cap1Top, r[0].Cap1Top, 1, "Ram name cap top == Cpu");
    }

    // S22 (docs/specs/S22-short-component-names.md) sec 4 under v4 geometry: info.shortNames=true -> CPU/GPU name on ONE line,
    // cap top y120 == tag cap top, no ellipsis at 1140x800. RAM card unchanged.
    [Fact]
    public void V4_ShortNames_CpuGpuSingleLine_CapTop120_TagCap15_NoClip()
    {
        using var ui = new UiSession();
        var shot = Render(ui, new Src("Intel i5 12400", "NVIDIA RTX 4080 SUPER", 32), shortNames: true);
        var r = V4Names(ui, shot, "Cpu", "Gpu", "Ram");
        Assert.Equal(3, r.Count);
        foreach (var w in r.Take(2))
        {
            Assert.True(w.Cap2Top is null, $"{w.Card}: unexpected second line at {w.Cap2Top}");
            Near(w.Cap1Top, 120 * shot.S, 1, $"{w.Card} name cap top");
            Near(w.TagBottom - w.TagTop, 15 * shot.S, 1, $"{w.Card} tag cap height");
        }

        // No clipping: measured text width fits inside the rendered name box (no trimming/ellipsis for these names).
        var fits = ui.Invoke(() => new[] { "Cpu", "Gpu" }.Select(n =>
        {
            var tb = Walk(Find<FrameworkElement>((FrameworkElement)shot.Win.Content, $"Info.{n}.Card")!)
                .OfType<System.Windows.Controls.TextBlock>().First(t => Equals(t.Tag, "Model"));
            var ft = new FormattedText(tb.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, 1.0);
            return ft.Width <= tb.ActualWidth + 0.5;
        }).ToArray());
        Assert.All(fits, f => Assert.True(f, "Short name must fit the name box without clipping at 1140x800"));
    }


    // S22 live apply: toggling Set.Display.ShortNames re-lays out the CPU model text (one line, trimmed raw value) without restart.
    [Fact]
    public void S22_ShortNames_LiveToggle_UpdatesInfoModelText()
    {
        using var ui = new UiSession();
        var shot = Render(ui, new Src("Intel Core i5-12400", "NVIDIA GeForce RTX 4080 SUPER", 32));
        var before = ui.Invoke(() => Find<System.Windows.Controls.TextBlock>((FrameworkElement)shot.Win.Content, "Info.Cpu.Model")!.Text);
        Assert.Contains("Core", before);

        ui.Invoke(() => { shot.Settings!.TrySet("Set.Display.ShortNames", "true"); shot.Win.UpdateLayout(); return true; });
        var after = ui.Invoke(() => Find<System.Windows.Controls.TextBlock>((FrameworkElement)shot.Win.Content, "Info.Cpu.Model")!.Text);
        Assert.Equal("Intel Core i5-12400", after); // S24: engine shortens; the VM shows the raw single line
    }

    private sealed record V4Name(string Card, double Cap1Top, double Cap1Bottom, double? Cap2Top, double NameInkBottom, double TagTop, double TagBottom, double? HeroTop);

    private static void Near(double actual, double expected, double tol, string what) =>
        Assert.True(Math.Abs(actual - expected) <= tol, $"{what}: actual={actual:F2} expected={expected:F2} tol={tol:F2}");

    // Row runs of consecutive "light" rows inside r (x-range of r). Name line 1 = runs[0], line 2 = runs[1].
    private static List<(int Top, int Bottom)> InkRuns(Shot s, Rect r)
    {
        var runs = new List<(int Top, int Bottom)>();
        int x0 = Math.Max(0, (int)Math.Floor(r.Left)), x1 = Math.Min(s.W - 1, (int)Math.Ceiling(r.Right) - 1);
        int y0 = Math.Max(0, (int)Math.Floor(r.Top)), y1 = Math.Min(s.H - 1, (int)Math.Ceiling(r.Bottom) - 1);
        int start = -1;
        for (var y = y0; y <= y1 + 1; y++)
        {
            var on = false;
            for (var x = x0; y <= y1 && x <= x1 && !on; x++)
            {
                var o = ((y * s.W) + x) * 4;
                on = s.Px[o] > 225 && s.Px[o + 1] > 225 && s.Px[o + 2] > 225;
            }

            if (on && start < 0) start = y;
            else if (!on && start >= 0) { runs.Add((start, y)); start = -1; }
        }

        return runs;
    }

    // v4 header geometry per card, read from drawn pixels (UI thread). Cap band = first 7 px column of the name box, per line run.
    private static List<V4Name> V4Names(UiSession ui, Shot shot, params string[] cards) => ui.Invoke(() => cards.Select(n =>
    {
        var card = Find<FrameworkElement>((FrameworkElement)shot.Win.Content, $"Info.{n}.Card")!;
        var hdr = Bounds((FrameworkElement)((System.Windows.Controls.Grid)((System.Windows.Controls.Border)card).Child).Children[0], shot.Win);
        var tbs = Walk(card).OfType<System.Windows.Controls.TextBlock>().ToArray();
        var box = Rect.Intersect(Bounds(tbs.First(t => Equals(t.Tag, "Model")), shot.Win), hdr);
        var tag = Rect.Intersect(Bounds(tbs.First(t => Equals(t.Tag, "TypeLabel")), shot.Win), hdr);
        var hero = Bounds(tbs.First(t => Equals(t.Tag, "Hero")), shot.Win);
        var runs = InkRuns(shot, box);
        Assert.True(runs.Count >= 1, $"{n}: no name ink");
        var cap1 = Ink(shot, new Rect(box.Left, runs[0].Top, 7, runs[0].Bottom - runs[0].Top));
        Assert.True(cap1 is not null, $"{n}: no line-1 cap ink");
        double? cap2 = null;
        if (runs.Count > 1) cap2 = Ink(shot, new Rect(box.Left, runs[1].Top, 7, runs[1].Bottom - runs[1].Top))?.Top;
        var nameBottom = runs[^1].Bottom;
        var tagInk = Ink(shot, tag);
        Assert.True(tagInk is not null, $"{n}: no tag ink");
        var heroInk = Ink(shot, Rect.Intersect(hero, new Rect(hdr.Left, nameBottom, hdr.Width, hdr.Bottom - nameBottom)));
        return new V4Name(n, cap1!.Value.Top, cap1.Value.Bottom, cap2, nameBottom, tagInk!.Value.Top, tagInk.Value.Bottom, heroInk?.Top);
    }).ToList());

    // S23 "DATA panel rows": row 1 ink baseline = net value baseline, row 4 = SYSTEM DISK label baseline, rows 2-3 equal pitch (1 px).
    [Fact]
    public void S23_DataRows_Baselines_SpanNetValueToDiskLabel_EqualPitch()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var (net, disk, rows) = ui.Invoke(() =>
        {
            var root = (FrameworkElement)shot.Win.Content;
            // Value ink (digits right-aligned): net value text vs DATA row left-half caps label.
            Rect Half(string id) { var b = Bounds(Find<FrameworkElement>(root, id)!, shot.Win); return b; }
            return (Half("Info.Net.Up"), Half("Info.Sys.DiskRow.Label"), Enumerable.Range(1, 4).Select(i => Half($"Info.Data.Row{i}")).ToArray());
        });
        double Base(Rect r) { var ink = Ink(shot, r); Assert.NotNull(ink); return ink!.Value.Bottom; }
        var netB = Base(new Rect(net.Left + 30, net.Top, Math.Max(1, net.Width - 30), net.Height));
        var diskB = Base(disk);
        var rb = rows.Select(r => Base(new Rect(r.Left, r.Top, r.Width * 0.5, r.Height))).ToArray();
        Assert.True(Math.Abs(rb[0] - netB) <= 1.0, $"row1={rb[0]} net={netB} all={string.Join(",", rb)} disk={diskB}");
        Assert.True(Math.Abs(rb[3] - diskB) <= 1.0, $"row4={rb[3]} disk={diskB} all={string.Join(",", rb)} net={netB}");
        var pitch = (rb[3] - rb[0]) / 3.0;
        Assert.True(Math.Abs(rb[1] - (rb[0] + pitch)) <= 1.0 && Math.Abs(rb[2] - (rb[0] + (2 * pitch))) <= 1.0, $"rows={string.Join(",", rb)}");
    }

    [Fact]
    public void BottomTitles_CapsCentredInStrip_SameBaseline()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var items = ui.Invoke(() => Walk((FrameworkElement)shot.Win.Content).OfType<System.Windows.Controls.TextBlock>()
            .Where(t => Equals(t.Tag, "StripTitle")).Select(t => Bounds((FrameworkElement)VisualTreeHelper.GetParent(t), shot.Win)).Select(r => new Rect(r.Left + 12, r.Top, r.Width - 24, r.Height)).ToArray());
        Assert.Equal(3, items.Length);
        var bottoms = new List<double>();
        foreach (var strip in items)
        {
            var ink = Ink(shot, strip);
            Assert.NotNull(ink);
            bottoms.Add(ink!.Value.Bottom);
        }

        // Caps (17 px at S=1) are vertically centred in the strip (accents ignored): baseline = strip centre + 8.5 S.
        for (var k = 0; k < 3; k++)
        {
            var expected = items[k].Top + (items[k].Height / 2) + (8.5 * shot.S);
            Assert.True(Math.Abs(bottoms[k] - expected) <= 1.5, $"k={k} baseline={bottoms[k]} expected={expected} strip={items[k]} S={shot.S}");
        }

        for (var k = 1; k < bottoms.Count; k++) Assert.True(Math.Abs(bottoms[k] - bottoms[0]) <= 1.0, $"k={k} bottoms={string.Join(",", bottoms)}");
    }

    [Fact]
    public void NetworkChart_LineOnTop_FillOnlyBelowLine()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var (gb, vm) = ui.Invoke(() =>
        {
            var g = Find<FrameworkElement>((FrameworkElement)shot.Win.Content, "Info.Net.Graph")!;
            var view = Walk((FrameworkElement)shot.Win.Content).OfType<InfoView>().First();
            return (Bounds(g, shot.Win), (InfoViewModel)view.DataContext);
        });
        var h = vm.NetDownHistory;
        var max = Math.Max(1.0, h.Max(v => v) ?? 0);
        var n = h.Count;
        int ok = 0, tried = 0, above = 0, below = 0;
        double Y(int i) => gb.Top + (gb.Height * (1 - (0.82 * (h[i] ?? 0) / max)));
        for (var i = 2; i < n - 2; i++)
        {
            if (Math.Abs(Y(i + 1) - Y(i - 1)) > 3) continue;
            tried++;
            var x = (int)Math.Round(gb.Left + (i * (gb.Width - 1) / (n - 1)));
            var y = (int)Math.Round(Y(i));
            bool Px(int yy, Func<byte, byte, byte, bool> f) { var o = ((yy * shot.W) + x) * 4; return f(shot.Px[o + 2], shot.Px[o + 1], shot.Px[o]); }
            if (Enumerable.Range(y - 1, 3).Any(yy => Px(yy, (r, g, b) => Math.Abs(r - 0x31) + Math.Abs(g - 0x62) + Math.Abs(b - 0x9D) < 150))) ok++;
            if (Px(y - 6, (r, g, b) => Math.Abs(r - 0xF3) + Math.Abs(g - 0xF5) + Math.Abs(b - 0xFA) < 8)) above++;
            if (y + 8 >= gb.Bottom || Px(y + 6, (r, g, b) => b < 246 && b > 170 && r < 246)) below++;
        }

        Assert.True(tried >= 8, "tried " + tried);
        Assert.True(ok >= tried * 0.9, $"line pixels on path {ok}/{tried}");
        Assert.True(above >= tried * 0.9, $"card-coloured bg above line {above}/{tried}");
        Assert.True(below >= tried * 0.9, $"tinted fill below line {below}/{tried}");
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    [Fact]
    public void SystemDiskRings_Diameter51_ArcOnTrack_And_DiskBar8Thick_AtRefY()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        ui.Invoke(() =>
        {
            var root = (FrameworkElement)shot.Win.Content;
            var card = Bounds(Find<FrameworkElement>(root, "Info.Sys.Card")!, shot.Win);
            var cxs = new[] { 617.0, 693.5, 770.0 };
            for (var i = 1; i <= 3; i++)
            {
                var ring = Find<System.Windows.Controls.Canvas>(root, $"Info.Sys.Disk{i}.Ring");
                Assert.NotNull(ring);
                var b = Bounds(ring!, shot.Win);
                Assert.InRange(b.Width, 50, 52);
                Assert.InRange(b.Height, 50, 52);
                Assert.True(Math.Abs(b.Left + (b.Width / 2) - cxs[i - 1]) <= 2, $"cx={b} card={card} i={i}");
                Assert.InRange(b.Top + (b.Height / 2) - card.Top, 109, 111);
                var track = ring!.Children.OfType<System.Windows.Shapes.Ellipse>().Last();
                var arc = ring.Children.OfType<System.Windows.Shapes.Path>().Single();
                var tr = (track.Width - track.StrokeThickness) / 2;
                var ab = arc.Data.Bounds;
                Assert.True(Math.Abs(ab.Top - (track.StrokeThickness / 2)) <= 0.5, "arc apex not on track centreline");
                Assert.True(ab.Left >= -0.01 && ab.Right <= track.Width + track.StrokeThickness + 0.01 && ab.Bottom <= track.Height + track.StrokeThickness + 0.01, "arc outside ring box");
                Assert.True(tr > 0);
                Assert.InRange(arc.StrokeThickness, 3, 3.5);
                Assert.Equal(track.StrokeThickness, arc.StrokeThickness);
            }

            var bar = Walk(Find<FrameworkElement>(root, "Info.Sys.Card")!).OfType<System.Windows.Controls.ProgressBar>().Single();
            var bb = Bounds(bar, shot.Win);
            Assert.InRange(bb.Height, 7, 9);
            Assert.InRange(bb.Top - card.Top, 156, 158);
            // S17 "Disk row overflow" (af83a88) moved the bar: layout-derived Left ~643, Right ~773 (+-1; Roboto Condensed body font); superseded the old 624-626 expectation. 6af72602 (T238, S35) shrank the disk row font 19.5->15.8, so label and reserved value width are narrower: Left ~632, Right ~778.
            Assert.InRange(bb.Left, 631, 633);
            Assert.True(bb.Right >= 777 && bb.Right <= 779, $"bar={bb}");
            return true;
        });
    }

    private static (double Cx, double Cy, double R) FitCircle(List<(double X, double Y)> p)
    {
        // Kasa fit: x^2+y^2 + D x + E y + F = 0, normal equations solved by Cramer.
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sz = 0, sxz = 0, syz = 0;
        foreach (var (x, y) in p) { var z = (x * x) + (y * y); sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y; sz += z; sxz += x * z; syz += y * z; }
        double n = p.Count;
        double Det(double a, double b, double c, double d, double e, double f, double g, double h, double i) => (a * ((e * i) - (f * h))) - (b * ((d * i) - (f * g))) + (c * ((d * h) - (e * g)));
        var m = Det(sxx, sxy, sx, sxy, syy, sy, sx, sy, n);
        var dd = Det(-sxz, sxy, sx, -syz, syy, sy, -sz, sy, n) / m;
        var ee = Det(sxx, -sxz, sx, sxy, -syz, sy, sx, -sz, n) / m;
        var ff = Det(sxx, sxy, -sxz, sxy, syy, -syz, sx, sy, -sz) / m;
        var cx = -dd / 2;
        var cy = -ee / 2;
        return (cx, cy, Math.Sqrt((cx * cx) + (cy * cy) - ff));
    }

    // Rendered pixels, not geometry: the coloured arc must lie on the grey track (same centre, same radius, inside the band).
    [Fact]
    public void SystemDiskRings_RenderedInk_ArcLiesOnTrack()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var fails = ui.Invoke(() =>
        {
            var root = (FrameworkElement)shot.Win.Content;
            var msgs = new List<string>();
            for (var i = 1; i <= 3; i++)
            {
                var b = Bounds(Find<System.Windows.Controls.Canvas>(root, $"Info.Sys.Disk{i}.Ring")!, shot.Win);
                var track = new List<(double, double)>();
                var arc = new List<(double, double)>();
                for (var y = (int)b.Top - 2; y < b.Bottom + 2; y++)
                {
                    for (var x = (int)b.Left - 2; x < b.Right + 2; x++)
                    {
                        var o = ((y * shot.W) + x) * 4;
                        int r = shot.Px[o + 2], g = shot.Px[o + 1], bl = shot.Px[o];
                        var dist = Math.Sqrt(Math.Pow(x + 0.5 - (b.Left + (b.Width / 2)), 2) + Math.Pow(y + 0.5 - (b.Top + (b.Height / 2)), 2));
                        if (dist < 19 || dist > 29) continue; // skip the % text in the middle
                        if (Math.Abs(r - 0xD3) + Math.Abs(g - 0xD3) + Math.Abs(bl - 0xD3) < 12) track.Add((x + 0.5, y + 0.5));
                        else if (Math.Max(r, Math.Max(g, bl)) - Math.Min(r, Math.Min(g, bl)) > 70) arc.Add((x + 0.5, y + 0.5));
                    }
                }

                if (track.Count < 40 || arc.Count < 40) { msgs.Add($"ring{i} too little ink track={track.Count} arc={arc.Count}"); continue; }
                // Centre + radius from the arc (spans >= 46 % of the circle); the track must be concentric: same radius, same band.
                var a = FitCircle(arc);
                double Rad((double X, double Y) p) => Math.Sqrt(Math.Pow(p.X - a.Cx, 2) + Math.Pow(p.Y - a.Cy, 2));
                var tr = track.Average(Rad);
                var band = (3.25 / 2) + 0.5;
                var arcIn = arc.Count(p => Math.Abs(Rad(p) - tr) <= band);
                var trackIn = track.Count(p => Math.Abs(Rad(p) - a.R) <= band);
                if (Math.Abs(tr - a.R) > 0.5 || arcIn < arc.Count * 0.95 || trackIn < track.Count * 0.95)
                    msgs.Add($"ring{i} arc=({a.Cx:F2},{a.Cy:F2},r{a.R:F2}) trackMeanR={tr:F2} arcIn={arcIn}/{arc.Count} trackIn={trackIn}/{track.Count}");
            }

            return string.Join("; ", msgs);
        });
        Assert.True(fails.Length == 0, fails);
    }

    // Rendered pixels: RAM fill top edge must follow the line column by column; frame = bar block width x43.
    // Rendered ink: upper-card bar track x-span = ref (+-1), value text right edge = bar right, RAM graph frame = bar span.
    [Theory]
    [InlineData("Info.Cpu.Card", "Info.Cpu.Temp", 313, 511)]
    [InlineData("Info.Gpu.Card", null, 593, 791)]
    [InlineData("Info.Ram.Card", "Info.Ram.Free", 871, 1069)]
    public void UpperCards_BarBlock_MatchesRefWidth(string cardId, string? valueId, int refL, int refR)
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var (l, r, textR, frame) = ui.Invoke(() =>
        {
            var root = (FrameworkElement)shot.Win.Content;
            var card = Find<FrameworkElement>(root, cardId)!;
            var bar = Walk(card).OfType<System.Windows.Controls.ProgressBar>().First();
            var bb = Bounds(bar, shot.Win);
            var y = (int)(bb.Top + (bb.Height / 2));
            var cb = Bounds(card, shot.Win);
            int bgO = ((y * shot.W) + (int)cb.Left + 12) * 4, L = int.MaxValue, R = -1;
            for (var x = (int)cb.Left + 4; x < cb.Right - 2; x++)
            {
                var o = ((y * shot.W) + x) * 4;
                if (Math.Abs(shot.Px[o] - shot.Px[bgO]) + Math.Abs(shot.Px[o + 1] - shot.Px[bgO + 1]) + Math.Abs(shot.Px[o + 2] - shot.Px[bgO + 2]) > 12) { L = Math.Min(L, x); R = Math.Max(R, x); }
            }

            var tr = -1.0;
            var vt = valueId is null ? null : Find<FrameworkElement>(root, valueId);
            if (vt is not null)
            {
                var vb = Bounds(vt, shot.Win);
                for (var yy = (int)vb.Top; yy < vb.Bottom; yy++)
                {
                    for (var x = (int)cb.Left + 4; x < cb.Right - 2; x++)
                    {
                        var o = ((yy * shot.W) + x) * 4;
                        if (Math.Abs(shot.Px[o] - shot.Px[bgO]) + Math.Abs(shot.Px[o + 1] - shot.Px[bgO + 1]) + Math.Abs(shot.Px[o + 2] - shot.Px[bgO + 2]) > 90) tr = Math.Max(tr, x + 1);
                    }
                }
            }

            var g = cardId.Contains("Ram") ? Bounds((FrameworkElement)VisualTreeHelper.GetParent(Find<FrameworkElement>(root, "Info.Ram.Graph")!), shot.Win) : default;
            return (L, R + 1, tr, g);
        });
        Assert.InRange(l, refL - 1, refL + 1);
        Assert.InRange(r, refR - 1, refR + 1);
        if (valueId is not null) Assert.InRange(textR, r - 2, r + 1); // Light face: thin last-glyph ink edge can sit 1 px inside (user font decision 2026-11-18)
        if (cardId.Contains("Ram")) Assert.InRange(frame.Right - frame.Left, (r - l) - 1, (r - l) + 1);
        if (cardId.Contains("Ram"))
        {
            // All 4 border lines of the frame (#B5A3D7) must carry ink: scan the frame edges for border colour.
            bool Ink(int x, int y) { var o = ((y * shot.W) + x) * 4; return Math.Abs(shot.Px[o + 2] - 0xB5) + Math.Abs(shot.Px[o + 1] - 0xA3) + Math.Abs(shot.Px[o] - 0xD7) < 40; }
            int fl = (int)Math.Round(frame.Left), fr = (int)Math.Round(frame.Right), ft = (int)Math.Round(frame.Top), fb = (int)Math.Round(frame.Bottom), my = (ft + fb) / 2, mx = (fl + fr) / 2;
            Assert.True(Ink(fl, my), "left border"); Assert.True(Ink(fr - 1, my), "right border");
            Assert.True(Ink(mx, ft), "top border"); Assert.True(Ink(mx, fb - 1), "bottom border");
        }
    }

    [Fact]
    public void RamGraph_RenderedInk_FillFollowsLine()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var (gb, frame, bad, tried) = ui.Invoke(() =>
        {
            var root = (FrameworkElement)shot.Win.Content;
            var g = Find<FrameworkElement>(root, "Info.Ram.Graph")!;
            var fr = Bounds((FrameworkElement)VisualTreeHelper.GetParent(g), shot.Win);
            var gb = Bounds(g, shot.Win);
            int bad = 0, tried = 0;
            for (var x = (int)Math.Ceiling(gb.Left) + 1; x < gb.Right - 1; x++)
            {
                int line = -1, fill = -1;
                var minG = 256;
                for (var y = (int)gb.Top; y < gb.Bottom; y++)
                {
                    var o = ((y * shot.W) + x) * 4;
                    int r = shot.Px[o + 2], gg = shot.Px[o + 1], bl = shot.Px[o];
                    if (gg < minG - 4 && gg < 0xE6) { minG = gg; line = y; } // darkest-green row = line centre (AA blended)
                    if (fill < 0 && Math.Abs(r - 0xEA) + Math.Abs(gg - 0xEA) + Math.Abs(bl - 0xF4) < 8) fill = y;
                }

                if (line < 0 || line > gb.Bottom - 4) continue; // too little fill below the line to see
                tried++;
                if (fill < 0 || fill - line is < -1 or > 3) bad++; // line row + its AA row sit above the first pure fill row
            }

            return (gb, fr, bad, tried);
        });
        Assert.InRange(frame.Width, 197.5, 198.5);
        Assert.InRange(frame.Height, 42.5, 43.5);
        Assert.True(tried > 100, $"line columns {tried} gb={gb}");
        Assert.True(bad <= tried * 0.03, $"fill top differs from line in {bad}/{tried} columns");
    }

    // Rendered pixels: the network graph frame (navy border) measured as ink must be 219x82 at ref x304,y635 (+-1 px).
    [Fact]
    public void NetGraph_RenderedInk_FrameMatchesRef()
    {
        using var ui = new UiSession();
        var shot = Render(ui);
        var (l, t, r, b) = ui.Invoke(() =>
        {
            var g = Find<FrameworkElement>((FrameworkElement)shot.Win.Content, "Info.Net.Graph")!;
            var fb = Bounds((FrameworkElement)VisualTreeHelper.GetParent(g), shot.Win);
            int L = int.MaxValue, T = int.MaxValue, R = -1, B = -1;
            for (var y = (int)fb.Top - 6; y < fb.Bottom + 6; y++)
            {
                for (var x = (int)fb.Left - 6; x < fb.Right + 6; x++)
                {
                    var o = ((y * shot.W) + x) * 4;
                    int rr = shot.Px[o + 2], gg = shot.Px[o + 1], bl = shot.Px[o];
                    if (bl - rr < 40 || rr > 0x90) continue; // navy-ish border ink only
                    L = Math.Min(L, x); T = Math.Min(T, y); R = Math.Max(R, x); B = Math.Max(B, y);
                }
            }

            return (L, T, R + 1, B + 1);
        });
        Assert.InRange(r - l, 218, 220);
        Assert.InRange(b - t, 81, 84);
        Assert.InRange(l, 303, 305);
        Assert.InRange(t, 634, 636);
    }

    private static double Canvas_Left(UIElement e) => System.Windows.Controls.Canvas.GetLeft(e);

    private static double Canvas_Top(UIElement e) => System.Windows.Controls.Canvas.GetTop(e);

    private sealed class Src : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _o = new();

        public Src() { }

        public Src(string cpu, string gpu, int ramGb) { _o["cpu.model|"] = cpu; _o["gpu.model|"] = gpu; _o["ram.total.gb|"] = ramGb; _o["ram.total|"] = (ramGb * 1024) - 1; }

        private static readonly Dictionary<string, object?> V = new()
        {
            ["cpu.model|"] = "AMD Ryzen 7 7700", ["cpu.load|"] = 47, ["cpu.temp|"] = 47, ["cpu.clock|"] = 4136, ["cpu.fan|"] = 1161,
            ["gpu.model|"] = "NVIDIA GeForce RTX 4080 SUPER", ["gpu.load|"] = 12, ["gpu.temp|"] = 31, ["gpu.clock|"] = 2595, ["gpu.fan|"] = 1301,
            ["ram.total|"] = 63122, ["ram.total.gb|"] = 64, ["ram.load|"] = 40, ["ram.free|"] = 37687, ["ram.used|"] = 25435,
            ["net.up|"] = 4, ["net.down|"] = 10,
            ["disk.volume.used|C"] = 46, ["disk.volume.used|D"] = 52, ["disk.volume.used|X"] = 76, ["disk.temp|1"] = 37, ["disk.activity|1"] = 5,
            ["cpu.power|"] = 27, ["cpu.voltage|"] = 1.21, ["gpu.power|"] = 58, ["gpu.voltage|"] = 1.01,
        };

        public IReadOnlyList<string> FixedDrives => new[] { "C", "D", "X" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => _o.TryGetValue(key + "|" + sub, out var o) ? o : V.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
            Enumerable.Range(0, 60).Select(i => (object?)((key == "ram.load" ? 6 : 1) * (1 + (9 * Math.Exp(-Math.Pow((i - 38) / 5.0, 2))) + ((i * 7) % 5 * 0.3)))).ToArray(); // RAM x6 so the chart has visible amplitude
    }
}
