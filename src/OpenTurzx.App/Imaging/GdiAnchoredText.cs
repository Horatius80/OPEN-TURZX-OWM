// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using OpenTurzx.Core.Render;
using Gdi = System.Drawing;

namespace OpenTurzx.App.Imaging;

// T855: single-line anti-aliased GDI+ text around an anchor; the layer carries OriginX/OriginY.
internal static class GdiAnchoredText
{
    // Asset folder -> its private collection; kept alive because GDI+ fonts reference it.
    private static readonly ConcurrentDictionary<Uri, Gdi.Text.PrivateFontCollection> AssetCollections = new();

    // null = family or style not usable by GDI+, the caller uses its other text path.
    public static Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold, string align)
    {
        using Gdi.FontFamily? ff = FindFamily(family);
        var style = bold ? Gdi.FontStyle.Bold : Gdi.FontStyle.Regular;
        if (ff is null || !ff.IsStyleAvailable(style)) return null;

        float size = FontSize(sizePx);
        using var font = new Gdi.Font(ff, size, style, Gdi.GraphicsUnit.Pixel);
        using var format = new Gdi.StringFormat();
        format.Alignment = align switch
        {
            "center" => Gdi.StringAlignment.Center,
            "right" => Gdi.StringAlignment.Far,
            _ => Gdi.StringAlignment.Near,
        };

        Gdi.SizeF measured;
        using (var probe = new Gdi.Bitmap(1, 1, Gdi.Imaging.PixelFormat.Format32bppArgb))
        {
            probe.SetResolution(96, 96);
            using var g = Gdi.Graphics.FromImage(probe);
            g.TextRenderingHint = Gdi.Text.TextRenderingHint.AntiAlias;
            measured = g.MeasureString(text, font, Gdi.PointF.Empty, format);
        }

        int margin = (int)Math.Ceiling(size);
        int lineHeight = (int)Math.Ceiling(measured.Height);
        int textWidth = (int)Math.Ceiling(measured.Width);
        int width = textWidth + 2 * margin + 2;
        int height = lineHeight + 2 * margin;
        int anchor = align switch
        {
            "center" => margin + (int)Math.Ceiling(measured.Width / 2),
            "right" => margin + textWidth,
            _ => margin,
        };

        using var bitmap = new Gdi.Bitmap(width, height, Gdi.Imaging.PixelFormat.Format32bppArgb);
        bitmap.SetResolution(96, 96);
        using (var g = Gdi.Graphics.FromImage(bitmap))
        using (var brush = new Gdi.SolidBrush(Gdi.Color.FromArgb(unchecked((int)argb))))
        {
            g.TextRenderingHint = Gdi.Text.TextRenderingHint.AntiAlias;
            g.DrawString(text, font, brush, anchor, margin, format);
        }

        // Cell box: the measured columns inset by size/6, over the line height.
        float left = align switch
        {
            "center" => anchor - measured.Width / 2,
            "right" => anchor - measured.Width,
            _ => anchor,
        };
        int minX = Math.Clamp((int)Math.Round(left + size / 6), 0, width - 1);
        int maxX = Math.Clamp((int)Math.Round(left + measured.Width - size / 6), minX, width - 1);
        int minY = margin;
        int maxY = margin + lineHeight - 1;

        int[] px = ReadPixels(bitmap);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if ((uint)px[i] >> 24 == 0)
                {
                    px[i] = 0;
                    continue;
                }
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }

        int w = maxX - minX + 1, h = maxY - minY + 1;
        var cropped = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                cropped[y * w + x] = unchecked((uint)px[(minY + y) * width + minX + x]);
        return new Bgra32Image(w, h, cropped) { OriginX = minX - anchor, OriginY = minY - margin };
    }

    // Themes store whole px rounded from whole points (16 pt is stored as 21, drawn as 21.333).
    private static float FontSize(double sizePx)
    {
        double points = Math.Round(sizePx * 0.75);
        double exact = points * 4 / 3;
        return sizePx == Math.Floor(sizePx) && Math.Round(exact, MidpointRounding.AwayFromZero) == sizePx
            ? (float)exact
            : (float)sizePx;
    }

    private static Gdi.FontFamily? FindFamily(string family)
    {
        try
        {
            if (WpfFontCatalog.TryGetAsset(family, out var folder, out string declared))
            {
                // A .ttc asset folder holds several families; pick the requested one, else the first.
                Gdi.FontFamily[] families = AssetCollections.GetOrAdd(folder, LoadFolder).Families;
                foreach (Gdi.FontFamily f in families)
                    if (string.Equals(f.Name, declared, StringComparison.OrdinalIgnoreCase)) return f;
                return families.Length > 0 ? families[0] : null;
            }
            var installed = new Gdi.FontFamily(family);
            if (string.Equals(installed.Name, family, StringComparison.OrdinalIgnoreCase)) return installed;
            installed.Dispose();
            return null;
        }
        // GDI+ rejects unknown families and CFF outlines with these.
        catch (ArgumentException) { return null; }
        catch (FileNotFoundException) { return null; }
        catch (ExternalException) { return null; }
    }

    private static Gdi.Text.PrivateFontCollection LoadFolder(Uri folder)
    {
        var collection = new Gdi.Text.PrivateFontCollection();
        bool loaded = false;
        try
        {
            foreach (string file in Directory.GetFiles(folder.LocalPath)) collection.AddFontFile(file);
            loaded = true;
            return collection;
        }
        finally
        {
            if (!loaded) collection.Dispose();
        }
    }

    // Format32bppArgb rows are width * 4 bytes, straight alpha, ARGB as int.
    private static int[] ReadPixels(Gdi.Bitmap bitmap)
    {
        var rect = new Gdi.Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, Gdi.Imaging.ImageLockMode.ReadOnly, Gdi.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var px = new int[bitmap.Width * bitmap.Height];
            Marshal.Copy(data.Scan0, px, 0, px.Length);
            return px;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
