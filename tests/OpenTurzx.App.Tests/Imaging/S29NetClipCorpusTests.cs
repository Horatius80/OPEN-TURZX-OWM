// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Turtheme;
using Xunit;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;

namespace OpenTurzx.App.Tests.Imaging;

// S29 clip report (spec docs/specs/S29-net-units.md lines 25 + 30): corpus net up/down labels rendered in
// Bytes and Bits mode with worst-case values, measured through the production WpfTextRasterizer.
// REPORT ONLY: text overflowing its element width is written to summary.txt, never a failure (CEO/user decides).
// Gate = C40CorpusFactAttribute (skipped unless TURZX_THEME_CORPUS names an existing directory).
[Collection("Views")]
public sealed class S29NetClipCorpusTests
{
    private static readonly DateTime Now = new(2026, 11, 19, 12, 0, 0);

    // Worst case per mode. RenderGeometry feeds NetRate.Scale with KiB/s:
    //   Bytes: 999.9 * 1024 KiB/s -> "999.9 MiB/s"
    //   Bits : 999.9 Mb/s = 999900 kb/s = 999900 * 1000 / 8192 KiB/s -> "999.9 Mb/s"
    private static readonly (string Name, NetUnitMode Mode, double Kib)[] Modes =
    {
        ("Bytes", NetUnitMode.Bytes, 999.9 * 1024.0),
        ("Bits", NetUnitMode.Bits, 999900.0 * 1000.0 / 8192.0),
    };

    private sealed class WorstNetData : IRenderData
    {
        private readonly double _kib;
        public WorstNetData(double kib) => _kib = kib;
        public double? GetValue(string key) => _kib;
        public IReadOnlyList<double> GetHistory(string key) => new double[] { _kib, _kib, _kib };
    }

    private static string[] CorpusFiles()
    {
        string corpus = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS")!;
        return Directory.GetFiles(corpus, "*.turtheme", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Output folder: <repo>\work\s29-clip (work/ is git-ignored). Repo root = first ancestor holding a .sln.
    private static string OutputDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.EnumerateFiles(dir, "*.sln").Any())
            dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Path.Combine(dir!, "work", "s29-clip");
    }

    private static bool IsNetLabel(OpenElement e) =>
        e is OpenLabelElement { Binding: { } b } && TelemetryCatalogue.Resolve(b.Key)?.NeutralId is "net.up" or "net.down";

    [C40CorpusFact]
    public void S29_Corpus_net_labels_clip_report_in_bytes_and_bits_mode()
    {
        string[] files = CorpusFiles();
        Assert.NotEmpty(files);
        string outDir = OutputDir();
        Directory.CreateDirectory(outDir);

        using var text = new WpfTextRasterizer();
        var decoder = new WicImageDecoder();
        var png = new WicPngEncoder();
        var lines = new List<string>
        {
            "theme | element | mode | text | text width px | text x-range | element x-range | element width px | overflow px | verdict",
        };
        var checkedPerMode = Modes.ToDictionary(m => m.Name, _ => 0);
        var clipPerMode = Modes.ToDictionary(m => m.Name, _ => 0);
        var clipThemesPerMode = Modes.ToDictionary(m => m.Name, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        int themesWithNet = 0;

        foreach (string f in files)
        {
            string name = Path.GetFileName(f);
            string stem = Path.GetFileNameWithoutExtension(f);
            byte[] bytes = File.ReadAllBytes(f);
            ConvertResult r = ThemeConverter.Convert(bytes, ConvertDirection.TurToOt);
            if (r.OutputBytes is null) { lines.Add(name + " | CONVERT FAILED | " + r.Status); continue; }
            OpenThemeDocument doc;
            using (var ms = new MemoryStream(r.OutputBytes)) doc = OpenThemeLoader.Load(ms);

            List<OpenLabelElement> netLabels = doc.Elements
                .Where(e => e.Visible && IsNetLabel(e) && !RenderRules.RendersNothing(doc, e))
                .OfType<OpenLabelElement>().ToList();
            if (netLabels.Count == 0) continue;
            themesWithNet++;

            foreach (var mode in Modes)
            {
                var data = new WorstNetData(mode.Kib);
                var renderer = new OpenThemeRenderer(decoder, text) { NetMode = mode.Mode };
                var ctx = new RenderGeometryContext(text, data, Now, decoder, doc.Assets) { NetMode = mode.Mode };

                foreach (OpenLabelElement l in netLabels)
                {
                    string shown = RenderGeometry.TextOf(l, ctx) ?? string.Empty;
                    (double bx, double by, double bw, double bh) = RenderGeometry.Box(l, ctx);
                    checkedPerMode[mode.Name]++;

                    double elemLeft = l.X, elemRight = l.X + l.Width;
                    double textRight = bx + bw;
                    double overflow = l.Width > 0 ? Math.Max(elemLeft - bx, textRight - elemRight) : 0;
                    bool clips = l.Width > 0 && overflow > 0.5;
                    if (clips) { clipPerMode[mode.Name]++; clipThemesPerMode[mode.Name].Add(stem); }
                    string verdict = l.Width <= 0 ? "UNBOUNDED (Width=0)" : clips ? "CLIPS" : "fits";
                    string id = l.Kind + " '" + l.Id + "'";

                    lines.Add(string.Join(" | ",
                        stem, id, mode.Name, shown,
                        bw.ToString("0.0", CultureInfo.InvariantCulture),
                        bx.ToString("0.0", CultureInfo.InvariantCulture) + ".." + textRight.ToString("0.0", CultureInfo.InvariantCulture),
                        elemLeft.ToString("0", CultureInfo.InvariantCulture) + ".." + elemRight.ToString("0", CultureInfo.InvariantCulture),
                        l.Width.ToString(CultureInfo.InvariantCulture),
                        overflow.ToString("0.0", CultureInfo.InvariantCulture),
                        verdict));
                }

                Bgra32Image full = renderer.Render(doc, data, Now);
                File.WriteAllBytes(Path.Combine(outDir, stem + "-" + mode.Name + ".png"), png.Encode(full));
            }
        }

        var summary = new StringBuilder();
        summary.AppendLine("S29 corpus net-unit clip report (worst case: Bytes 999.9 MiB/s, Bits 999.9 Mb/s)");
        summary.AppendLine("Measured via WpfTextRasterizer + RenderGeometry.Box; element bounds = label X..X+Width. Report only.");
        foreach (string line in lines) summary.AppendLine(line);
        summary.AppendLine();
        summary.AppendLine("THEMES with net labels: " + themesWithNet);
        foreach (var mode in Modes)
            summary.AppendLine(mode.Name + ": elements checked " + checkedPerMode[mode.Name]
                + ", clipping " + clipPerMode[mode.Name]
                + ", themes clipping " + clipThemesPerMode[mode.Name].Count
                + (clipThemesPerMode[mode.Name].Count > 0 ? " [" + string.Join(", ", clipThemesPerMode[mode.Name].OrderBy(s => s, StringComparer.OrdinalIgnoreCase)) + "]" : string.Empty));
        string summaryPath = Path.Combine(outDir, "summary.txt");
        File.WriteAllText(summaryPath, summary.ToString(), new UTF8Encoding(false));

        Assert.True(themesWithNet > 0, "no corpus theme has a visible net up/down label");
        foreach (var mode in Modes)
            Assert.True(checkedPerMode[mode.Name] > 0, "0 net elements checked in " + mode.Name + " mode");
        Assert.True(File.Exists(summaryPath), "summary.txt not written to " + summaryPath);
        Assert.Equal(checkedPerMode["Bytes"], checkedPerMode["Bits"]);
    }
}
