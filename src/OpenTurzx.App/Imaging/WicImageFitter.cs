// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Imaging;

// PM A-071: scale to cover the panel and centre crop into a temp copy with the same file name; null = failed.
public sealed class WicImageFitter : IImageFitter
{
    public string? FitToPanel(string localPath, int w, int h)
    {
        if (string.IsNullOrEmpty(localPath) || !File.Exists(localPath) || w <= 0 || h <= 0) return null;
        string? dir = null;
        try
        {
            using var ms = new MemoryStream(File.ReadAllBytes(localPath), writable: false);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource src = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            if (src.PixelWidth == w && src.PixelHeight == h) return localPath;

            var fitted = Cover(src, w, h);
            dir = Path.Combine(Path.GetTempPath(), "OpenTurzx", "fit", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string target = Path.Combine(dir, Path.GetFileName(localPath));
            BitmapEncoder enc = Path.GetExtension(localPath).Equals(".png", StringComparison.OrdinalIgnoreCase)
                ? new PngBitmapEncoder()
                : new JpegBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(fitted));
            using var fs = File.Create(target);
            enc.Save(fs);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or FileFormatException or ArgumentException or OverflowException or ExternalException)
        {
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            return null;
        }
    }

    private static BitmapSource Cover(BitmapSource src, int w, int h)
    {
        double scale = Math.Max((double)w / src.PixelWidth, (double)h / src.PixelHeight);
        int scaledW = (int)Math.Ceiling(src.PixelWidth * scale), scaledH = (int)Math.Ceiling(src.PixelHeight * scale);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(src, new Rect(-((scaledW - w) / 2), -((scaledH - h) / 2), scaledW, scaledH));
        // RenderTargetBitmap accepts only the premultiplied format.
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}
