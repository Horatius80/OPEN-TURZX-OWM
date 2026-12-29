// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T437: value sweep 0/50/100 % of each bar/ring binding range through the T391 preview path
// (PreviewRenderer + TelemetrySampleSource Fake, TelemetrySampleSource.SetOverride at TelemetrySampleSource.cs:134).
// Measures the fill in the element box: bar = along-axis extent of fill-coloured pixels; ring = swept degrees
// of fill-coloured pixels sampled on the mid radius. Charts e063/e066 (T442): constant history via TelemetrySampleSource.SetHistoryOverride; plotted height in the box middle column.
// Writes work/shots/T437-<element id>-<pct>.png and T437-measure-<key>.tsv into OPENTURZX_SCREENSHOT_DIR.
[Trait("Category", "Screenshots")]
public class T437ValueSweepShotTests
{
    private const string ShotEnv = "OPENTURZX_SCREENSHOT_DIR";
    private const string ThemeEnv = "OPENTURZX_T391_THEME";
    private const string DefaultTheme = @"X:\Claude\03-work\projects\open-turzx-owm\scratch\t266-conv\owner.otheme";
    private static readonly int[] Pcts = { 0, 50, 100 };
    private const int ChannelTolerance = 8;

    // Key = RenderDataKey.For(binding) (OpenThemeRenderer.cs:47). expectedMax = authored max from the T393 audit NEXT
    // (outputs/notes/T393-position-audit.md:119: power max 500, fans max 8000, DRVLOAD 0..100); null = take binding range as-is.
    // TelemetryCatalogue.cs:33 (CPUPWR 0..1000), :66 (CASEFAN1 0..1000) are catalogue ranges, not the authored theme bindings.
    public static IEnumerable<object[]> Elements() => new List<object[]>
    {
        new object[] { "DRVLOAD|C", 100.0 },
        new object[] { "DRVLOAD|D", 100.0 },
        new object[] { "DRVLOAD|E", 100.0 },
        new object[] { "DRVLOAD|F", 100.0 },
        new object[] { "DRVLOAD|G", 100.0 },
        new object[] { "DRVLOAD|X", 100.0 },
        new object[] { "Volume", 0.0 },          // e019 bar; TelemetryCatalogue.cs:76 range 0..250
        new object[] { "CPUPWR", 500.0 },        // e023 bar
        new object[] { "GPUPWR", 500.0 },        // e027 bar; TelemetryCatalogue.cs:41
        new object[] { "CPULOAD", 0.0 },         // e032 ring; TelemetryCatalogue.cs:29
        new object[] { "CPUTEMP", 0.0 },         // e036 ring; TelemetryCatalogue.cs:30
        new object[] { "GPUTEMP", 0.0 },         // e043 ring
        new object[] { "CPUFAN", 8000.0 },        // e039 ring
        new object[] { "GPUFAN", 8000.0 },        // e046 ring
        new object[] { "CASEFAN1", 8000.0 },      // e049 ring
        new object[] { "CASEFAN2", 8000.0 },      // e052 ring
    };

    [Theory]
    [MemberData(nameof(Elements))]
    public void Fill_grows_with_value_0_50_100(string key, double expectedMax)
    {
        string dir = ShotDir();
        string themePath = Environment.GetEnvironmentVariable(ThemeEnv) is { Length: > 0 } env ? env : DefaultTheme;
        Assert.True(File.Exists(themePath), $"T437 theme not found: {themePath}");

        OpenThemeDocument doc;
        using (var zip = File.OpenRead(themePath))
            doc = OpenThemeLoader.Load(zip);

        var targets = doc.Elements
            .Where(e => (e is OpenBarElement || e is OpenRingElement) && e.Binding is not null
                        && RenderDataKey.For(e.Binding) == key)
            .ToList();
        Assert.NotEmpty(targets);

        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        using var text = new WpfTextRasterizer();
        var renderer = new PreviewRenderer(new WicImageDecoder(), text);
        var tsv = new StringBuilder("id\tkey\tpct\tvalue\tfill\tunit\tpng\n");

        foreach (OpenElement el in targets)
        {
            OpenBinding b = el.Binding!;
            if (expectedMax > 0)
                Assert.Equal(expectedMax, b.Max);
            Assert.True(b.Max > b.Min, $"T437 {el.Id} {key}: binding range empty ({b.Min}..{b.Max}).");

            uint[] fills = FillColours(el);
            var fill = new double[Pcts.Length];
            for (int i = 0; i < Pcts.Length; i++)
            {
                double v = b.Min + (b.Max - b.Min) * Pcts[i] / 100.0;
                data.SetOverride(key, v);
                Bgra32Image img = renderer.Render(doc, data, data.T.DateTime);
                fill[i] = el is OpenBarElement bar ? BarExtent(bar, img, fills) : RingDegrees((OpenRingElement)el, img, fills);
                string unit = el is OpenBarElement ? "px" : "deg";
                string png = Path.Combine(dir, $"T437-{el.Id}-{Pcts[i]}.png");
                SavePng(img, png);
                Assert.True(new FileInfo(png).Length > 0, $"T437 {el.Id}: PNG empty: {png}");
                tsv.Append($"{el.Id}\t{key}\t{Pcts[i]}\t{v:0.###}\t{fill[i]:0.##}\t{unit}\t{png}\n");
            }

            File.WriteAllText(Path.Combine(dir, $"T437-measure-{key.Replace('|', '_')}.tsv"), tsv.ToString());

            // Direction: a bar/ring with Invert shrinks as the value rises; otherwise fill must grow strictly.
            string msg = $"T437 {el.Id} {key}: fill 0/50/100 = {fill[0]:0.##}/{fill[1]:0.##}/{fill[2]:0.##}";
            Assert.True(fill[2] > 0, msg + " (no fill pixels at 100 %: colour/bbox harness problem)");
            if (b.Invert)
                Assert.True(fill[0] > fill[1] && fill[1] > fill[2], msg + " expected strictly decreasing (Invert)");
            else
                Assert.True(fill[0] < fill[1] && fill[1] < fill[2], msg + " expected strictly increasing");
        }
    }

