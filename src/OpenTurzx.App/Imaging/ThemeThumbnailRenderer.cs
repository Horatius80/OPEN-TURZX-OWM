// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.App.Imaging;

// S14 U10 theme thumbnail renderer: renders through the Core OpenThemeRenderer (same path as the device frame), scales to
// fit the requested size keeping the panel aspect (letterboxed), caches by content hash + size. Thread-safe, deterministic.
public sealed class ThemeThumbnailRenderer
{
    private const uint BarColour = 0xFF15171Bu;
    private const uint PlaceholderFill = 0xFF2A2D34u;
    private const uint PlaceholderLine = 0xFF4A4F5Au;

    private readonly OpenThemeRenderer _renderer;
    private readonly IRenderData _data;
    private readonly DateTime _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, Bgra32Image> _cache = new(StringComparer.Ordinal);
    private int _renderCount;
    // Failed renders are not cached and are retried: log each theme/size once.
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);

    public ThemeThumbnailRenderer(OpenThemeRenderer renderer, IRenderData data, DateTime localNow)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _now = localNow;
    }

    // Number of real renders performed (cache misses).
    public int RenderCount
    {
        get { lock (_gate) { return _renderCount; } }
    }

    // Letterboxed render of the theme into width x height. Null or invalid theme gives a placeholder, never throws.
    public Bgra32Image Get(OpenThemeDocument? doc, int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        string? key = doc is null ? null : KeyOf(doc, width, height);
        lock (_gate)
        {
            if (key is not null && _cache.TryGetValue(key, out Bgra32Image? hit)) return hit;
            Bgra32Image? result = null;
            if (doc is not null && key is not null)
            {
                try
                {
                    _renderCount++;
                    result = Fit(_renderer.Render(doc, _data, _now), width, height);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (_logged.Add(key)) Trace.TraceWarning("thumbnail render: " + ex.GetType().Name);
                    result = null;
                }
            }
            if (result is null) return Placeholder(width, height);
            _cache[key!] = result;
            return result;
        }
    }

    public static Bgra32Image Placeholder(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        var px = new uint[width * height];
        Array.Fill(px, PlaceholderFill);
        int n = Math.Min(width, height);
        for (int i = 0; i < n; i++)
        {
            px[i * height / n * width + i * width / n] = PlaceholderLine;
            px[i * height / n * width + (width - 1 - i * width / n)] = PlaceholderLine;
        }
        return new Bgra32Image(width, height, px);
    }

    private static string? KeyOf(OpenThemeDocument doc, int w, int h)
    {
        try
        {
            using var ms = new MemoryStream();
            OpenThemeWriter.Save(doc, ms);
            return Convert.ToHexString(SHA256.HashData(ms.ToArray())) + ":" + w + "x" + h;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static Bgra32Image Fit(Bgra32Image src, int w, int h)
    {
        var dst = new uint[w * h];
        Array.Fill(dst, BarColour);
        double scale = Math.Min((double)w / src.Width, (double)h / src.Height);
        int fw = Math.Clamp((int)Math.Round(src.Width * scale), 1, w);
        int fh = Math.Clamp((int)Math.Round(src.Height * scale), 1, h);
        int ox = (w - fw) / 2;
        int oy = (h - fh) / 2;
        for (int y = 0; y < fh; y++)
        {
            int sy0 = (int)((long)y * src.Height / fh);
            int sy1 = Math.Clamp((int)(((long)(y + 1) * src.Height + fh - 1) / fh), sy0 + 1, src.Height);
            for (int x = 0; x < fw; x++)
            {
                int sx0 = (int)((long)x * src.Width / fw);
                int sx1 = Math.Clamp((int)(((long)(x + 1) * src.Width + fw - 1) / fw), sx0 + 1, src.Width);
                dst[(oy + y) * w + ox + x] = Average(src, sx0, sx1, sy0, sy1);
            }
        }
        return new Bgra32Image(w, h, dst);
    }

    private static uint Average(Bgra32Image s, int x0, int x1, int y0, int y1)
    {
        if (x1 - x0 == 1 && y1 - y0 == 1) return s.Pixels[y0 * s.Width + x0];
        long a = 0, r = 0, g = 0, b = 0;
        int n = (x1 - x0) * (y1 - y0);
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                uint p = s.Pixels[y * s.Width + x];
                a += p >> 24;
                r += (p >> 16) & 0xFF;
                g += (p >> 8) & 0xFF;
                b += p & 0xFF;
            }
        }
        return ((uint)(a / n) << 24) | ((uint)(r / n) << 16) | ((uint)(g / n) << 8) | (uint)(b / n);
    }
}
