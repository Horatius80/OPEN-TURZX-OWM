// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;
using Xunit.Abstractions;

namespace OpenTurzx.Core.Tests.UserSamples;

// Gated e2e over the owner's own sample theme + video (TESTING ONLY).
// Env OPENTURZX_USER_SAMPLES = directory containing 2_ENGv309.turtheme and 2.mp4. Read-only; nothing is copied
// into the repo. Conversion output goes to a temp dir that is deleted after load. Skipped when unset.
public sealed class UserSampleFactAttribute : FactAttribute
{
    public const string EnvVar = "OPENTURZX_USER_SAMPLES";
    public const string ThemeFile = "2_ENGv309.turtheme";
    public const string VideoFile = "2.mp4";

    public UserSampleFactAttribute()
    {
        string? d = Environment.GetEnvironmentVariable(EnvVar);
        if (string.IsNullOrWhiteSpace(d))
        {
            Skip = EnvVar + " not set";
            return;
        }
        if (!Directory.Exists(d)) Skip = EnvVar + " is not an existing directory";
        else if (!File.Exists(Path.Combine(d, ThemeFile))) Skip = ThemeFile + " not found in " + EnvVar;
        else if (!File.Exists(Path.Combine(d, VideoFile))) Skip = VideoFile + " not found in " + EnvVar;
    }
}

public sealed class UserSampleE2ETests
{
    private const int CanvasW = 1920;
    private const int CanvasH = 480;
    private const int PanelW = 480;   // 88inch buffer (S01 A8)
    private const int PanelH = 1920;
    private const double MinNonBackgroundRatio = 0.01;

    private readonly ITestOutputHelper _out;

    public UserSampleE2ETests(ITestOutputHelper output) => _out = output;

    private static string SampleDir => Environment.GetEnvironmentVariable(UserSampleFactAttribute.EnvVar)!;

    // One conversion shared by all steps: converts into a temp dir, loads, deletes the temp dir.
    private static readonly Lazy<Converted> Shared = new(Convert_, isThreadSafe: true);

    private sealed record Converted(ConvertResult Result, OpenThemeDocument Doc);