    public static IEnumerable<object[]> Charts() => new List<object[]>
    {
        new object[] { "UPSPEED" },       // e063
        new object[] { "DOWNDSPEED" },    // e066
    };

    [Theory]
    [MemberData(nameof(Charts))]
    public void Chart_height_grows_with_constant_history_0_50_100(string key)
    {
        string dir = ShotDir();
        string themePath = Environment.GetEnvironmentVariable(ThemeEnv) is { Length: > 0 } env ? env : DefaultTheme;
        Assert.True(File.Exists(themePath), $"T437 theme not found: {themePath}");
        OpenThemeDocument doc;
        using (var zip = File.OpenRead(themePath))
            doc = OpenThemeLoader.Load(zip);

        var charts = doc.Elements.OfType<OpenChartElement>()
            .Where(e => e.Binding is not null && RenderDataKey.For(e.Binding) == key).ToList();
        Assert.NotEmpty(charts);

        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        using var text = new WpfTextRasterizer();
        var renderer = new PreviewRenderer(new WicImageDecoder(), text);
        var tsv = new StringBuilder("id\tkey\tpct\tvalue\theight\tunit\tpng\n");
        foreach (OpenChartElement el in charts)
        {
            OpenBinding b = el.Binding!;
            Assert.True(b.Max > b.Min, $"T437 {el.Id} {key}: binding range empty ({b.Min}..{b.Max}).");
            var h = new double[Pcts.Length];
            uint[]? reference = null;
            try
            {
                for (int i = 0; i < Pcts.Length; i++)
                {
                    double v = b.Min + (b.Max - b.Min) * Pcts[i] / 100.0;
                    data.SetHistoryOverride(key, Enumerable.Repeat(v, 512).ToArray());
                    Bgra32Image img = renderer.Render(doc, data, data.T.DateTime);
                    reference ??= (uint[])img.Pixels.Clone();
                    h[i] = ChartHeight(el, img, reference);
                    string png = Path.Combine(dir, $"T437-{el.Id}-{Pcts[i]}.png");
                    SavePng(img, png);
                    Assert.True(new FileInfo(png).Length > 0, $"T437 {el.Id}: PNG empty: {png}");
                    tsv.Append($"{el.Id}\t{key}\t{Pcts[i]}\t{v:0.###}\t{h[i]:0.##}\tpx\t{png}\n");
                }
            }
            finally { data.ClearHistoryOverride(key); }

            File.WriteAllText(Path.Combine(dir, $"T437-measure-{key}.tsv"), tsv.ToString());
            string msg = $"T437 {el.Id} {key}: height 0/50/100 = {h[0]:0.##}/{h[1]:0.##}/{h[2]:0.##}";
            Assert.True(h[2] > 0, msg + " (nothing plotted at 100 %)");
            Assert.True(h[0] < h[1] && h[1] < h[2], msg + " expected strictly increasing");
            double scale = el.Scale ?? el.Height / b.Max;
            Assert.InRange(h[1], b.Max * 0.5 * scale - 2, b.Max * 0.5 * scale + 2);
            Assert.InRange(h[2], b.Max * scale - 2, b.Max * scale + 2);
        }
    }

