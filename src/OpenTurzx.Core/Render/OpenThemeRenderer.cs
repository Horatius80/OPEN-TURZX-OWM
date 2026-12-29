// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Weather;

namespace OpenTurzx.Core.Render;

// S03 sec 3 render stub (S03 T20-T21 RED phase). Pure managed, no WPF/GDI.
// Frame is Bgra32: Pixels[y * Width + x] = ARGB.
public sealed record Bgra32Image(int Width, int Height, uint[] Pixels)
{
    // Rows from the text box top to the layer top (negative = layer starts above y).
    public int OriginY { get; init; }

    // Columns from the text anchor to the layer left edge (negative = layer starts left of the anchor).
    public int OriginX { get; init; }

    public uint GetPixel(int x, int y) => Pixels[y * Width + x];
}

// Image decoding is injected; the WIC adapter lives in the app layer.
public interface IImageDecoder
{
    Bgra32Image Decode(string assetName, byte[] bytes);
}

// Data provider for value-bound elements (stub).
public interface IRenderData
{
    double? GetValue(string key);

    // S15 6.9 B2 text channel (compile-only stub: returns null until implemented).
    string? GetText(string key) => null;

    // Sample history for chart keys, oldest first (last item = newest). Renderer only reads it;
    // sampling and refresh timing belong to S06/S08.
    IReadOnlyList<double> GetHistory(string key);

    // Weather source for weather elements (S03 sec 2.4, S07). Stub: no source by default.
    IWeatherRenderData? Weather => null;
}

// Weather snapshot seam for weather elements (stub; no rendering behaviour yet).
public interface IWeatherRenderData
{
    WeatherReading? Current { get; }
}

// RD1: data key = key when sub is empty, else key|sub.
public static class RenderDataKey
{
    public static string For(OpenBinding b) => string.IsNullOrEmpty(b.Sub) ? b.Key : b.Key + "|" + b.Sub;
}

public sealed class OpenThemeRenderer
{
    public OpenTurzx.Core.Telemetry.NetUnitMode NetMode { get; init; } = OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
    // S29: live unit source (wins over NetMode when set).
    public Func<OpenTurzx.Core.Telemetry.NetUnitMode>? NetModeSource { get; init; }
    public Func<System.Globalization.CultureInfo>? CultureSource { get; init; }
    // null = compass code.
    public Func<string, string>? WindNameSource { get; init; }
    // T371: optional level word for weather text (null/empty -> "Level").
    public Func<string>? LevelWordSource { get; init; }
    // T369: global units seam ("imperial" -> Fahrenheit, else Celsius).
    public Func<bool>? FahrenheitSource { get; init; }
    // T434: editor preview draws the video still as a normal layer (default off: thumbnails/device frames unchanged).
    public bool DrawVideoStill { get; init; }
    private readonly IImageDecoder _decoder;
    private readonly ITextRasterizer? _text;
    private readonly IShapeRasterizer? _shapes;

    // S03/S06 2.x: session-wide Fahrenheit applies to temperature keys only.
    internal static bool IsGlobalF(IRenderData data, OpenBinding b) =>
        data is OpenTurzx.Core.Frames.OptionsRenderData { Options.Fahrenheit: true }
        && RenderDataKey.For(b) is "cpu.temp" or "gpu.temp" or "disk.temp"
            or "gpu.hotspot" or "gpu.mem.temp" or "cpu.ccd1.temp" or "cpu.ccd2.temp" or "mb.vrm.temp" or "mb.chipset.temp";

    // Bar/ring value in displayed units (min/max are authored in displayed units).
    private static double? GlobalF(IRenderData data, OpenBinding b)
    {
        double? v = data.GetValue(RenderDataKey.For(b));
        return v is { } c && !b.Fahrenheit && IsGlobalF(data, b) ? c * 9.0 / 5.0 + 32.0 : v;
    }

    // Chart history in displayed units (null-free samples converted per sample, S06).
    private static IReadOnlyList<double> HistoryF(IRenderData data, OpenBinding b)
    {
        var h = data.GetHistory(RenderDataKey.For(b));
        return !b.Fahrenheit && IsGlobalF(data, b) ? h.Select(c => c * 9.0 / 5.0 + 32.0).ToList() : h;
    }

