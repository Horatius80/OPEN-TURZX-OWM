// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T391: renders the converted owner.otheme through the editor preview sample-data path
// (PreviewRenderer + TelemetrySampleSource Fake, localNow = data.T.DateTime) and writes T391-owner-preview.png.
// Headless: no window is created; the WPF text rasterizer runs its own STA thread. Usage: set OPENTURZX_SCREENSHOT_DIR.
[Trait("Category", "Screenshots")]
public class T391ThemePreviewShotTests
{
    private const string ShotEnv = "OPENTURZX_SCREENSHOT_DIR";
    private const string ThemeEnv = "OPENTURZX_T391_THEME";
    private const string OutName = "T391-owner-preview.png";
    private const string DefaultTheme = @"X:\Claude\03-work\projects\open-turzx-owm\scratch\t266-conv\owner.otheme";

    [Fact]
    public void Owner_theme_preview_sample_data_renders_1920x480_png()
    {
        string dir = ShotDir();
        string themePath = Environment.GetEnvironmentVariable(ThemeEnv) is { Length: > 0 } env ? env : DefaultTheme;
        Assert.True(File.Exists(themePath), $"T391 theme not found: {themePath}");

        OpenThemeDocument doc;
        using (var zip = File.OpenRead(themePath))
            doc = OpenThemeLoader.Load(zip);

        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        using var text = new WpfTextRasterizer();
        var renderer = new PreviewRenderer(new WicImageDecoder(), text);
        Bgra32Image img = renderer.Render(doc, data, data.T.DateTime);

        Assert.Equal(1920, img.Width);
        Assert.Equal(480, img.Height);
        Assert.Equal(img.Width * img.Height, img.Pixels.Length);
        Assert.True(img.Pixels.Distinct().Take(2).Count() > 1, "T391: render is single-colour.");

        string outPath = Path.Combine(dir, OutName);
        var bmp = BitmapSource.Create(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null, img.Pixels, img.Width * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var fs = File.Create(outPath))
            enc.Save(fs);
        Assert.True(File.Exists(outPath), $"T391: PNG not written: {outPath}");
        Assert.True(new FileInfo(outPath).Length > 0, "T391: PNG is empty.");
        BitmapSource saved;
        using (var readStream = File.OpenRead(outPath))
        {
            var decoder = new PngBitmapDecoder(readStream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            saved = decoder.Frames[0];
        }
        Assert.Equal(1920, saved.PixelWidth);
        Assert.Equal(480, saved.PixelHeight);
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