    private static Converted Convert_()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(SampleDir, UserSampleFactAttribute.ThemeFile));
        var opts = new ConvertOptions { InputDirectory = SampleDir };
        ConvertResult res = ThemeConverter.Convert(bytes, ConvertDirection.TurToOt, opts);

        string tmp = Path.Combine(Path.GetTempPath(), "otx-usersample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            OpenThemeDocument doc;
            if (res.OutputBytes is null) throw new InvalidOperationException("no output bytes: " + res.Status);
            string otheme = Path.Combine(tmp, "theme.otheme");
            File.WriteAllBytes(otheme, res.OutputBytes);
            using (FileStream fs = File.OpenRead(otheme)) doc = OpenThemeLoader.Load(fs);
            return new Converted(res, doc);
        }
        finally
        {
            try { Directory.Delete(tmp, recursive: true); } catch (IOException) { }
        }
    }

    // Fixed sample telemetry: same value for every key, so the render is deterministic.
    private sealed class FixedData : IRenderData
    {
        public double? GetValue(string key) => 42.0;
        public IReadOnlyList<double> GetHistory(string key) => new double[] { 10, 20, 30, 40, 50 };
    }

    // Image assets are not decoded here (WIC lives in the app layer): every asset becomes a solid tile of the
    // requested size. Proves layout/non-blank only, not asset fidelity.
    private sealed class SolidTileDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            var px = new uint[64 * 64];
            Array.Fill(px, 0xFFFF8000u);
            return new Bgra32Image(64, 64, px);
        }
    }

    [UserSampleFact]
    public void Step1_Convert_Turtheme_To_OpenTheme_Reports_Warnings_And_Losses()
    {
        Converted c = Shared.Value;
        Assert.NotEqual(ConvertStatus.Failed, c.Result.Status);
        Assert.NotEqual(ConvertStatus.FailedStrict, c.Result.Status);
        Assert.Empty(c.Result.Errors);
        Assert.NotNull(c.Result.OutputBytes);
        Assert.NotEmpty(c.Result.OutputBytes!);
        Assert.All(c.Result.Warnings, w => Assert.False(string.IsNullOrWhiteSpace(w.Code)));
        Assert.All(c.Result.Losses, l => Assert.False(string.IsNullOrWhiteSpace(l.Code)));
        _out.WriteLine($"status={c.Result.Status} warnings={c.Result.Warnings.Count} losses={c.Result.Losses.Count}");
        foreach (ConvertDiagnostic w in c.Result.Warnings) _out.WriteLine($"W {w.Code}: {w.Message}");
        foreach (ConvertDiagnostic l in c.Result.Losses) _out.WriteLine($"L {l.Code}: {l.Message}");
    }

    [UserSampleFact]
    public void Step2_Loaded_Canvas_Is_1920x480()
    {
        OpenThemeDocument doc = Shared.Value.Doc;
        Assert.Equal(CanvasW, doc.Canvas.Width);
        Assert.Equal(CanvasH, doc.Canvas.Height);
        Assert.NotEmpty(doc.Elements);
    }

    [UserSampleFact]
    public void Step3_Render_Fixed_Telemetry_Frame_Is_Non_Blank()
    {
        OpenThemeDocument doc = Shared.Value.Doc;
        var renderer = new OpenThemeRenderer(new SolidTileDecoder(), null);
        Bgra32Image frame = renderer.Render(doc, new FixedData(), new DateTime(2026, 11, 15, 12, 0, 0));

        Assert.Equal(CanvasW, frame.Width);
        Assert.Equal(CanvasH, frame.Height);
        uint bg = Raster.ParseColour(doc.Background) | 0xFF000000u;
        int nonBg = frame.Pixels.Count(p => p != bg);
        double ratio = (double)nonBg / frame.Pixels.Length;
        _out.WriteLine($"non-background ratio={ratio:P2} bg=0x{bg:X8}");
        foreach (OpenElement e in doc.Elements)
            _out.WriteLine($"E kind={e.Kind} visible={e.Visible} x={e.X} y={e.Y} rot={e.Rotation} alpha={e.Alpha} bind={e.Binding?.Key}");
        Assert.True(ratio > MinNonBackgroundRatio, $"non-background ratio {ratio:P2} <= 1%");
    }

    [UserSampleFact]
    public void Step4_88inch_U0_Pipeline_Rotates_Canvas_90_Cw_Into_480x1920()
    {
        OpenThemeDocument doc = Shared.Value.Doc;
        var renderer = new OpenThemeRenderer(new SolidTileDecoder(), null);
        Bgra32Image canvas = renderer.Render(doc, new FixedData(), new DateTime(2026, 11, 15, 12, 0, 0));

        FrameOrientationResult plan = FrameOrientation.Resolve("88inch", canvas.Width, canvas.Height, 0, false);
        Assert.Equal(90, plan.TotalRotation);
        Assert.Equal(PanelW, plan.OutWidth);
        Assert.Equal(PanelH, plan.OutHeight);
        Assert.False(plan.Warning);

        Bgra32Image buffer = FrameOrientation.Apply(canvas, "88inch", 0, false);
        Assert.Equal(PanelW, buffer.Width);
        Assert.Equal(PanelH, buffer.Height);

        // 90 CW: canvas (x,y) -> buffer (H-1-y, x) with H = canvas height (480). Full-frame check.
        int mismatches = 0;
        for (int y = 0; y < CanvasH; y++)
            for (int x = 0; x < CanvasW; x++)
            {
                uint src = canvas.Pixels[(y * CanvasW) + x];
                uint dst = buffer.Pixels[(x * PanelW) + (CanvasH - 1 - y)];
                if (src != dst) mismatches++;
            }
        Assert.Equal(0, mismatches);

        // Corners: canvas TL (0,0) -> buffer (479,0); canvas TR (1919,0) -> buffer (479,1919).
        Assert.Equal(canvas.Pixels[0], buffer.Pixels[CanvasH - 1]);
        Assert.Equal(canvas.Pixels[CanvasW - 1], buffer.Pixels[((CanvasW - 1) * PanelW) + (CanvasH - 1)]);
    }

    [UserSampleFact]
    public void Step5_Video_Element_References_Sample_Mp4_And_Resolves_To_Sample_File()
    {
        OpenThemeDocument doc = Shared.Value.Doc;
        List<OpenVideoElement> videos = doc.Elements.OfType<OpenVideoElement>().ToList();
        _out.WriteLine($"video elements={videos.Count}");
        Assert.NotEmpty(videos);

        string? reference = videos.Select(v => v.ExternalPath ?? v.Source).FirstOrDefault(r => !string.IsNullOrEmpty(r));
        Assert.False(string.IsNullOrEmpty(reference), "video element has no path reference");

        // The owner's path may be absolute on another machine: resolve by file name inside the sample dir.
        string fileName = Path.GetFileName(reference!.Replace('\\', '/'));
        Assert.Equal(UserSampleFactAttribute.VideoFile, fileName, ignoreCase: true);
        string resolved = Path.Combine(SampleDir, UserSampleFactAttribute.VideoFile);
        Assert.True(File.Exists(resolved), "sample video not found: " + resolved);
        Assert.True(new FileInfo(resolved).Length > 0);
        // GAP: no video decoder yet (only IVideoFrameSource.LatestFrameId seam); "decoder yields >=1 frame" not asserted.
    }
}