    // Plotted height: rows in the box middle columns whose pixel differs from the 0 % reference render.
    private static double ChartHeight(OpenChartElement e, Bgra32Image img, uint[] reference)
    {
        int rows = 0;
        int x0 = e.X + e.Width / 2;
        for (int y = e.Y; y < e.Y + e.Height; y++)
        {
            bool diff = false;
            for (int x = x0; x < x0 + 2 && !diff; x++)
                for (int sh = 0; sh < 32 && !diff; sh += 8)
                {
                    int o = y * img.Width + x;
                    diff = Math.Abs((int)((img.Pixels[o] >> sh) & 0xFF) - (int)((reference[o] >> sh) & 0xFF)) > ChannelTolerance;
                }
            if (diff) rows++;
        }
        return rows;
    }

    // Fill colour(s): FillColor, plus Gradient.To when a gradient is authored (bar/ring gradient end colour).
    private static uint[] FillColours(OpenElement el)
    {
        string? fillHex = el switch
        {
            OpenBarElement bar => bar.FillColor,
            OpenRingElement ring => ring.FillColor,
            _ => null,
        };
        Assert.False(string.IsNullOrWhiteSpace(fillHex), $"T437 {el.Id}: no FillColor.");
        var list = new List<uint> { ParseArgb(fillHex!) };
        var gradient = el is OpenBarElement gb ? gb.Gradient : ((OpenRingElement)el).Gradient;
        if (gradient is not null) list.Add(ParseArgb(gradient.To));
        return list.ToArray();
    }

    // Raster.ParseColour rule (Core/Render/Raster.cs:11-16): #RRGGBB -> opaque, #AARRGGBB kept. Core internals are not visible here.
    private static uint ParseArgb(string s)
    {
        string h = s.StartsWith('#') ? s[1..] : s;
        uint v = uint.Parse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        return h.Length <= 6 ? 0xFF000000u | v : v;
    }

    private static bool IsFill(uint px, uint[] fills)
    {
        foreach (uint f in fills)
        {
            int dr = (int)((px >> 16) & 0xFF) - (int)((f >> 16) & 0xFF);
            int dg = (int)((px >> 8) & 0xFF) - (int)((f >> 8) & 0xFF);
            int db = (int)(px & 0xFF) - (int)(f & 0xFF);
            if (Math.Abs(dr) <= ChannelTolerance && Math.Abs(dg) <= ChannelTolerance && Math.Abs(db) <= ChannelTolerance)
                return true;
        }
        return false;
    }

    // Bar: fill length in px = number of along-axis columns/rows (inside the bar box) holding a fill-coloured pixel.
    // Extent (max - min + 1) is used; anchor check: ltr fill starts at index 0, rtl fill ends at Length-1.
    private static double BarExtent(OpenBarElement bar, Bgra32Image img, uint[] fills)
    {
        bool horiz = bar.Direction is "ltr" or "rtl";
        int boxW = horiz ? bar.Length : bar.Thickness, boxH = horiz ? bar.Thickness : bar.Length;
        int lo = int.MaxValue, hi = -1;
        for (int ly = 0; ly < boxH; ly++)
        {
            int py = bar.Y + ly;
            if (py < 0 || py >= img.Height) continue;
            for (int lx = 0; lx < boxW; lx++)
            {
                int px = bar.X + lx;
                if (px < 0 || px >= img.Width) continue;
                if (!IsFill(img.GetPixel(px, py), fills)) continue;
                int along = horiz ? lx : ly;
                if (along < lo) lo = along;
                if (along > hi) hi = along;
            }
        }
        return hi < 0 ? 0 : hi - lo + 1;
    }

    // Ring: swept degrees = 0.5 deg steps around the mid radius (RingRenderer.cs:17-19 centre = X + Diameter/2) that hit fill colour.
    private static double RingDegrees(OpenRingElement ring, Bgra32Image img, uint[] fills)
    {
        double radius = ring.Diameter / 2.0;
        double cx = ring.X + radius, cy = ring.Y + radius;
        int hits = 0;
        for (double deg = 0; deg < 360; deg += 0.5)
        {
            double rad = deg * Math.PI / 180.0;
            int px = (int)Math.Floor(cx + radius * Math.Cos(rad));
            int py = (int)Math.Floor(cy + radius * Math.Sin(rad));
            if (px < 0 || py < 0 || px >= img.Width || py >= img.Height) continue;
            if (IsFill(img.GetPixel(px, py), fills)) hits++;
        }
        return hits * 0.5;
    }

    private static void SavePng(Bgra32Image img, string path)
    {
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, img.Pixels, img.Width * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static string ShotDir()
    {
        var dir = Environment.GetEnvironmentVariable(ShotEnv);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Screenshot renderer is on-demand only: set {ShotEnv} to an absolute output directory.");
        Assert.True(Path.IsPathRooted(dir), $"{ShotEnv} must be an absolute path.");
        Directory.CreateDirectory(dir!);
        return dir!;
    }
}
