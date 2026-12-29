// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// RED (dark theme): Views\InfoView.xaml hardcodes light colours (page Background, card bodies, meter track),
// so the Info page ignores ThemeMode.Dark. Rendered pixels are sampled from a RenderTargetBitmap of the
// off-screen InfoView (UiSession, ShowActivated=false, Left/Top=-32000). No input APIs, no screen capture.
[Collection("Views")]
public class InfoDarkThemeTests
{
    public enum Spot { PageBackground, CpuCardBody, SysCardBody, BarTrack }

    private const string CpuCardId = "Info.Cpu.Card";
    private const string SysCardId = "Info.Sys.Card";
    private static readonly string[] CardIds = { "Info.Cpu.Card", "Info.Gpu.Card", "Info.Ram.Card", "Info.Net.Card", "Info.Sys.Card" };

    [Theory]
    [InlineData(Spot.PageBackground)]
    [InlineData(Spot.CpuCardBody)]
    [InlineData(Spot.SysCardBody)]
    [InlineData(Spot.BarTrack)]
    public void Dark_InfoPage_RendersDarkSurface(Spot spot)
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => Take(ui, ThemeMode.Dark, spot));

        Assert.True(s.Valid, s.Note);
        double lum = Luminance(s.Pixel);
        Assert.True(lum < 0.2,
            $"{s.Target}: rendered {Hex(s.Pixel)} luminance {lum:F3}, expected < 0.2 in dark theme (InfoView.xaml hardcoded light colour).");
    }

    [Theory]
    [InlineData(Spot.PageBackground, 0xFF, 0xFF, 0xFF, 0xFF)]
    [InlineData(Spot.CpuCardBody, 0xFF, 0xF3, 0xF5, 0xFA)]
    [InlineData(Spot.SysCardBody, 0xFF, 0xF3, 0xF5, 0xFA)]
    [InlineData(Spot.BarTrack, 0xFF, 0xFF, 0xFF, 0xFF)]
    public void Light_InfoPage_KeepsCurrentColour(Spot spot, int a, int r, int g, int b)
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => Take(ui, ThemeMode.Light, spot));

        Assert.True(s.Valid, s.Note);
        Assert.InRange((int)s.Pixel.A, a - 3, a + 3);
        Assert.InRange((int)s.Pixel.R, r - 3, r + 3);
        Assert.InRange((int)s.Pixel.G, g - 3, g + 3);
        Assert.InRange((int)s.Pixel.B, b - 3, b + 3);
    }

    // ---- S28 dark palette A (docs/specs/S28-dark-palette.md). Rendered pixels, +-3 per channel. RED until Dark.xaml/InfoView.xaml follow the palette. ----

    [Fact]
    public void S28_Dark_PageBackground_Is202020()
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => Take(ui, ThemeMode.Dark, Spot.PageBackground));
        AssertRgb(s, "202020");
    }

    [Fact]
    public void S28_Dark_CpuCardBody_Is2B2B2B()
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => Take(ui, ThemeMode.Dark, Spot.CpuCardBody));
        AssertRgb(s, "2B2B2B");
    }

    [Fact]
    public void S28_Dark_CpuBarTrack_Is262626()
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => Take(ui, ThemeMode.Dark, Spot.BarTrack));
        AssertRgb(s, "262626");
    }

    [Theory]
    [InlineData("Info.Cpu.Card", "244479")]
    [InlineData("Info.Gpu.Card", "46487E")]
    [InlineData("Info.Ram.Card", "644B82")]
    [InlineData("Info.Sys.Card", "154277")]
    [InlineData("Info.Data.Card", "154277")]
    public void S28_Dark_CardHeaderStrip_Fill(string cardId, string hex)
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => StripSample(ui, cardId, cardId + " header strip"));
        Assert.True(s.Valid, s.Note); // header Border must be located before the palette assert
        AssertRgb(s, hex);
    }

    [Theory]
    [InlineData("Info.Cpu.Temp")]
    [InlineData("Info.Gpu.Temp")]
    [InlineData("Info.Ram.Used")]
    public void S28_Dark_ValueText_InkIsSoftGreyNotWhite(string valueId)
    {
        using var ui = new UiSession();
        var scan = ui.Invoke(() => ValueInk(ui, valueId));
        Assert.True(scan.Note is null, scan.Note);
        Assert.True(scan.InkPixels > 0, $"{valueId}: no ink pixels rendered, scan is vacuous.");
        Assert.True(scan.Brightest <= 0xDC,
            $"{valueId}: brightest ink channel {scan.Brightest:X2}, expected <= DC (S28 value ink D6D6D6, never pure white).");
    }

    [Fact]
    public void S28_Dark_DataRowLabel_ContrastOnCardBodyAtLeast4_5()
    {
        using var ui = new UiSession();
        var (fg, note) = ui.Invoke(() => DataRowLabelInk(ui));
        Assert.True(note is null, note);
        double ratio = Contrast(fg, Color.FromRgb(0x2B, 0x2B, 0x2B));
        Assert.True(ratio >= 4.5,
            $"DATA row label {Hex(fg)} on 2B2B2B contrast {ratio:F2}, expected >= 4.5 (S28 D6D6D6 text).");
    }

    // RED (S28 SYSTEM card): disk letter labels (C:/ D:/ X:/ above the rings) are dim blue 1A5091 on the 2B2B2B card body.
    [Fact]
    public void S28_Dark_SysDiskLabel_ContrastOnCardBodyAtLeast4_5()
    {
        using var ui = new UiSession();
        var (fg, note) = ui.Invoke(() => DiskLetterInk(ui));
        Assert.True(note is null, note);
        double ratio = Contrast(fg, Color.FromRgb(0x2B, 0x2B, 0x2B));
        Assert.True(ratio >= 4.5,
            $"SYSTEM disk letter label {Hex(fg)} on 2B2B2B contrast {ratio:F2}, expected >= 4.5 (S28 dark: label ink must be light, not 1A5091).");
    }

    [Fact]
    public void S28_Dark_SitDiskRingTrack_Is3C3C3C()
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => RingSample(ui, "Info.Sys.Disk1.Ring"));
        AssertRgb(s, "3C3C3C");
    }

    [Fact]
    public void S28_Dark_SitDiskRing_InnerFill_Is2B2B2B()
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => RingCentreSample(ui, ThemeMode.Dark, "Info.Sys.Disk1.Ring"));
        AssertRgb(s, "2B2B2B");
    }

    [Fact]
    public void Light_SitDiskRing_InnerFill_KeepsCurrentFAFAFA()
    {
        using var ui = new UiSession();
        var s = ui.Invoke(() => RingCentreSample(ui, ThemeMode.Light, "Info.Sys.Disk1.Ring"));
        AssertRgb(s, "FAFAFA");
    }

    // ---- S28 helpers ----

    private static void AssertRgb(Sample s, string hex)
    {
        Assert.True(s.Valid, s.Note);
        int v = Convert.ToInt32(hex, 16);
        int r = (v >> 16) & 0xFF, g = (v >> 8) & 0xFF, b = v & 0xFF;
        Assert.True(Math.Abs(s.Pixel.R - r) <= 3 && Math.Abs(s.Pixel.G - g) <= 3 && Math.Abs(s.Pixel.B - b) <= 3,
            $"{s.Target}: rendered {Hex(s.Pixel)}, expected #{hex} +-3 per channel (S28 dark palette A).");
    }

    private static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static (Window w, FrameworkElement root) BuildInfo(UiSession ui, ThemeMode mode)
    {
        var vm = new InfoViewModel(new InfoSample(), new NoTick());
        vm.Refresh();
        var w = ui.ShowOffscreen(() => MakeWindow(vm, mode));
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        root.UpdateLayout();
        return (w, root);
    }

    private static Sample StripSample(UiSession ui, string cardId, string target)
    {
        var (w, root) = BuildInfo(ui, ThemeMode.Dark);
        var card = Find(w, cardId);
        if (card is null) return new Sample(target, default, false, cardId + " missing");
        // Locate the header by its title: the StripTitle TextBlock (Tag per InfoView.xaml Info.StripTitle), then the
        // nearest ancestor Border whose Height is the Info.Strip height (42). No ReferenceEquals on the style object.
        var title = FindAll<TextBlock>(card).FirstOrDefault(t => Equals(t.Tag, "StripTitle"));
        Border? strip = null;
        if (title is not null)
        {
            for (DependencyObject? d = VisualTreeHelper.GetParent(title); d is not null && strip is null; d = VisualTreeHelper.GetParent(d))
                if (d is Border b && b.Height == 42) strip = b;
            if (strip is null) return new Sample(target, default, false, "header Border (Height 42) not found above StripTitle in " + cardId);
        }
        else
        {
            // Hero card (CPU/GPU/RAM): no StripTitle. The header is the top-rounded Border (CornerRadius 10,10,0,0) that wraps the Tag="Hero" TextBlock.
            var hero = FindAll<TextBlock>(card).FirstOrDefault(t => Equals(t.Tag, "Hero"));
            if (hero is null) return new Sample(target, default, false, "neither StripTitle nor Tag=Hero TextBlock under " + cardId);
            for (DependencyObject? d = VisualTreeHelper.GetParent(hero); d is not null && strip is null; d = VisualTreeHelper.GetParent(d))
                if (d is Border b && b.CornerRadius.TopLeft == 10 && b.CornerRadius.TopRight == 10) strip = b;
            if (strip is null) return new Sample(target, default, false, "hero header Border (CornerRadius 10,10,0,0) not found above Tag=Hero in " + cardId);
        }
        var p = strip.TransformToAncestor(root).Transform(new Point(strip.ActualWidth - 4, strip.ActualHeight / 2));
        return Render(root, p, target, null);
    }

    private static Sample RingSample(UiSession ui, string ringId)
    {
        var (w, root) = BuildInfo(ui, ThemeMode.Dark);
        var ring = Find(w, ringId);
        if (ring is null) return new Sample(ringId, default, false, ringId + " missing");
        // Left 9 o'clock stroke of the track (centre-line radius 23.875, thickness 3.25); disk 1 arc (46 %) does not reach it.
        var p = ring.TransformToAncestor(root).Transform(new Point(1.5, ring.ActualHeight / 2));
        return Render(root, p, "SIT disk ring track", null);
    }

    // Inside the disk, 15 px above the centre: the centre itself is covered by the UsedText percentage label (InfoView.xaml.cs pct TextBlock).
    // Radius 15 is inside the arc/track band (centre-line radius ~23.9), so only the inner fill is sampled.
    private static Sample RingCentreSample(UiSession ui, ThemeMode mode, string ringId)
    {
        var (w, root) = BuildInfo(ui, mode);
        var ring = Find(w, ringId);
        if (ring is null) return new Sample(ringId, default, false, ringId + " missing");
        var p = ring.TransformToAncestor(root).Transform(new Point(ring.ActualWidth / 2, ring.ActualHeight / 2 - 15));
        return Render(root, p, "SIT disk ring inner fill (" + mode + ")", null);
    }

    private sealed record InkScan(int Brightest, int InkPixels, string? Note);

    private static InkScan ValueInk(UiSession ui, string id)
    {
        var (w, root) = BuildInfo(ui, ThemeMode.Dark);
        var el = Find(w, id);
        if (el is null) return new InkScan(0, 0, id + " missing");
        var r = RectIn(el, root);
        int W = (int)Math.Ceiling(root.ActualWidth), H = (int)Math.Ceiling(root.ActualHeight);
        var bmp = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        int stride = W * 4;
        var buf = new byte[stride * H];
        bmp.CopyPixels(buf, stride, 0);
        int x0 = Math.Max(0, (int)Math.Floor(r.Left)), x1 = Math.Min(W, (int)Math.Ceiling(r.Right));
        int y0 = Math.Max(0, (int)Math.Floor(r.Top)), y1 = Math.Min(H, (int)Math.Ceiling(r.Bottom));
        int brightest = 0, ink = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = y * stride + x * 4;
                int m = Math.Max(buf[i + 2], Math.Max(buf[i + 1], buf[i]));
                if (m > 0x40) ink++;
                brightest = Math.Max(brightest, m);
            }
        return new InkScan(brightest, ink, null);
    }

    private static (Color fg, string? note) DataRowLabelInk(UiSession ui)
    {
        var (w, _) = BuildInfo(ui, ThemeMode.Dark);
        var row = Find(w, "Info.Data.Row1");
        if (row is null) return (default, "Info.Data.Row1 missing");
        var tb = FindAll<TextBlock>(row).FirstOrDefault();
        if (tb is null) return (default, "no TextBlock under Info.Data.Row1");
        if (tb.Foreground is not SolidColorBrush br) return (default, "DATA label foreground is not a solid brush");
        return (br.Color, null);
    }


    private static (Color fg, string? note) DiskLetterInk(UiSession ui)
    {
        var (w, _) = BuildInfo(ui, ThemeMode.Dark);
        var card = Find(w, SysCardId);
        if (card is null) return (default, SysCardId + " missing");
        // Disk letter labels are built in code as "<drive>:/" (InfoView.xaml.cs ring cell, letter TextBlock).
        var letter = FindAll<TextBlock>(card).FirstOrDefault(t => t.Text is { Length: 3 } s && char.IsLetter(s[0]) && s[1] == ':' && s[2] == '/');
        if (letter is null) return (default, "no disk letter label (C:/ D:/ X:/) under " + SysCardId);
        if (letter.Foreground is not SolidColorBrush br) return (default, "disk letter label foreground is not a solid brush");
        return (br.Color, null);
    }

    private sealed record Sample(string Target, Color Pixel, bool Valid, string Note);

    private static Sample Take(UiSession ui, ThemeMode mode, Spot spot)
    {
        var vm = new InfoViewModel(new InfoSample(), new NoTick());
        vm.Refresh();
        var w = ui.ShowOffscreen(() => MakeWindow(vm, mode));
        w.UpdateLayout();
        var root = (FrameworkElement)w.Content;
        root.UpdateLayout();

        switch (spot)
        {
            case Spot.PageBackground:
            {
                var p = new Point(2, 2);
                bool inCard = CardIds.Select(id => Find(w, id)).OfType<FrameworkElement>()
                    .Any(c => RectIn(c, root).Contains(p));
                return Render(root, p, "page background (InfoView margin)",
                    inCard ? "sample point lies inside a card, not the page margin" : null);
            }
            case Spot.CpuCardBody:
                return CardBody(w, root, CpuCardId, "CPU card body");
            case Spot.SysCardBody:
                return CardBody(w, root, SysCardId, "SIT (Sys) card body");
            default:
            {
                var card = Find(w, CpuCardId);
                var bar = card is null ? null : FindAll<ProgressBar>(card).FirstOrDefault();
                if (bar is null) return new Sample("CPU meter track", default, false, "CPU meter ProgressBar missing");
                var p = bar.TransformToAncestor(root).Transform(new Point(bar.ActualWidth - 3, bar.ActualHeight / 2));
                string? note = bar.Value >= bar.Maximum * 0.95 ? "meter indicator covers the sampled track point" : null;
                return Render(root, p, "CPU meter bar track", note);
            }
        }
    }

    private static Sample CardBody(Window w, FrameworkElement root, string id, string target)
    {
        var card = Find(w, id);
        if (card is null) return new Sample(target, default, false, id + " missing");
        var p = card.TransformToAncestor(root).Transform(new Point(6, card.ActualHeight * 0.75));
        return Render(root, p, target, null);
    }

    private static Sample Render(FrameworkElement root, Point p, string target, string? invalid)
    {
        int w = (int)Math.Ceiling(root.ActualWidth);
        int h = (int)Math.Ceiling(root.ActualHeight);
        int x = (int)Math.Floor(p.X);
        int y = (int)Math.Floor(p.Y);
        if (invalid is null && (x < 0 || y < 0 || x >= w || y >= h))
            invalid = $"sample ({x},{y}) outside {w}x{h}";
        if (invalid is not null) return new Sample(target, default, false, invalid);

        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        // Pbgra32 byte order: B, G, R, A (alpha is 255 for opaque surfaces).
        return new Sample(target, Color.FromArgb(px[3], px[2], px[1], px[0]), true, "ok");
    }

    private static Rect RectIn(FrameworkElement c, FrameworkElement root) =>
        c.TransformToAncestor(root).TransformBounds(new Rect(0, 0, c.ActualWidth, c.ActualHeight));

    private static Window MakeWindow(InfoViewModel vm, ThemeMode mode)
    {
        var w = new Window
        {
            Width = 1200,
            Height = 900,
            ShowActivated = false,
            WindowStyle = WindowStyle.None,
            Left = -32000,
            Top = -32000,
            Content = new InfoView(vm),
        };
        OpenTurzx.App.Shell.ThemeManager.Apply(mode, w.Resources);
        return w;
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = Find(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static List<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var acc = new List<T>();
        Walk(root, acc);
        return acc;
    }

    private static void Walk<T>(DependencyObject d, List<T> acc) where T : DependencyObject
    {
        if (d is T t) acc.Add(t);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            Walk(VisualTreeHelper.GetChild(d, i), acc);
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

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    private sealed class InfoSample : IInfoTelemetrySource
    {
        private static readonly Dictionary<string, object?> V = new()
        {
            ["cpu.model|"] = "AMD Ryzen 7 7700", ["cpu.load|"] = 3, ["cpu.temp|"] = 47, ["cpu.clock|"] = 4136, ["cpu.fan|"] = 1161,
            ["gpu.model|"] = "NVIDIA GeForce RTX 4080 SUPER", ["gpu.load|"] = 0, ["gpu.temp|"] = 31, ["gpu.clock|"] = 2595, ["gpu.fan|"] = 1301,
            ["ram.total|"] = 63122, ["ram.total.gb|"] = 64, ["ram.load|"] = 40, ["ram.free|"] = 37687, ["ram.used|"] = 25435,
            ["net.up|"] = 4, ["net.down|"] = 10,
            ["disk.volume.used|C"] = 46, ["disk.volume.used|D"] = 52, ["disk.volume.used|X"] = 76, ["disk.temp|1"] = 37, ["disk.activity|1"] = 5,
            ["cpu.power|"] = 27, ["cpu.voltage|"] = 1.21, ["gpu.power|"] = 58, ["gpu.voltage|"] = 1.01,
        };

        public IReadOnlyList<string> FixedDrives => new[] { "C", "D", "X" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => V.TryGetValue(key + "|" + sub, out var v) ? v : null;
        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
