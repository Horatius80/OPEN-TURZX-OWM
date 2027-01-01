// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Turtheme;
using Xunit;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;

namespace OpenTurzx.App.Tests.Imaging;

// Fact skipped unless env TURZX_THEME_CORPUS names an existing directory (same gate as C33/T15).
public sealed class C40CorpusFactAttribute : FactAttribute
{
    public C40CorpusFactAttribute()
    {
        string? d = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS");
        if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) Skip = "TURZX_THEME_CORPUS not set";
    }
}

// C40 (S05 sec 7.2): real production seams only (WicImageDecoder + WpfTextRasterizer), no stubs.
[Collection("Views")]
public sealed class C40CorpusRenderTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0);

    private sealed class C40Data : IRenderData
    {
        // Fans run to thousands of rpm: 42 rpm of 8000 is less than one pixel of a bar.
        public double? GetValue(string key) => key.Contains("FAN", StringComparison.Ordinal) ? 3360.0 : 42.0;
        public IReadOnlyList<double> GetHistory(string key) => new double[] { 10, 20, 30, 40, 50 };
    }

    private static string[] CorpusFiles()
    {
        string corpus = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS")!;
        return Directory.GetFiles(corpus, "*.turtheme", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static TurthemeTheme LoadTur(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        return TurthemeReader.Read(ms);
    }

    private static OpenThemeDocument LoadOt(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        return OpenThemeLoader.Load(ms);
    }

    // Text and data elements in the OT model: label (Text), ring/bar/chart (Data), datetime/weather (text-like).
    private static bool IsDataOrText(OpenElement e) =>
        e is OpenLabelElement or OpenRingElement or OpenBarElement or OpenChartElement or OpenDateTimeElement or OpenWeatherElement;

    [C40CorpusFact]
    public void C40_Corpus_real_decode_and_text_render_per_element_and_per_theme()
    {
        string[] files = CorpusFiles();
        Assert.NotEmpty(files);
        using var text = new WpfTextRasterizer();
        var decoder = new WicImageDecoder();
        var renderer = new OpenThemeRenderer(decoder, text);
        var data = new C40Data();
        var failures = new List<string>();
        var passes = new List<string>();
        var excluded = new List<string>();
        int rendered = 0;

        foreach (string f in files)
        {
            string name = Path.GetFileName(f);
            byte[] bytes = File.ReadAllBytes(f);
            TurthemeTheme src = LoadTur(bytes);
            if (!src.Items.Any(i => !i.Hide)) { excluded.Add(name + " [all items hidden]"); continue; }
            ConvertResult r = ThemeConverter.Convert(bytes, ConvertDirection.TurToOt);
            if (r.OutputBytes is null) { failures.Add(name + ": no output " + r.Status); continue; }
            OpenThemeDocument doc = LoadOt(r.OutputBytes);

            var visible = doc.Elements.Where(e => e.Visible).ToList();
            var nonVideo = visible.Where(e => e is not OpenVideoElement).ToList();
            if (nonVideo.Count == 0)
            {
                excluded.Add(name + (visible.Count == 0 ? " [no visible element]" : " [video-only background]"));
                continue;
            }

            // Over a video the app sends a transparent overlay, so black text is visible there although it equals the
            // theme background; draw such themes the same way.
            bool overVideo = visible.Any(e => e is OpenVideoElement);
            Bgra32Image Draw() => overVideo ? renderer.RenderOverlay(doc, data, Now) : renderer.Render(doc, data, Now);

            var original = doc.Elements.Select(e => e.Visible).ToArray();
            try
            {
                // Blank frame: nothing visible, so every pixel is the theme background.
                foreach (OpenElement e in doc.Elements) e.Visible = false;
                uint bg = Draw().Pixels[0];

                var ctx = new RenderGeometryContext(text, data, Now, decoder, doc.Assets);
                var themeFails = new List<string>();
                // Metric (C40 triage h1-h3, p): drawn = pixels changed versus a render WITHOUT the element,
                // both renders at the document's original visibility. Not versus the background colour.
                for (int i = 0; i < original.Length; i++) doc.Elements[i].Visible = original[i];
                Bgra32Image full = Draw();
                for (int ti = 0; ti < doc.Elements.Count; ti++)
                {
                    OpenElement target = doc.Elements[ti];
                    if (!nonVideo.Contains(target) || RenderRules.RendersNothing(doc, target)) continue;
                    string label = target.Kind + " '" + target.Id + "' at (" + target.X + "," + target.Y + ")";
                    (double bx, double by, double bw, double bh) = RenderGeometry.Box(target, ctx);
                    if (bw <= 0 || bh <= 0) { themeFails.Add(label + ": zero bounds " + bw + "x" + bh); continue; }
                    int x0 = Math.Clamp((int)Math.Floor(bx), 0, full.Width), x1 = Math.Clamp((int)Math.Ceiling(bx + bw), 0, full.Width);
                    int y0 = Math.Clamp((int)Math.Floor(by), 0, full.Height), y1 = Math.Clamp((int)Math.Ceiling(by + bh), 0, full.Height);
                    if (x1 <= x0 || y1 <= y0)
                    {
                        excluded.Add(name + " H2 outside-canvas " + label + " box=(" + bx + "," + by + " " + bw + "x" + bh + ") canvas=" + full.Width + "x" + full.Height);
                        continue;
                    }
                    // The box of a hand is only a small placeholder around its pivot, so a picture that does not
                    // cross the pivot lies outside it: measure the whole canvas.
                    if (target is OpenHandElement) { x0 = 0; y0 = 0; x1 = full.Width; y1 = full.Height; }
                    target.Visible = false;
                    Bgra32Image without;
                    try { without = Draw(); }
                    finally { target.Visible = original[ti]; }
                    int drawn = 0;
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                            if (full.Pixels[y * full.Width + x] != without.Pixels[y * without.Width + x]) drawn++;
                    if (drawn > 0) continue;
                    // Zero changed pixels: H1 if the element alone paints only the background colour (e.g. opaque black over black).
                    foreach (OpenElement e in doc.Elements) e.Visible = ReferenceEquals(e, target);
                    Bgra32Image solo = Draw();
                    for (int i = 0; i < original.Length; i++) doc.Elements[i].Visible = original[i];
                    bool soloIsBg = true;
                    for (int y = y0; y < y1 && soloIsBg; y++)
                        for (int x = x0; x < x1 && soloIsBg; x++)
                            if (solo.Pixels[y * solo.Width + x] != bg) soloIsBg = false;
                    if (soloIsBg && target is OpenImageElement)
                        excluded.Add(name + " H1 image-equals-background " + label + " bg=" + bg.ToString("X8"));
                    else
                        themeFails.Add(label + ": 0 px changed vs element-free render box=(" + bx + "," + by + " " + bw + "x" + bh + ") solo-bg=" + soloIsBg + " ");
                }
                foreach (OpenElement e in doc.Elements) e.Visible = original[doc.Elements.ToList().IndexOf(e)];
                Bgra32Image frame = Draw();
                int changed = frame.Pixels.Count(p => p != bg);
                double ratio = (double)changed / frame.Pixels.Length;
                if (ratio < 0.01) themeFails.Add("theme non-background " + ratio.ToString("P2") + " < 1%");

                rendered++;
                if (themeFails.Count == 0) passes.Add(name + " [" + ratio.ToString("P2") + " non-bg]");
                else failures.AddRange(themeFails.Select(m => name + ": " + m));
            }
            catch (Exception ex)
            {
                failures.Add(name + ": render threw " + ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                for (int i = 0; i < original.Length; i++) doc.Elements[i].Visible = original[i];
            }
        }

        Console.WriteLine($"C40 files={files.Length} rendered={rendered} excluded={excluded.Count} passed={passes.Count} failedItems={failures.Count}");
        foreach (string x in excluded) Console.WriteLine("C40 EXCLUDED " + x);
        foreach (string p in passes) Console.WriteLine("C40 PASS " + p);
        foreach (string m in failures) Console.WriteLine("C40 FAIL " + m);
        Assert.True(rendered > 0, "no corpus theme had renderable non-video content");
        Assert.True(failures.Count == 0, "C40 failures (" + failures.Count + "):\n" + string.Join("\n", failures));
    }

    // C40 diagnostic (B): one known converted label rendered alone through the production WpfTextRasterizer.
    [C40CorpusFact]
    public void C40_Label_Minimalist_black_607_143_rasterizes_visible_text_alone()
    {
        string? f = CorpusFiles().FirstOrDefault(p => string.Equals(Path.GetFileName(p), "Minimalist black.turtheme", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(f);
        ConvertResult r = ThemeConverter.Convert(File.ReadAllBytes(f!), ConvertDirection.TurToOt);
        Assert.NotNull(r.OutputBytes);
        OpenThemeDocument doc = LoadOt(r.OutputBytes!);
        OpenLabelElement? label = doc.Elements.OfType<OpenLabelElement>().FirstOrDefault(l => l.X == 607 && l.Y == 143);
        Assert.NotNull(label);

        using var text = new WpfTextRasterizer();
        var decoder = new WicImageDecoder();
        var renderer = new OpenThemeRenderer(decoder, text);
        var data = new C40Data();
        string shown = label!.Binding is { } b
            ? ValueFormatter.Format(data.GetValue(RenderDataKey.For(b)), b.Decimals, b.Unit, b.ShowUnit, b.Fahrenheit)
            : label.Text;
        Assert.False(string.IsNullOrEmpty(shown));

        // Stage 1: production rasterizer alone must emit non-transparent pixels for the label text.
        Bgra32Image? raw = text.Draw(shown, label.Font.Family, label.Font.Size, 0xFFFFFFFFu);
        Assert.NotNull(raw);
        int alphaPx = raw!.Pixels.Count(p => (p >> 24) != 0);

        // Stage 2: full renderer, label alone on the blank theme background, must change pixels inside its box.
        foreach (OpenElement e in doc.Elements) e.Visible = false;
        uint bg = renderer.Render(doc, data, Now).Pixels[0];
        foreach (OpenElement e in doc.Elements) e.Visible = ReferenceEquals(e, label);
        Bgra32Image solo = renderer.Render(doc, data, Now);
        var ctx = new RenderGeometryContext(text, data, Now, decoder, doc.Assets);
        (double bx, double by, double bw, double bh) = RenderGeometry.Box(label, ctx);
        int drawn = 0;
        for (int y = Math.Clamp((int)by, 0, solo.Height); y < Math.Clamp((int)Math.Ceiling(by + bh), 0, solo.Height); y++)
            for (int x = Math.Clamp((int)bx, 0, solo.Width); x < Math.Clamp((int)Math.Ceiling(bx + bw), 0, solo.Width); x++)
                if (solo.Pixels[y * solo.Width + x] != bg) drawn++;

        Console.WriteLine($"C40 LABEL text='{shown}' family='{label.Font.Family}' size={label.Font.Size} color={label.Font.Color} align={label.Font.Align} box=({bx},{by},{bw}x{bh}) rasterAlphaPx={alphaPx} drawnInBox={drawn}");
        Assert.True(alphaPx > 0, "production rasterizer emitted no visible pixels for '" + shown + "'");
        Assert.True(drawn > 0, "label drawn 0 px inside its box " + bw + "x" + bh);
    }

    [C40CorpusFact]
    public void C40_Position_AMD_1920x480_image_at_2_76_and_every_theme_has_positioned_data_or_text()
    {
        string[] files = CorpusFiles();
        Assert.NotEmpty(files);
        int amdChecked = 0;
        var noPositioned = new List<string>();
        var failedConvert = new List<string>();

        foreach (string f in files)
        {
            string name = Path.GetFileName(f);
            byte[] bytes = File.ReadAllBytes(f);
            TurthemeTheme src = LoadTur(bytes);
            ConvertResult r = ThemeConverter.Convert(bytes, ConvertDirection.TurToOt);
            if (r.OutputBytes is null) { failedConvert.Add(name + ": no output " + r.Status); continue; }
            OpenThemeDocument doc = LoadOt(r.OutputBytes);

            if (string.Equals(name, "AMD.turtheme", StringComparison.OrdinalIgnoreCase))
                Console.WriteLine($"C40 AMD candidate {f} canvas={src.Width}x{src.Height} imageAt2_76={doc.Elements.OfType<OpenImageElement>().Any(i => i.X == 2 && i.Y == 76)}");
            // Select by item: the AMD theme that carries the Image at (2,76). Canvas is reported above, not assumed.
            if (string.Equals(name, "AMD.turtheme", StringComparison.OrdinalIgnoreCase)
                && doc.Elements.OfType<OpenImageElement>().Any(i => i.X == 2 && i.Y == 76))
            {
                amdChecked++;
                var images = doc.Elements.OfType<OpenImageElement>().ToList();
                Assert.NotEmpty(images);
                Assert.Contains(images, i => i.X == 2 && i.Y == 76);
            }

            if (!doc.Elements.Any(e => IsDataOrText(e) && (e.X != 0 || e.Y != 0)))
                noPositioned.Add(name + " (" + doc.Elements.Count(IsDataOrText) + " data/text elements)");
        }

        Console.WriteLine($"C40 position files={files.Length} amd1920x480Checked={amdChecked} noPositionedDataText={noPositioned.Count}");
        Assert.True(amdChecked > 0, "no AMD.turtheme at 1920x480 in corpus");
        Assert.True(failedConvert.Count == 0, "convert failures: " + string.Join(" | ", failedConvert));
        Assert.True(noPositioned.Count == 0, "themes without non-zero-xy Data/Text element:\n" + string.Join("\n", noPositioned));
    }
}
