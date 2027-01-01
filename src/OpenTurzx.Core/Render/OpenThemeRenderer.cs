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
    public Func<string, string>? MoonPhaseNameSource { get; init; }
    public Func<string>? FeelsWordSource { get; init; }
    // T369: global units seam ("imperial" -> Fahrenheit, else Celsius).
    public Func<bool>? FahrenheitSource { get; init; }
    // T434: editor preview draws the video still as a normal layer (default off: thumbnails/device frames unchanged).
    public bool DrawVideoStill { get; init; }
    private readonly IImageDecoder _decoder;
    private readonly ITextRasterizer? _text;
    private IReadOnlyDictionary<string, byte[]>? _fontAssets;
    private readonly IShapeRasterizer? _shapes;
    private readonly Dictionary<string, (Bgra32Image? Layer, int Ox, int Oy)> _staticElementCache = new(StringComparer.Ordinal);
    // Content hash per asset array, computed once: same-named assets of equal length must not share a layer.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<byte[], string> AssetHashes = new();
    private string? _backdropKey;
    private uint[]? _backdropPixels;
    private int _backdropW, _backdropH;

    // S03/S06 2.x: session-wide Fahrenheit applies to temperature keys only.
    internal static bool IsGlobalF(IRenderData data, OpenBinding b) =>
        data is OpenTurzx.Core.Frames.OptionsRenderData { Options.Fahrenheit: true }
        && RenderDataKey.For(b) is "cpu.temp" or "cpu.temp.avg" or "cpu.temp.max" or "gpu.temp" or "disk.temp"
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

    private Bgra32Image? _loadingLogo;
    private bool _loadingLogoLoaded;

    private Bgra32Image? GetLoadingLogo()
    {
        if (_loadingLogoLoaded) return _loadingLogo;
        _loadingLogoLoaded = true;
        try
        {
            using var stream = typeof(OpenThemeRenderer).Assembly.GetManifestResourceStream("OpenTurzx.Core.Resources.loading-logo.png");
            if (stream is null) return null;
            using var ms = new System.IO.MemoryStream();
            stream.CopyTo(ms);
            var img = _decoder.Decode("loading-logo.png", ms.ToArray());
            if (img is { Width: > 0, Height: > 0 }) _loadingLogo = img;
        }
        catch { }
        return _loadingLogo;
    }

    // Clean startup loading splash rendered to the exact panel canvas size in the active GUI language.
    // Draws the embedded transparent Open-TURZX-OWM logo (dynamically scaled to fit both width and height)
    // above the localized loading text; falls back cleanly to text-only if no image decoder is available.
    public Bgra32Image RenderLoading(int width, int height, string title, string subtitle = "Open TURZX-OWM")
    {
        int w = Math.Max(1, width), h = Math.Max(1, height);
        var frame = Raster.NewLayer(w, h);
        Raster.Fill(frame, 0xFF0D1117u);
        int minDim = Math.Min(w, h);
        string text = string.IsNullOrWhiteSpace(title) ? "LOADING ..." : title;

        var logo = GetLoadingLogo();
        if (logo is not null && w >= 64 && h >= 64)
        {
            double aspect = (double)logo.Width / logo.Height;
            double maxLogoW = Math.Min(w * 0.62, Math.Min(Math.Max(16, w - 32), 620.0));
            double maxLogoH = Math.Min(h * 0.40, Math.Min(Math.Max(16, h - 60), 230.0));
            double logoW = maxLogoW;
            double logoH = logoW / aspect;
            if (logoH > maxLogoH)
            {
                logoH = maxLogoH;
                logoW = logoH * aspect;
            }
            int lw = Math.Max(1, (int)Math.Round(logoW));
            int lh = Math.Max(1, (int)Math.Round(logoH));
            var scaledLogo = Raster.ResizeArea(logo, lw, lh);

            int textPx = (int)Math.Clamp(Math.Round(minDim / 15.0), 14, 34);
            var textFont = new OpenFont { Family = "Segoe UI", Size = textPx, Bold = true, Color = "#A5B9D0", Align = "center" };
            var (tLayer, tx, _) = DrawText(text, textFont, 0, 0, w);
            int gap = (int)Math.Clamp(Math.Round(lh * 0.28), 10, 34);
            int totalH = lh + (tLayer is not null ? gap + tLayer.Height : 0);
            int topY = Math.Max(0, (h - totalH) / 2);
            int logoX = Math.Max(0, (w - lw) / 2);

            Raster.Composite(frame, scaledLogo, logoX, topY, 255);
            if (tLayer is not null)
                Raster.Composite(frame, tLayer, tx, topY + lh + gap, 255);
            return frame;
        }

        int titlePx = (int)Math.Clamp(Math.Round(minDim / 8.5), 18, 52);
        int subPx = (int)Math.Clamp(Math.Round(titlePx * 0.42), 11, 20);
        var titleFont = new OpenFont { Family = "Segoe UI", Size = titlePx, Bold = true, Color = "#E6EDF3", Align = "center" };
        var subFont = new OpenFont { Family = "Segoe UI", Size = subPx, Bold = false, Color = "#6E7681", Align = "center" };
        var (ftLayer, ftx, _) = DrawText(text, titleFont, 0, 0, w);
        var (sLayer, sx, _) = string.IsNullOrWhiteSpace(subtitle) ? (null, 0, 0) : DrawText(subtitle, subFont, 0, 0, w);
        int fgap = Math.Max(6, subPx / 2);
        int ftotalH = (ftLayer?.Height ?? 0) + (sLayer is not null ? fgap + sLayer.Height : 0);
        int ftopY = Math.Max(0, (h - ftotalH) / 2);
        if (ftLayer is not null)
        {
            Raster.Composite(frame, ftLayer, ftx, ftopY, 255);
            ftopY += ftLayer.Height + fgap;
        }
        if (sLayer is not null)
            Raster.Composite(frame, sLayer, sx, ftopY, 255);
        return frame;
    }

    // Pre-logon / lock-screen standby splash: dynamically scaled Open-TURZX-OWM logo above live clock & localized date.
    public Bgra32Image RenderStandby(int width, int height, DateTime localNow, bool use12Hour = false, System.Globalization.CultureInfo? culture = null)
    {
        int w = Math.Max(1, width), h = Math.Max(1, height);
        var frame = Raster.NewLayer(w, h);
        Raster.Fill(frame, 0xFF0D1117u);
        int minDim = Math.Min(w, h);
        var c = culture ?? CultureSource?.Invoke() ?? System.Globalization.CultureInfo.CurrentCulture;

        string timeText = use12Hour ? localNow.ToString("h:mm tt", c) : localNow.ToString("HH:mm", c);
        string rawDate = localNow.ToString("D", c);
        string dateText = rawDate.Length > 1 ? char.ToUpper(rawDate[0], c) + rawDate.Substring(1) : rawDate;

        Bgra32Image? scaledLogo = null;
        var logo = GetLoadingLogo();
        if (logo is not null && w >= 64 && h >= 64)
        {
            double aspect = (double)logo.Width / logo.Height;
            double maxLogoW = Math.Min(w * 0.56, Math.Min(Math.Max(16, w - 32), 540.0));
            double maxLogoH = Math.Min(h * 0.30, Math.Min(Math.Max(16, h - 80), 175.0));
            double logoW = maxLogoW;
            double logoH = logoW / aspect;
            if (logoH > maxLogoH)
            {
                logoH = maxLogoH;
                logoW = logoH * aspect;
            }
            scaledLogo = Raster.ResizeArea(logo, Math.Max(1, (int)Math.Round(logoW)), Math.Max(1, (int)Math.Round(logoH)));
        }

        int timePx = (int)Math.Clamp(Math.Round(minDim / 7.5), 22, 68);
        int datePx = (int)Math.Clamp(Math.Round(timePx * 0.36), 12, 24);
        var timeFont = new OpenFont { Family = "Segoe UI", Size = timePx, Bold = true, Color = "#E6EDF3", Align = "center" };
        var dateFont = new OpenFont { Family = "Segoe UI", Size = datePx, Bold = false, Color = "#8B949E", Align = "center" };
        var (timeLayer, timeX, _) = DrawText(timeText, timeFont, 0, 0, w);
        var (dateLayer, dateX, _) = DrawText(dateText, dateFont, 0, 0, w);

        int gapLogo = scaledLogo is not null ? (int)Math.Clamp(Math.Round(scaledLogo.Height * 0.24), 10, 30) : 0;
        int gapDate = (int)Math.Clamp(Math.Round(datePx * 0.35), 4, 12);
        int totalH = (scaledLogo?.Height ?? 0)
            + (scaledLogo is not null && timeLayer is not null ? gapLogo : 0)
            + (timeLayer?.Height ?? 0)
            + (timeLayer is not null && dateLayer is not null ? gapDate : 0)
            + (dateLayer?.Height ?? 0);

        int y = Math.Max(0, (h - totalH) / 2);
        if (scaledLogo is not null)
        {
            Raster.Composite(frame, scaledLogo, Math.Max(0, (w - scaledLogo.Width) / 2), y, 255);
            y += scaledLogo.Height + gapLogo;
        }
        if (timeLayer is not null)
        {
            Raster.Composite(frame, timeLayer, timeX, y, 255);
            y += timeLayer.Height + gapDate;
        }
        if (dateLayer is not null)
        {
            Raster.Composite(frame, dateLayer, dateX, y, 255);
        }
        return frame;
    }

    private Bgra32Image RenderCore(OpenThemeDocument doc, IRenderData data, DateTime localNow, bool fillBackground)
    {
        ArgumentNullException.ThrowIfNull(doc);
        _fontAssets = doc.Assets;
        int w = doc.Canvas.Width, h = doc.Canvas.Height;
        bool forceStill = data is OpenTurzx.Core.Frames.OptionsRenderData { Options.DrawVideoStill: true };
        bool drawBg = fillBackground || forceStill;
        bool drawStill = (fillBackground && DrawVideoStill) || forceStill;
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

        // Fast-path: bake background + all leading visible static elements into one cached uint[] backdrop.
        int startIndex = 0;
        var frame = Raster.NewLayer(w, h);
        if (!hide)
        {
            var sb = new System.Text.StringBuilder(256);
            sb.Append(w).Append('x').Append(h).Append('|').Append(drawBg ? doc.Background : "transparent");
            int prefixEnd = 0;
            for (int i = 0; i < doc.Elements.Count; i++)
            {
                OpenElement e = doc.Elements[i];
                if (!e.Visible || (hiddenLayers is not null && !string.IsNullOrEmpty(e.LayerId) && hiddenLayers.Contains(e.LayerId)))
                {
                    prefixEnd = i + 1;
                    continue;
                }
                string? sk = StaticKey(doc, e);
                if (sk is null) break;
                sb.Append('\n').Append(sk).Append('|').Append(e.Alpha);
                prefixEnd = i + 1;
            }
            string bKey = sb.ToString();
            if (_backdropPixels is not null && _backdropW == w && _backdropH == h && string.Equals(_backdropKey, bKey, StringComparison.Ordinal))
            {
                Array.Copy(_backdropPixels, frame.Pixels, _backdropPixels.Length);
                startIndex = prefixEnd;
            }
            else
            {
                if (drawBg) Raster.Fill(frame, Raster.ParseColour(doc.Background) | 0xFF000000u);
                for (int i = 0; i < prefixEnd; i++)
                {
                    OpenElement e = doc.Elements[i];
                    if (!e.Visible || (hiddenLayers is not null && !string.IsNullOrEmpty(e.LayerId) && hiddenLayers.Contains(e.LayerId))) continue;
                    var (layer, ox, oy) = GetOrRenderStatic(doc, e, w, h, drawStill);
                    if (layer is not null) Raster.Composite(frame, layer, ox, oy, Math.Clamp(e.Alpha, 0, 255));
                }
                _backdropPixels = (uint[])frame.Pixels.Clone();
                _backdropW = w;
                _backdropH = h;
                _backdropKey = bKey;
                startIndex = prefixEnd;
            }
        }
        else if (drawBg)
        {
            Raster.Fill(frame, Raster.ParseColour(doc.Background) | 0xFF000000u);
        }

        bool first = true;
        bool forced = false;
        for (int i = startIndex; i < doc.Elements.Count; i++)
        {
            OpenElement e = doc.Elements[i];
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

            Bgra32Image? layer;
            int ox, oy;
            if (!forced && StaticKey(doc, e) is not null)
            {
                (layer, ox, oy) = GetOrRenderStatic(doc, e, w, h, drawStill);
            }
            else
            {
                (layer, ox, oy) = RenderLayer(doc, e, data, localNow, w, h, drawStill);
                if (layer is not null && e is not OpenHandElement && e.Rotation != 0)
                {
                    (double bw, double bh) = RenderGeometry.BoxSize(e, layer);
                    layer = Raster.Rotate(layer, ox, oy, (e is OpenLabelElement or OpenDateTimeElement ? ox : e.X) + bw / 2.0, (e is OpenLabelElement or OpenDateTimeElement ? oy : e.Y) + bh / 2.0, e.Rotation, w, h);
                    ox = 0;
                    oy = 0;
                }
            }
            if (layer is null) continue;
            Raster.Composite(frame, layer, ox, oy, Math.Clamp(e.Alpha, 0, 255));
        }
        return frame;
    }

    private static string? StaticKey(OpenThemeDocument doc, OpenElement e)
    {
        if (e is OpenLabelElement lbl && lbl.Binding is null)
        {
            OpenFont f = lbl.Font;
            long id = f.FontAsset != null && doc.Assets.TryGetValue(f.FontAsset, out byte[]? fontBytes) ? FontResolver.AssetId(fontBytes) : 0;
            return $"L|{lbl.Text}|{f.Family}|{f.Size}|{f.Bold}|{f.LetterSpacing}|{f.Align}|{f.Color}|{f.Gradient?.To}|{f.Gradient?.Direction}|{f.FontAsset}|{id}|{string.Join('\u001f', f.Fallback ?? Array.Empty<string>())}|{lbl.X}|{lbl.Y}|{lbl.Width}|{lbl.Rotation}|{doc.Canvas.Width}x{doc.Canvas.Height}";
        }
        if (e is OpenImageElement img && RenderRules.HasAsset(doc, img.Source) && doc.Assets.TryGetValue(img.Source, out byte[]? bytes))
        {
            string hash = AssetHashes.GetValue(bytes, static b => System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)));
            return $"I|{img.Source}|{hash}|{img.Width}|{img.Height}|{img.X}|{img.Y}|{img.Rotation}|{doc.Canvas.Width}x{doc.Canvas.Height}";
        }
        return null;
    }

    private (Bgra32Image? Layer, int Ox, int Oy) GetOrRenderStatic(OpenThemeDocument doc, OpenElement e, int w, int h, bool drawStill)
    {
        string key = StaticKey(doc, e)!;
        if (_staticElementCache.TryGetValue(key, out var cached)) return cached;
        if (_staticElementCache.Count > 512) _staticElementCache.Clear();
        var (layer, ox, oy) = RenderLayer(doc, e, EmptyRenderData.Instance, DateTime.MinValue, w, h, drawStill);
        if (layer is not null && e.Rotation != 0)
        {
            (double bw, double bh) = RenderGeometry.BoxSize(e, layer);
            layer = Raster.Rotate(layer, ox, oy, (e is OpenLabelElement ? ox : e.X) + bw / 2.0, (e is OpenLabelElement ? oy : e.Y) + bh / 2.0, e.Rotation, w, h);
            ox = 0;
            oy = 0;
        }
        var entry = (layer, ox, oy);
        _staticElementCache[key] = entry;
        return entry;
    }

    private sealed class EmptyRenderData : IRenderData
    {
        public static readonly EmptyRenderData Instance = new();
        public double? GetValue(string key) => null;
        public string? GetText(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public IWeatherRenderData? Weather => null;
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
            OpenBarElement effBar = bar.Thresholds?.ResolveColor(rate) is { } tc
                ? new OpenBarElement
                {
                    Id = bar.Id, Kind = bar.Kind, X = bar.X, Y = bar.Y, Rotation = bar.Rotation, Alpha = bar.Alpha,
                    Visible = bar.Visible, Binding = bar.Binding, Direction = bar.Direction, Length = bar.Length,
                    Thickness = bar.Thickness, CornerRadius = bar.CornerRadius, BorderWidth = bar.BorderWidth,
                    KnobSize = bar.KnobSize, TrackVisible = bar.TrackVisible, TrackFilled = bar.TrackFilled,
                    FillColor = tc, TrackColor = bar.TrackColor, FillAlpha = bar.FillAlpha, TrackAlpha = bar.TrackAlpha,
                    Gradient = null, Segments = bar.Segments, Thresholds = bar.Thresholds,
                }
                : bar;
            if (_shapes?.DrawBar(effBar, rate) is { } shape) return Placed(effBar, shape);
            return (BarRenderer.Draw(effBar, rate, w, h), 0, 0);
        }
        if (e is OpenRingElement ring && RenderRules.IsBound(ring))
        {
            double rate = BarRenderer.Rate(ring.Binding!, GlobalF(data, ring.Binding!));
            OpenRingElement effRing = ring.Thresholds?.ResolveColor(rate) is { } tc
                ? new OpenRingElement
                {
                    Id = ring.Id, Kind = ring.Kind, X = ring.X, Y = ring.Y, Rotation = ring.Rotation, Alpha = ring.Alpha,
                    Visible = ring.Visible, Binding = ring.Binding, Diameter = ring.Diameter, Thickness = ring.Thickness,
                    StartAngle = ring.StartAngle, Sweep = ring.Sweep, Reverse = ring.Reverse, RoundCaps = ring.RoundCaps,
                    TrackVisible = ring.TrackVisible, FillColor = tc, TrackColor = ring.TrackColor,
                    FillAlpha = ring.FillAlpha, TrackAlpha = ring.TrackAlpha, Gradient = null,
                    Segments = ring.Segments, Thresholds = ring.Thresholds, Border = ring.Border,
                }
                : ring;
            if (_shapes?.DrawRing(effRing, rate) is { } shape) return Placed(effRing, shape);
            return (RingRenderer.Draw(effRing, rate, w, h), 0, 0);
        }
        if (e is OpenNeedleElement needle && RenderRules.IsBound(needle))
        {
            double rate = BarRenderer.Rate(needle.Binding!, GlobalF(data, needle.Binding!));
            Bgra32Image? customImg = needle.NeedleStyle == "custom" && RenderRules.HasAsset(doc, needle.Source)
                && doc.Assets.TryGetValue(needle.Source, out byte[]? nbytes)
                ? _decoder.Decode(needle.Source, nbytes)
                : null;
            if (_shapes?.DrawNeedle(needle, rate, customImg) is { } shape) return Placed(needle, shape);
            return (NeedleRenderer.Draw(needle, rate, w, h, customImg), 0, 0);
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
        if (string.Equals(mode, "forecast3Row", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "forecast3Col", StringComparison.OrdinalIgnoreCase))
            return DrawForecast3(wx, data, string.Equals(mode, "forecast3Row", StringComparison.OrdinalIgnoreCase));
        bool isMoon = mode.StartsWith("moon", StringComparison.OrdinalIgnoreCase);
        if (string.Equals(mode, "text", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "moonText", StringComparison.OrdinalIgnoreCase))
            return DrawText(WeatherText.For(wx, data, WindNameSource, globalF, LevelWordSource, MoonPhaseNameSource, FeelsWordSource), wx.Font, wx.X, wx.Y, wx.Width);

        string? iconCode = isMoon
            ? $"moon:{WeatherText.ResolveMoon(data).SpriteIndex}"
            : data?.Weather?.Current?.Icon;
        Bgra32Image? icon = null;
        if (!string.IsNullOrEmpty(iconCode) && _shapes is not null)
        {
            string col = !string.IsNullOrEmpty(wx.IconColor) ? wx.IconColor : wx.Font.Color;
            uint monoArgb = Raster.ParseColour(col) | 0xFF000000u;
            icon = _shapes.DrawWeatherIcon(iconCode, wx.IconSize, wx.IconSet, monoArgb);
        }

        if (string.Equals(mode, "icon", StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, "moonIcon", StringComparison.OrdinalIgnoreCase))
        {
            if (icon is null) return (null, 0, 0);
            int ix = RenderGeometry.TextOriginX(wx.Font.Align, wx.X, wx.Width, icon.Width);
            return (icon, ix, wx.Y);
        }

        // "both" or "moonBoth": icon + text with identical IconPosition / IconTextAlign / IconGap layout
        var (textLayer, _, _) = DrawText(WeatherText.For(wx, data, WindNameSource, globalF, LevelWordSource, MoonPhaseNameSource, FeelsWordSource), wx.Font, wx.X, wx.Y, 0);
        if (icon is null && textLayer is null) return (null, 0, 0);
        if (icon is null) return DrawText(WeatherText.For(wx, data, WindNameSource, globalF, LevelWordSource, MoonPhaseNameSource, FeelsWordSource), wx.Font, wx.X, wx.Y, wx.Width);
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


    private (Bgra32Image? Layer, int X, int Y) DrawForecast3(OpenWeatherElement wx, IRenderData data, bool isRow)
    {
        var days = data?.Weather?.Current?.Forecast;
        if (days is null || days.Count == 0) return (null, 0, 0);
        // The element flag converts Celsius source values; global imperial data already arrives converted.
        bool globalUnits = FahrenheitSource?.Invoke() ?? (data is OpenTurzx.Core.Frames.OptionsRenderData { Options.Fahrenheit: true });
        if (wx.Fahrenheit && !globalUnits)
        {
            days = days.Select(day => day with
            {
                Min = OpenTurzx.Core.Telemetry.TelemetryTransforms.Fahrenheit(day.Min),
                Max = OpenTurzx.Core.Telemetry.TelemetryTransforms.Fahrenheit(day.Max),
            }).ToList();
        }
        int count = Math.Min(3, days.Count);
        int boxW = wx.Width > 0 ? wx.Width : (isRow ? 360 : 250);
        int boxH = wx.Height > 0 ? wx.Height : (isRow ? 120 : 168);
        var canvas = new Bgra32Image(boxW, boxH, new uint[boxW * boxH]);
        int gap = Math.Max(0, wx.IconGap);
        string col = !string.IsNullOrEmpty(wx.IconColor) ? wx.IconColor : wx.Font.Color;
        uint monoArgb = Raster.ParseColour(col) | 0xFF000000u;
        var culture = CultureSource?.Invoke() ?? System.Globalization.CultureInfo.CurrentUICulture;
        var subFont = new OpenFont
        {
            Family = wx.Font.Family,
            Size = Math.Max(9, (int)Math.Round(wx.Font.Size * 0.82)),
            Bold = false,
            Color = wx.Font.Color,
            Align = wx.Font.Align,
            FontAsset = wx.Font.FontAsset,
            Fallback = wx.Font.Fallback,
        };

        if (isRow)
        {
            int slotW = Math.Max(1, (boxW - gap * (count - 1)) / count);
            for (int i = 0; i < count; i++)
            {
                var d = days[i];
                int sx = i * (slotW + gap);
                string dayLbl = d.Date.ToString("ddd", culture).ToUpper(culture);
                var (dl, _, _) = DrawText(dayLbl, subFont, 0, 0, 0);
                int y = 2;
                if (dl is not null) { Blit(canvas, dl, sx + (slotW - dl.Width) / 2, y); y += dl.Height + 3; }

                int iconSz = Math.Clamp(wx.IconSize, 12, Math.Max(12, Math.Min(slotW - 4, boxH / 2)));
                var ic = _shapes?.DrawWeatherIcon(d.Icon, iconSz, wx.IconSet, monoArgb);
                if (ic is not null) { Blit(canvas, ic, sx + (slotW - ic.Width) / 2, y); y += ic.Height + 3; }

                string tempLbl = $"{Math.Round(d.Min):0}°/{Math.Round(d.Max):0}°";
                var (tl, _, _) = DrawText(tempLbl, wx.Font, 0, 0, 0);
                if (tl is not null) { Blit(canvas, tl, sx + (slotW - tl.Width) / 2, y); y += tl.Height + 2; }

                if (wx.ShowPop)
                {
                    var (pl, _, _) = DrawText($"{d.PopPct}%", subFont, 0, 0, 0);
                    if (pl is not null) Blit(canvas, pl, sx + (slotW - pl.Width) / 2, y);
                }
            }
        }
        else
        {
            int slotH = Math.Max(1, (boxH - gap * (count - 1)) / count);
            for (int i = 0; i < count; i++)
            {
                var d = days[i];
                int sy = i * (slotH + gap);
                int iconSz = Math.Clamp(wx.IconSize, 12, Math.Max(12, slotH - 4));
                var ic = _shapes?.DrawWeatherIcon(d.Icon, iconSz, wx.IconSet, monoArgb);
                int tx = 4;
                if (ic is not null) { Blit(canvas, ic, tx, sy + (slotH - ic.Height) / 2); tx += ic.Width + 8; }

                string dayLbl = d.Date.ToString("ddd", culture).ToUpper(culture);
                if (wx.ShowPop) dayLbl += $"  {d.PopPct}%";
                var (dl, _, _) = DrawText(dayLbl, subFont, 0, 0, 0);
                if (dl is not null) Blit(canvas, dl, tx, sy + (slotH - dl.Height) / 2);

                string tempLbl = $"{Math.Round(d.Min):0}°/{Math.Round(d.Max):0}°";
                var (tl, _, _) = DrawText(tempLbl, wx.Font, 0, 0, 0);
                if (tl is not null) Blit(canvas, tl, boxW - tl.Width - 4, sy + (slotH - tl.Height) / 2);
            }
        }

        return (canvas, wx.X, wx.Y);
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
        return TextLayout.Place(_text, text, font, argb, x, y, width, _fontAssets);
    }
}