    public OpenThemeRenderer(IImageDecoder decoder, ITextRasterizer? text = null)
    {
        _text = text;
        _shapes = text as IShapeRasterizer;
        _decoder = decoder ?? throw new ArgumentNullException(nameof(decoder));
    }

    public Bgra32Image Render(OpenThemeDocument doc, IRenderData data, DateTime localNow) => RenderCore(doc, data, localNow, true);

    // Transparent frame: no background fill, every other layer and alpha kept (video draws nothing).
    public Bgra32Image RenderOverlay(OpenThemeDocument doc, IRenderData data, DateTime localNow) => RenderCore(doc, data, localNow, false);

    private Bgra32Image RenderCore(OpenThemeDocument doc, IRenderData data, DateTime localNow, bool fillBackground)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var frame = Raster.NewLayer(doc.Canvas.Width, doc.Canvas.Height);
        bool forceStill = data is OpenTurzx.Core.Frames.OptionsRenderData { Options.DrawVideoStill: true };
        if (fillBackground || forceStill) Raster.Fill(frame, Raster.ParseColour(doc.Background) | 0xFF000000u);
        bool hide = data is OpenTurzx.Core.Frames.OptionsRenderData { Options.HideData: true };
        HashSet<string>? hiddenLayers = null;
        if (doc.Layers.Count > 0)
        {
            foreach (OpenLayer l in doc.Layers)
            {
                if (!l.Visible)
                {
                    hiddenLayers ??= new HashSet<string>(StringComparer.Ordinal);
                    hiddenLayers.Add(l.Id);
                }
            }
        }
        bool first = true;
        bool forced = false;
        foreach (OpenElement e in doc.Elements)
        {
            if (hide)
            {
                if (!first) break;
                first = false;
                if (e is OpenVideoElement) break;
                forced = true;
            }
            else
            {
                forced = false;
            }
            if ((!e.Visible || (hiddenLayers is not null && !string.IsNullOrEmpty(e.LayerId) && hiddenLayers.Contains(e.LayerId))) && !forced) continue;
            (Bgra32Image? layer, int ox, int oy) = RenderLayer(doc, e, data, localNow, frame.Width, frame.Height, (fillBackground && DrawVideoStill) || forceStill);
            if (layer is null) continue;
            if (e is not OpenHandElement && e.Rotation != 0)
            {
                (double bw, double bh) = RenderGeometry.BoxSize(e, layer);
                layer = Raster.Rotate(layer, ox, oy, (e is OpenLabelElement or OpenDateTimeElement ? ox : e.X) + bw / 2.0, (e is OpenLabelElement or OpenDateTimeElement ? oy : e.Y) + bh / 2.0, e.Rotation, frame.Width, frame.Height);
                ox = 0;
                oy = 0;
            }
            Raster.Composite(frame, layer, ox, oy, Math.Clamp(e.Alpha, 0, 255));
        }
        return frame;
    }

    // Returns the element layer and its composite offset (built-in bar/ring/chart layers are canvas-sized, offset 0).
    private (Bgra32Image? Layer, int X, int Y) RenderLayer(OpenThemeDocument doc, OpenElement e, IRenderData data, DateTime localNow, int w, int h, bool drawVideoStill)
    {
        if (drawVideoStill && e is OpenVideoElement vid && RenderRules.HasAsset(doc, vid.Still) && doc.Assets.TryGetValue(vid.Still!, out byte[]? vbytes))
        {
            return (_decoder.Decode(vid.Still!, vbytes), e.X, e.Y);
        }
        if (e is OpenImageElement img && RenderRules.HasAsset(doc, img.Source) && doc.Assets.TryGetValue(img.Source, out byte[]? bytes))
        {
            return (_decoder.Decode(img.Source, bytes), e.X, e.Y);
        }
        if (e is OpenHandElement hand && doc.Assets.TryGetValue(hand.Source, out byte[]? hbytes))
        {
            return (HandRenderer.Draw(hand, _decoder.Decode(hand.Source, hbytes), localNow, w, h), 0, 0);
        }
        if (e is OpenBarElement bar && RenderRules.IsBound(bar))
        {
            double rate = BarRenderer.Rate(bar.Binding!, GlobalF(data, bar.Binding!));
            if (_shapes?.DrawBar(bar, rate) is { } shape) return Placed(bar, shape);
            return (BarRenderer.Draw(bar, rate, w, h), 0, 0);
        }
        if (e is OpenRingElement ring && RenderRules.IsBound(ring))
        {
            double rate = BarRenderer.Rate(ring.Binding!, GlobalF(data, ring.Binding!));
            if (_shapes?.DrawRing(ring, rate) is { } shape) return Placed(ring, shape);
            return (RingRenderer.Draw(ring, rate, w, h), 0, 0);
        }
        if (e is OpenChartElement chart && RenderRules.IsBound(chart))
        {
            IReadOnlyList<double> history = HistoryF(data, chart.Binding!);
            if (_shapes is not null)
            {
                (List<double> samples, double scale) = ChartRenderer.Series(chart, history);
                if (_shapes.DrawChart(chart, samples, scale) is { } shape) return Placed(chart, shape);
            }
            return (ChartRenderer.Draw(chart, history, w, h), 0, 0);
        }
        if (e is OpenLabelElement lbl)
        {
            string text = lbl.Binding is { } b
                ? RenderGeometry.FormatBindingText(data, b, NetModeSource?.Invoke() ?? NetMode)
                : lbl.Text;
            return DrawText(text, lbl.Font, lbl.X, lbl.Y, lbl.Width);
        }
        if (e is OpenDateTimeElement dt)
        {
            return DrawText(DateFormatter.Format(dt.Pattern, localNow, CultureSource?.Invoke() ?? System.Globalization.CultureInfo.CurrentCulture), dt.Font, dt.X, dt.Y, dt.Width);
        }
        if (e is OpenWeatherElement wx)
        {
            return DrawWeather(wx, data);
        }
        return (null, 0, 0); // other kinds: later task
    }

    // Cropped shape layer: OriginX/OriginY are relative to the element position.
    private static (Bgra32Image? Layer, int X, int Y) Placed(OpenElement e, Bgra32Image layer) =>
        (layer, e.X + layer.OriginX, e.Y + layer.OriginY);

    private (Bgra32Image? Layer, int X, int Y) DrawWeather(OpenWeatherElement wx, IRenderData data)
    {
        bool globalF = FahrenheitSource?.Invoke() ?? (data is OpenTurzx.Core.Frames.OptionsRenderData { Options.Fahrenheit: true });
        string mode = wx.DisplayMode ?? "text";
        if (string.Equals(mode, "text", StringComparison.OrdinalIgnoreCase))
            return DrawText(WeatherText.For(wx, data, WindNameSource, globalF, LevelWordSource), wx.Font, wx.X, wx.Y, wx.Width);

        string? iconCode = data?.Weather?.Current?.Icon;
        Bgra32Image? icon = null;
        if (!string.IsNullOrEmpty(iconCode) && _shapes is not null)
        {
            string col = !string.IsNullOrEmpty(wx.IconColor) ? wx.IconColor : wx.Font.Color;
            uint monoArgb = Raster.ParseColour(col) | 0xFF000000u;
            icon = _shapes.DrawWeatherIcon(iconCode, wx.IconSize, wx.IconSet, monoArgb);
        }

        if (string.Equals(mode, "icon", StringComparison.OrdinalIgnoreCase))
        {
            if (icon is null) return (null, 0, 0);
            int ix = RenderGeometry.TextOriginX(wx.Font.Align, wx.X, wx.Width, icon.Width);
            return (icon, ix, wx.Y);
        }

        // "both": icon + text
        var (textLayer, _, _) = DrawText(WeatherText.For(wx, data, WindNameSource, globalF, LevelWordSource), wx.Font, wx.X, wx.Y, 0);
        if (icon is null && textLayer is null) return (null, 0, 0);
        if (icon is null) return DrawText(WeatherText.For(wx, data, WindNameSource, globalF, LevelWordSource), wx.Font, wx.X, wx.Y, wx.Width);
        if (textLayer is null)
        {
            int ix = RenderGeometry.TextOriginX(wx.Font.Align, wx.X, wx.Width, icon.Width);
            return (icon, ix, wx.Y);
        }

        int gap = Math.Max(0, wx.IconGap);
        string pos = (wx.IconPosition ?? "left").ToLowerInvariant();
        string align = (wx.IconTextAlign ?? "center").ToLowerInvariant();
        int totalW, totalH, iconX, iconY, textX, textY;
        if (pos is "top" or "bottom")
        {
            totalW = Math.Max(icon.Width, textLayer.Width);
            totalH = icon.Height + gap + textLayer.Height;
            iconX = align switch { "start" => 0, "end" => totalW - icon.Width, _ => (totalW - icon.Width) / 2 };
            textX = align switch { "start" => 0, "end" => totalW - textLayer.Width, _ => (totalW - textLayer.Width) / 2 };
            if (pos == "top")
            {
                iconY = 0;
                textY = icon.Height + gap;
            }
            else
            {
                textY = 0;
                iconY = textLayer.Height + gap;
            }
        }
        else
        {
            totalW = icon.Width + gap + textLayer.Width;
            totalH = Math.Max(icon.Height, textLayer.Height);
            iconY = align switch { "start" => 0, "end" => totalH - icon.Height, _ => (totalH - icon.Height) / 2 };
            textY = align switch { "start" => 0, "end" => totalH - textLayer.Height, _ => (totalH - textLayer.Height) / 2 };
            if (pos == "right")
            {
                textX = 0;
                iconX = textLayer.Width + gap;
            }
            else
            {
                iconX = 0;
                textX = icon.Width + gap;
            }
        }

        var combined = new Bgra32Image(totalW, totalH, new uint[totalW * totalH]);
        Blit(combined, icon, iconX, iconY);
        Blit(combined, textLayer, textX, textY);
        int outX = RenderGeometry.TextOriginX(wx.Font.Align, wx.X, wx.Width, totalW);
        return (combined, outX, wx.Y);
    }

    private static void Blit(Bgra32Image dst, Bgra32Image src, int dx, int dy)
    {
        for (int y = 0; y < src.Height; y++)
        {
            int dstY = dy + y;
            if ((uint)dstY >= (uint)dst.Height) continue;
            for (int x = 0; x < src.Width; x++)
            {
                int dstX = dx + x;
                if ((uint)dstX >= (uint)dst.Width) continue;
                uint sp = src.Pixels[y * src.Width + x];
                uint sa = (sp >> 24) & 0xFFu;
                if (sa == 0) continue;
                int di = dstY * dst.Width + dstX;
                uint dp = dst.Pixels[di];
                uint da = (dp >> 24) & 0xFFu;
                if (sa == 255 || da == 0)
                {
                    dst.Pixels[di] = sp;
                }
                else
                {
                    uint inv = 255u - sa;
                    uint r = (((sp >> 16) & 0xFFu) * sa + ((dp >> 16) & 0xFFu) * inv) / 255u;
                    uint g = (((sp >> 8) & 0xFFu) * sa + ((dp >> 8) & 0xFFu) * inv) / 255u;
                    uint b = ((sp & 0xFFu) * sa + (dp & 0xFFu) * inv) / 255u;
                    uint a = Math.Min(255u, sa + (da * inv) / 255u);
                    dst.Pixels[di] = (a << 24) | (r << 16) | (g << 8) | b;
                }
            }
        }
    }

    // sec 3.4: align relative to the anchor; y = top of the text box.
    private (Bgra32Image? Layer, int X, int Y) DrawText(string text, OpenFont font, int x, int y, int width)
    {
        if (_text is null || string.IsNullOrEmpty(text)) return (null, 0, 0);
        uint argb = Raster.ParseColour(font.Color) | 0xFF000000u;
        return TextLayout.Place(_text, text, font, argb, x, y, width);
    }
}
