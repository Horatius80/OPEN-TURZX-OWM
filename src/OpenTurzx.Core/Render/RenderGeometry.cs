// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// Inputs the renderer uses to size an element: text measurement seam, data, time, optional image decoding.
public sealed record RenderGeometryContext(
    ITextRasterizer? Text,
    IRenderData? Data,
    DateTime LocalNow,
    IImageDecoder? Decoder = null,
    IReadOnlyDictionary<string, byte[]>? Assets = null)
{
    public OpenTurzx.Core.Telemetry.NetUnitMode NetMode { get; init; } = OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
    // null = CurrentCulture.
    public System.Globalization.CultureInfo? Culture { get; init; }
    // null = compass code.
    public Func<string, string>? WindName { get; init; }
    // T369: global units seam ("imperial" -> Fahrenheit, else Celsius).
    public Func<bool>? Fahrenheit { get; init; }
    // Localised words the renderer draws; null = the built-in defaults.
    public Func<string>? LevelWord { get; init; }
    public Func<string, string>? MoonName { get; init; }
    public Func<string>? FeelsWord { get; init; }
}

// One implementation of element box size / origin shared by the renderer and the editor (S11 P02). UI-free.
public static class RenderGeometry
{
    // Bounding box of the unrotated element; rotation turns about its centre (sec 3.3).
    public static (double W, double H) BoxSize(OpenElement e, Bgra32Image layer) => e switch
    {
        OpenBarElement b => b.Direction is "ltr" or "rtl" ? (b.Length, b.Thickness) : (b.Thickness, b.Length),
        OpenRingElement r => (r.Diameter, r.Diameter),
        OpenNeedleElement n => (n.Diameter, n.Diameter),
        OpenChartElement c => (c.Width, c.Height),
        OpenImageElement i => (i.Width > 0 ? i.Width : layer.Width, i.Height > 0 ? i.Height : layer.Height),
        _ => (layer.Width, layer.Height),
    };

    // sec 3.4: left edge of a text layer; width 0 anchors at x.
    public static int TextOriginX(string align, int x, int width, int imageWidth, int fontSize = 0) => align switch
    {
        "center" => width > 0 ? x + (width - imageWidth) / 2 : x - imageWidth / 2,
        "right" => width > 0 ? x + width - imageWidth : x - imageWidth + TextInset(align, fontSize),
        _ => width > 0 ? x : x + TextInset(align, fontSize),
    };

    // Horizontal pad of a width-0 text layer: fontSize / 6 rounded half away from zero; left +, right -, centre 0.
    public static int TextInset(string align, int fontSize)
    {
        if (fontSize <= 0 || align == "center") return 0;
        int pad = (int)Math.Round(fontSize / 6.0, MidpointRounding.AwayFromZero);
        return align == "right" ? -pad : pad;
    }

    // S06 catalogue type Text (legacy aliases resolve through the same catalogue the numeric path uses).
    private static bool IsTextKey(string key) =>
        OpenTurzx.Core.Telemetry.TelemetryCatalogue.Resolve(key)?.Type == OpenTurzx.Core.Telemetry.TelemetryValueType.Text;

    // UD 2026-12-12 (S07:25,106): weather.text without data renders blank, never "--"; other text keys keep "--".
    private static string MissingText(OpenBinding b) =>
        b.Key.Equals("weather.text", StringComparison.Ordinal) ? string.Empty : "--";

    // Shared label text for a numeric binding (renderer + geometry). net.up/net.down without an explicit unit follow netMode (S29).
    internal static string FormatBindingText(IRenderData? data, OpenBinding b, OpenTurzx.Core.Telemetry.NetUnitMode netMode)
    {
        if (IsTextKey(b.Key)) return data?.GetText(RenderDataKey.For(b)) is { Length: > 0 } t ? t : MissingText(b);
        double? v = data?.GetValue(RenderDataKey.For(b));
        string? unit = b.Unit;
        int? decimals = b.Decimals;
        var row = OpenTurzx.Core.Telemetry.TelemetryCatalogue.Resolve(b.Key);
        if (v is { } raw && string.IsNullOrEmpty(unit) && row?.NeutralId is "net.up" or "net.down")
            (v, unit) = OpenTurzx.Core.Telemetry.NetRate.Scale(raw, netMode);
        else if (row is { } r && r.NeutralId is not ("net.up" or "net.down"))
        {
            if (unit is null) unit = DefaultUnit(r);
            decimals ??= r.Decimals;
        }
        return ValueFormatter.Format(v, decimals, unit, b.ShowUnit, b.Fahrenheit || (data is { } d && OpenThemeRenderer.IsGlobalF(d, b)));
    }

    private static string? DefaultUnit(OpenTurzx.Core.Telemetry.TelemetryRow row) =>
        row.NeutralId is "cpu.temp" or "gpu.temp" or "disk.temp" ? "\u00B0" : row.Unit;

