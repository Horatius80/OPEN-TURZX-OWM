// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenTurzx.Core.OpenTheme;

// S03 sec 6/7 writer. Known properties in spec table order, unknown ones after in original order.
// Assets follow theme.json in ordinal order; store for already-compressed media/fonts, deflate otherwise.
public static class OpenThemeWriter
{
    private static readonly DateTimeOffset FixedTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] RootKnown =
        { "schemaVersion", "name", "author", "canvas", "background", "refreshMs", "videoFrameRate", "preview", "layers", "elements", "meta" };
    private static readonly string[] CanvasKnown = { "width", "height" };
    private static readonly string[] CommonKnown = { "kind", "id", "title", "x", "y", "visible", "locked", "layerId", "rotation", "alpha", "binding" };
    private static readonly string[] BindingKnown =
        { "key", "sub", "min", "max", "invert", "decimals", "unit", "showUnit", "fahrenheit", "history" };
    private static readonly string[] FontKnown =
        { "family", "fallback", "fontAsset", "size", "bold", "letterSpacing", "align", "color", "gradient" };
    private static readonly string[] GradientKnown = { "to", "direction" };
    private static readonly string[] RingSegKnown = { "arc", "gap" };
    private static readonly string[] BarSegKnown = { "length", "gap" };

    public static void Save(OpenThemeDocument document, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(stream);

        byte[] json = BuildJson(document);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        ZipArchiveEntry entry = zip.CreateEntry("theme.json", CompressionLevel.Optimal);
        entry.LastWriteTime = FixedTime;
        Stream s = entry.Open();
        s.Write(json, 0, json.Length);
        s.Dispose();
        foreach (string name in document.Assets.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            byte[] data = document.Assets[name];
            ZipArchiveEntry ae = zip.CreateEntry(name, IsStored(name) ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
            ae.LastWriteTime = FixedTime;
            using Stream os = ae.Open();
            os.Write(data, 0, data.Length);
        }
    }

    private static bool IsStored(string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        return ext is ".png" or ".jpg" or ".jpeg" or ".mp4" or ".ttf" or ".otf" or ".woff" or ".woff2";
    }

    private static byte[] BuildJson(OpenThemeDocument d)
    {
        using var ms = new MemoryStream();
        var options = new JsonWriterOptions
        {
            Indented = true,
            IndentCharacter = ' ',
            IndentSize = 2,
            NewLine = "\n",
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        using (var w = new Utf8JsonWriter(ms, options))
        {
            JsonElement raw = d.Raw;
            w.WriteStartObject();
            w.WriteString("schemaVersion", d.SchemaVersion);
            w.WriteString("name", d.Name);
            w.WriteString("author", d.Author);
            w.WriteStartObject("canvas");
            w.WriteNumber("width", d.Canvas.Width);
            w.WriteNumber("height", d.Canvas.Height);
            Extras(w, Sub(raw, "canvas"), CanvasKnown);
            w.WriteEndObject();
            w.WriteString("background", d.Background);
            w.WriteNumber("refreshMs", d.RefreshMs);
            w.WriteNumber("videoFrameRate", d.VideoFrameRate);
            if (d.Preview is not null) w.WriteString("preview", d.Preview);
            if (d.Layers.Count > 0)
            {
                w.WriteStartArray("layers");
                foreach (OpenLayer l in d.Layers)
                {
                    w.WriteStartObject();
                    w.WriteString("id", l.Id);
                    w.WriteString("name", l.Name);
                    w.WriteBoolean("visible", l.Visible);
                    if (l.Locked) w.WriteBoolean("locked", true);
                    if (l.Collapsed) w.WriteBoolean("collapsed", true);
                    if (l.IsBackground) w.WriteBoolean("isBackground", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteStartArray("elements");
            foreach (OpenElement el in d.Elements) WriteElement(w, el);
            w.WriteEndArray();
            w.WriteStartObject("meta");
            foreach (KeyValuePair<string, JsonElement> kv in d.Meta)
            {
                w.WritePropertyName(kv.Key);
                kv.Value.WriteTo(w);
            }
            w.WriteEndObject();
            Extras(w, raw, RootKnown);
            w.WriteEndObject();
        }
        ms.WriteByte(10);
        return ms.ToArray();
    }

    private static JsonElement? Sub(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Object
            ? v : null;

    // Copies every property of raw (original order) whose name is not in known.
    private static void Extras(Utf8JsonWriter w, JsonElement? raw, string[] known)
    {
        if (raw is not JsonElement r || r.ValueKind != JsonValueKind.Object) return;
        foreach (JsonProperty p in r.EnumerateObject())
        {
            if (Array.IndexOf(known, p.Name) >= 0) continue;
            w.WritePropertyName(p.Name);
            p.Value.WriteTo(w);
        }
    }

    private static void WriteElement(Utf8JsonWriter w, OpenElement el)
    {
        if (el is OpenUnknownElement)
        {
            if (el.Raw.ValueKind == JsonValueKind.Object) el.Raw.WriteTo(w);
            else { w.WriteStartObject(); w.WriteString("kind", el.Kind); w.WriteEndObject(); }
            return;
        }

        var known = new List<string>(CommonKnown);
        w.WriteStartObject();
        w.WriteString("kind", el.Kind);
        w.WriteString("id", el.Id);
        w.WriteString("title", el.Title);
        w.WriteNumber("x", el.X);
        w.WriteNumber("y", el.Y);
        w.WriteBoolean("visible", el.Visible);
        if (el.Locked) w.WriteBoolean("locked", true);
        if (!string.IsNullOrEmpty(el.LayerId)) w.WriteString("layerId", el.LayerId);
        w.WriteNumber("rotation", el.Rotation);
        w.WriteNumber("alpha", el.Alpha);
        if (el.Binding is not null) WriteBinding(w, el.Binding, Sub(el.Raw, "binding"));
        else if (Sub(el.Raw, "binding") is JsonElement rb) { w.WritePropertyName("binding"); rb.WriteTo(w); }

        switch (el)
        {
            case OpenImageElement im:
                known.AddRange(new[] { "source", "width", "height" });
                w.WriteString("source", im.Source);
                w.WriteNumber("width", im.Width);
                w.WriteNumber("height", im.Height);
                break;
            case OpenVideoElement v:
                known.AddRange(new[] { "source", "still", "externalPath", "fit", "cropX", "cropY", "cropW", "cropH", "turn", "portraitMode" });
                if (v.Source is not null) w.WriteString("source", v.Source);
                if (v.Still is not null) w.WriteString("still", v.Still);
                if (v.ExternalPath is not null) w.WriteString("externalPath", v.ExternalPath);
                w.WriteString("fit", v.Fit);
                w.WriteNumber("cropX", v.CropX);
                w.WriteNumber("cropY", v.CropY);
                w.WriteNumber("cropW", v.CropW);
                w.WriteNumber("cropH", v.CropH);
                w.WriteNumber("turn", v.Turn);
                w.WriteBoolean("portraitMode", v.PortraitMode);
                break;
            case OpenLabelElement l:
                known.AddRange(new[] { "text", "font", "width" });
                w.WriteString("text", l.Text);
                WriteFont(w, l.Font, Sub(el.Raw, "font"));
                w.WriteNumber("width", l.Width);
                break;
            case OpenRingElement r:
                known.AddRange(new[]
                {
                    "diameter", "thickness", "startAngle", "sweep", "reverse", "roundCaps", "trackVisible", "fillColor",
                    "trackColor", "fillAlpha", "trackAlpha", "gradient", "segments", "thresholds", "border",
                });
                w.WriteNumber("diameter", r.Diameter);
                w.WriteNumber("thickness", r.Thickness);
                w.WriteNumber("startAngle", r.StartAngle);
                w.WriteNumber("sweep", r.Sweep);
                w.WriteBoolean("reverse", r.Reverse);
                w.WriteBoolean("roundCaps", r.RoundCaps);
                w.WriteBoolean("trackVisible", r.TrackVisible);
                w.WriteString("fillColor", r.FillColor);
                w.WriteString("trackColor", r.TrackColor);
                w.WriteNumber("fillAlpha", r.FillAlpha);
                w.WriteNumber("trackAlpha", r.TrackAlpha);
                if (r.Gradient is not null) WriteGradient(w, r.Gradient, Sub(el.Raw, "gradient"));
                if (r.Thresholds is not null) WriteThresholds(w, r.Thresholds);
                if (r.Segments is not null)
                {
                    w.WriteStartObject("segments");
                    w.WriteNumber("arc", r.Segments.Arc);
                    w.WriteNumber("gap", r.Segments.Gap);
                    Extras(w, Sub(el.Raw, "segments"), RingSegKnown);
                    w.WriteEndObject();
                }
                w.WriteBoolean("border", r.Border);
                break;
            case OpenBarElement b:
                known.AddRange(new[]
                {
                    "direction", "length", "thickness", "cornerRadius", "borderWidth", "knobSize", "trackVisible", "trackFilled",
                    "fillColor", "trackColor", "fillAlpha", "trackAlpha", "gradient", "segments", "thresholds",
                });
                w.WriteString("direction", b.Direction);
                w.WriteNumber("length", b.Length);
                w.WriteNumber("thickness", b.Thickness);
                w.WriteNumber("cornerRadius", b.CornerRadius);
                w.WriteNumber("borderWidth", b.BorderWidth);
                if (b.KnobSize > 0) w.WriteNumber("knobSize", b.KnobSize);
                w.WriteBoolean("trackVisible", b.TrackVisible);
                w.WriteBoolean("trackFilled", b.TrackFilled);
                w.WriteString("fillColor", b.FillColor);
                w.WriteString("trackColor", b.TrackColor);
                w.WriteNumber("fillAlpha", b.FillAlpha);
                w.WriteNumber("trackAlpha", b.TrackAlpha);
                if (b.Gradient is not null) WriteGradient(w, b.Gradient, Sub(el.Raw, "gradient"));
                if (b.Thresholds is not null) WriteThresholds(w, b.Thresholds);
                if (b.Segments is not null)
                {
                    w.WriteStartObject("segments");
                    w.WriteNumber("length", b.Segments.Length);
                    w.WriteNumber("gap", b.Segments.Gap);
                    Extras(w, Sub(el.Raw, "segments"), BarSegKnown);
                    w.WriteEndObject();
                }
                break;
            case OpenChartElement c:
                known.AddRange(new[]
                {
                    "width", "height", "columnWidth", "scale", "newestSide", "lineColor", "fillColor", "borderColor",
                    "lineWidth", "borderWidth",
                });
                w.WriteNumber("width", c.Width);
                w.WriteNumber("height", c.Height);
                w.WriteNumber("columnWidth", c.ColumnWidth);
                if (c.Scale is double sc) w.WriteNumber("scale", sc);
                w.WriteString("newestSide", c.NewestSide);
                w.WriteString("lineColor", c.LineColor);
                w.WriteString("fillColor", c.FillColor);
                w.WriteString("borderColor", c.BorderColor);
                w.WriteNumber("lineWidth", c.LineWidth);
                w.WriteNumber("borderWidth", c.BorderWidth);
                break;
            case OpenHandElement h:
                known.AddRange(new[] { "source", "part", "pivotX", "pivotY", "anchorX", "anchorY", "startAngle", "sweep", "smooth" });
                w.WriteString("source", h.Source);
                w.WriteString("part", h.Part);
                w.WriteNumber("pivotX", h.PivotX);
                w.WriteNumber("pivotY", h.PivotY);
                if (h.AnchorX is int ax) w.WriteNumber("anchorX", ax);
                if (h.AnchorY is int ay) w.WriteNumber("anchorY", ay);
                w.WriteNumber("startAngle", h.StartAngle);
                w.WriteNumber("sweep", h.Sweep);
                w.WriteBoolean("smooth", h.Smooth);
                break;
            case OpenNeedleElement nd:
                known.AddRange(new[]
                {
                    "diameter", "needleStyle", "source", "startAngle", "sweep", "reverse",
                    "needleColor", "accentColor", "lengthPct", "width", "rectAspect", "hubSize", "shadow", "thresholds",
                    "dialVisible", "dialBgStyle", "dialColor", "dialAlpha", "dialBorderWidth", "dialBorderColor",
                    "dialTickStyle", "dialTickColor", "dialTickSize", "dialUseThresholds",
                });
                w.WriteNumber("diameter", nd.Diameter);
                w.WriteString("needleStyle", nd.NeedleStyle);
                if (!string.IsNullOrEmpty(nd.Source)) w.WriteString("source", nd.Source);
                w.WriteNumber("startAngle", nd.StartAngle);
                w.WriteNumber("sweep", nd.Sweep);
                w.WriteBoolean("reverse", nd.Reverse);
                w.WriteString("needleColor", nd.NeedleColor);
                w.WriteString("accentColor", nd.AccentColor);
                w.WriteNumber("lengthPct", nd.LengthPct);
                w.WriteNumber("width", nd.Width);
                w.WriteNumber("rectAspect", nd.RectAspect);
                w.WriteNumber("hubSize", nd.HubSize);
                w.WriteBoolean("shadow", nd.Shadow);
                if (nd.Thresholds is not null) WriteThresholds(w, nd.Thresholds);
                w.WriteBoolean("dialVisible", nd.DialVisible);
                w.WriteString("dialBgStyle", nd.DialBgStyle);
                w.WriteString("dialColor", nd.DialColor);
                w.WriteNumber("dialAlpha", nd.DialAlpha);
                w.WriteNumber("dialBorderWidth", nd.DialBorderWidth);
                w.WriteString("dialBorderColor", nd.DialBorderColor);
                w.WriteString("dialTickStyle", nd.DialTickStyle);
                w.WriteString("dialTickColor", nd.DialTickColor);
                w.WriteNumber("dialTickSize", nd.DialTickSize);
                w.WriteBoolean("dialUseThresholds", nd.DialUseThresholds);
                break;
            case OpenDateTimeElement dt:
                known.AddRange(new[] { "pattern", "font", "width" });
                w.WriteString("pattern", dt.Pattern);
                WriteFont(w, dt.Font, Sub(el.Raw, "font"));
                w.WriteNumber("width", dt.Width);
                break;
            case OpenWeatherElement we:
                known.AddRange(new[] { "field", "unit", "fahrenheit", "displayMode", "iconSet", "iconSize", "iconPosition", "iconTextAlign", "iconGap", "iconColor", "format", "showPop", "font", "width", "height" });
                w.WriteString("field", we.Field);
                w.WriteString("unit", we.Unit);
                w.WriteBoolean("fahrenheit", we.Fahrenheit);
                w.WriteString("displayMode", we.DisplayMode);
                w.WriteString("iconSet", we.IconSet);
                w.WriteNumber("iconSize", we.IconSize);
                w.WriteString("iconPosition", we.IconPosition);

                w.WriteString("iconTextAlign", we.IconTextAlign);
                w.WriteNumber("iconGap", we.IconGap);
                if (!string.IsNullOrEmpty(we.IconColor)) w.WriteString("iconColor", we.IconColor);
                if (!string.IsNullOrEmpty(we.Format)) w.WriteString("format", we.Format);
                if (!we.ShowPop) w.WriteBoolean("showPop", false);
                WriteFont(w, we.Font, Sub(el.Raw, "font"));
                w.WriteNumber("width", we.Width);
                if (we.Height > 0) w.WriteNumber("height", we.Height);
                break;
        }

        Extras(w, el.Raw, known.ToArray());
        w.WriteEndObject();
    }

    private static void WriteBinding(Utf8JsonWriter w, OpenBinding b, JsonElement? raw)
    {
        w.WriteStartObject("binding");
        w.WriteString("key", b.Key);
        w.WriteString("sub", b.Sub);
        w.WriteNumber("min", b.Min);
        w.WriteNumber("max", b.Max);
        w.WriteBoolean("invert", b.Invert);
        if (b.Decimals is int dec) w.WriteNumber("decimals", dec);
        if (b.Unit is not null) w.WriteString("unit", b.Unit);
        w.WriteBoolean("showUnit", b.ShowUnit);
        w.WriteBoolean("fahrenheit", b.Fahrenheit);
        w.WriteNumber("history", b.History);
        Extras(w, raw, BindingKnown);
        w.WriteEndObject();
    }

    private static void WriteThresholds(Utf8JsonWriter w, OpenThresholds th)
    {
        w.WriteStartObject("thresholds");
        w.WriteNumber("warnAt", th.WarnAt);
        w.WriteString("warnColor", th.WarnColor);
        w.WriteNumber("critAt", th.CritAt);
        w.WriteString("critColor", th.CritColor);
        w.WriteEndObject();
    }

    private static void WriteGradient(Utf8JsonWriter w, OpenGradient g, JsonElement? raw)
    {
        w.WriteStartObject("gradient");
        w.WriteString("to", g.To);
        if (g.Direction is not null) w.WriteString("direction", g.Direction);
        Extras(w, raw, GradientKnown);
        w.WriteEndObject();
    }

    private static void WriteFont(Utf8JsonWriter w, OpenFont f, JsonElement? raw)
    {
        w.WriteStartObject("font");
        w.WriteString("family", f.Family);
        w.WriteStartArray("fallback");
        foreach (string fb in f.Fallback) w.WriteStringValue(fb);
        w.WriteEndArray();
        if (f.FontAsset is not null) w.WriteString("fontAsset", f.FontAsset);
        w.WriteNumber("size", f.Size);
        w.WriteBoolean("bold", f.Bold);
        w.WriteNumber("letterSpacing", f.LetterSpacing);
        w.WriteString("align", f.Align);
        w.WriteString("color", f.Color);
        if (f.Gradient is not null) WriteGradient(w, f.Gradient, raw is JsonElement r ? Sub(r, "gradient") : null);
        Extras(w, raw, FontKnown);
        w.WriteEndObject();
    }
}