    // Text the renderer draws for text kinds; weather.text label blank without data (UD 2026-12-12, S07:25), other text keys "--". Null for other kinds.
    public static string? TextOf(OpenElement e, RenderGeometryContext ctx) => e switch
    {
        OpenLabelElement l => l.Binding is { } b
            ? (IsTextKey(b.Key)
                ? (ctx.Data?.GetText(RenderDataKey.For(b)) is { Length: > 0 } t ? t : MissingText(b))
                : FormatBindingText(ctx.Data, b, ctx.NetMode))
            : l.Text,
        OpenDateTimeElement d => DateFormatter.Format(d.Pattern, ctx.LocalNow, ctx.Culture ?? System.Globalization.CultureInfo.CurrentCulture),
        OpenWeatherElement w => WeatherText.For(w, ctx.Data, ctx.WindName, ctx.Fahrenheit?.Invoke() ?? (ctx.Data is OpenTurzx.Core.Frames.OptionsRenderData { Options.Fahrenheit: true }), ctx.LevelWord, ctx.MoonName, ctx.FeelsWord),
        _ => null,
    };

    // Unrotated box (origin = top-left, size) for any element kind, as the renderer lays it out.
    public static (double X, double Y, double W, double H) Box(OpenElement e, RenderGeometryContext ctx)
    {
        string? text = TextOf(e, ctx);
        if (e is OpenWeatherElement wxf && (string.Equals(wxf.DisplayMode, "forecast3Row", StringComparison.OrdinalIgnoreCase)
            || string.Equals(wxf.DisplayMode, "forecast3Col", StringComparison.OrdinalIgnoreCase)))
        {
            bool isRow = string.Equals(wxf.DisplayMode, "forecast3Row", StringComparison.OrdinalIgnoreCase);
            int bw = wxf.Width > 0 ? wxf.Width : (isRow ? 360 : 250);
            int bh = wxf.Height > 0 ? wxf.Height : (isRow ? 120 : 168);
            return (wxf.X, wxf.Y, bw, bh);
        }
        if (e is OpenWeatherElement wx
            && !string.Equals(wx.DisplayMode, "text", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(wx.DisplayMode, "moonText", StringComparison.OrdinalIgnoreCase))
        {
            bool isMoon = (wx.DisplayMode ?? "").StartsWith("moon", StringComparison.OrdinalIgnoreCase);
            bool hasIcon = isMoon || !string.IsNullOrEmpty(ctx.Data?.Weather?.Current?.Icon);
            int sz = hasIcon ? Math.Clamp(wx.IconSize, 8, 512) : 0;
            if (string.Equals(wx.DisplayMode, "icon", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wx.DisplayMode, "moonIcon", StringComparison.OrdinalIgnoreCase))
            {
                if (sz <= 0) return (wx.X, wx.Y, 1, 1);
                return (TextOriginX(wx.Font.Align, wx.X, wx.Width, sz), wx.Y, sz, sz);
            }
            var (tl, _, _) = string.IsNullOrEmpty(text) || ctx.Text is null
                ? (null, 0, 0)
                : TextLayout.Place(ctx.Text, text, wx.Font, 0xFFFFFFFFu, wx.X, wx.Y, 0, ctx.Assets);
            int tw = tl?.Width ?? 0;
            int th = tl?.Height ?? 0;
            if (sz <= 0 && tw <= 0) return (wx.X, wx.Y, 1, 1);
            int gap = sz > 0 && tw > 0 ? Math.Max(0, wx.IconGap) : 0;
            bool vertical = string.Equals(wx.IconPosition, "top", StringComparison.OrdinalIgnoreCase)
                || string.Equals(wx.IconPosition, "bottom", StringComparison.OrdinalIgnoreCase);
            int w = vertical ? Math.Max(sz, tw) : sz + gap + tw;
            int h = vertical ? sz + gap + th : Math.Max(sz, th);
            return (TextOriginX(wx.Font.Align, wx.X, wx.Width, w), wx.Y, Math.Max(w, 1), Math.Max(h, 1));
        }
        if (e is OpenLabelElement or OpenDateTimeElement or OpenWeatherElement)
        {
            OpenFont font = e switch
            {
                OpenLabelElement l => l.Font,
                OpenDateTimeElement d => d.Font,
                _ => ((OpenWeatherElement)e).Font,
            };
            int width = e switch
            {
                OpenLabelElement l => l.Width,
                OpenDateTimeElement d => d.Width,
                _ => ((OpenWeatherElement)e).Width,
            };
            var (layer, x, y) = string.IsNullOrEmpty(text) || ctx.Text is null
                ? (null, 0, 0)
                : TextLayout.Place(ctx.Text, text, font, 0xFFFFFFFFu, e.X, e.Y, width, ctx.Assets);
            if (layer is null) return (e.X, e.Y, 1, 1); // nothing drawn: keep a selectable 1 px box
            return (x, y, layer.Width, layer.Height);
        }
        if (e is OpenImageElement i)
        {
            Bgra32Image? layer = i.Width > 0 && i.Height > 0 ? null
                : ctx.Assets is not null && ctx.Decoder is not null && ctx.Assets.TryGetValue(i.Source, out byte[]? bytes)
                    ? ctx.Decoder.Decode(i.Source, bytes) : null;
            (double w, double h) = layer is null
                ? (Math.Max(i.Width, 1), Math.Max(i.Height, 1))
                : BoxSize(e, layer);
            return (e.X, e.Y, w, h);
        }
        if (e is OpenBarElement or OpenRingElement or OpenChartElement or OpenNeedleElement)
        {
            (double w, double h) = BoxSize(e, null!);
            return (e.X, e.Y, w, h);
        }
        if (e is OpenHandElement hand) return (hand.PivotX - 8, hand.PivotY - 8, 16, 16); // pivot-containing placeholder
        return (e.X, e.Y, 1, 1);
    }
}
