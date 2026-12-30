// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Editor;

public enum FieldControl { Int, Number, Check, Combo }

// One properties-pane row (S15 6.1 order, 6.2 control kind, clamp). PathOf maps the pane id to the model path.
public sealed record FieldRow(string Id, FieldControl Control, string[]? Entries = null,
    Func<OpenElement, string>? PathOf = null, Func<OpenElement, (double Min, double Max)>? RangeOf = null)
{
    public string Path(OpenElement e) => PathOf?.Invoke(e) ?? Id;
    public (double Min, double Max) Range(OpenElement e) => RangeOf?.Invoke(e) ?? (double.MinValue, double.MaxValue);
}

// S15 sec 6 field table: per-kind rows, parse + clamp (a number is never rejected), read and command building.
public static class PropertyFieldSpec
{
    // Last segments values per element ID (for toggle memory)
    private static readonly ConcurrentDictionary<string, (double Arc, double Gap)> s_lastRingSegments = new();
    private static readonly ConcurrentDictionary<string, (int Length, int Gap)> s_lastBarSegments = new();
    private static readonly ConcurrentDictionary<string, string> s_lastGradientTo = new();
    private static readonly ConcurrentDictionary<string, OpenThresholds> s_lastThresholds = new();
    private static FieldRow I(string id, double min, double max) => new(id, FieldControl.Int, RangeOf: _ => (min, max));
    private static FieldRow I(string id, Func<OpenElement, (double, double)> r) => new(id, FieldControl.Int, RangeOf: r);
    private static FieldRow N(string id, double min, double max) => new(id, FieldControl.Number, RangeOf: _ => (min, max));
    private static FieldRow N(string id, Func<OpenElement, (double, double)> r) => new(id, FieldControl.Number, RangeOf: r);
    private static FieldRow C(string id) => new(id, FieldControl.Check);
    private static FieldRow Combo(string id, params string[] entries) => new(id, FieldControl.Combo, entries);

    // T1086: enum values are shown translated (edt.val.*, all lower case); the model keeps the raw value.
    public static string ValueKey(string propertyName, string value) =>
        "edt.val." + propertyName.ToLowerInvariant() + "." + value.ToLowerInvariant();

    public static string DisplayText(string propertyName, string value, Func<string, string?> translate) =>
        propertyName == "turn" ? value + "\u00B0" : translate(ValueKey(propertyName, value)) ?? value;

    public static IReadOnlyList<string> EntriesFor(string propertyName, IReadOnlyList<string> entries, Func<string, string?> translate) =>
        entries.Select(v => DisplayText(propertyName, v, translate)).ToArray();

    private static bool Horizontal(OpenElement e) => e is OpenBarElement { Direction: "ltr" or "rtl" };

    private static readonly FieldRow[] Ring =
    {
        I("binding.max", 1, int.MaxValue),
        I("thickness", e => (1, Math.Max(1, ((OpenRingElement)e).Diameter))),
        N("startAngle", 0, 356.4), N("sweep", 0, 360),
        N("segments.arc", e => (0, ((OpenRingElement)e).Diameter)),
        N("segments.gap", e => (0, ((OpenRingElement)e).Diameter)),
        C("roundCaps"), C("segments"), C("gradient"), C("thresholds"), C("reverse"), C("trackVisible"), C("border"),
    };

    private static readonly FieldRow[] Bar =
    {
        I("binding.max", 1, int.MaxValue),
        Combo("direction", "ltr", "rtl", "ttb", "btt"),
        I("cornerRadius", e => (0, ((OpenBarElement)e).Thickness / 2)),
        I("borderWidth", 0, 32), I("knobSize", 0, 8192),
        I("segments.length", e => (0, ((OpenBarElement)e).Length)),
        I("segments.gap", e => (0, ((OpenBarElement)e).Length)),
        C("segments"), C("gradient"), C("thresholds"), C("trackVisible"), C("trackFilled"),
    };

    private static readonly FieldRow[] Needle =
    {
        I("binding.max", 1, int.MaxValue),
        Combo("needleStyle", "classicAuto", "sportNeedle", "modernSlim", "technicalInstrument",
            "cyberBlade", "fantasyAstrolabe", "fantasySword", "fantasyCrescent",
            "floatingChevron", "floatingDot", "floatingTriangle", "floatingRect", "custom"),
        N("startAngle", 0, 360), N("sweep", 10, 360), C("reverse"),
        I("lengthPct", 20, 100), new FieldRow("needleWidth", FieldControl.Int, PathOf: _ => "width", RangeOf: _ => (2, 120)), N("rectAspect", 0.2, 5.0), I("hubSize", 0, 120),
        C("shadow"), C("thresholds"),
        C("dialVisible"),
        Combo("dialBgStyle", "flat", "radial", "neumorphic", "rings"),
        I("dialAlpha", 0, 255), I("dialBorderWidth", 0, 24),
        Combo("dialTickStyle", "none", "lines", "dots", "wedges", "blocks"),
        I("dialTickSize", 3, 64), C("dialUseThresholds"),
    };

    private static readonly FieldRow[] Chart =
    {
        I("borderWidth", 0, 32), I("binding.max", 1, int.MaxValue), Combo("newestSide", "left", "right"),
    };

    private static readonly FieldRow[] Hand =
    {
        I("pivotX", -9999, 9999), I("pivotY", -9999, 9999), N("startAngle", -360, 360), N("sweep", -720, 720),
        Combo("part", "hour", "minute", "second"), I("anchorX", -9999, 9999), I("anchorY", -9999, 9999), C("smooth"),
    };

    // Kind-specific rows in display order; null = kind uses the generic path.
    public static IReadOnlyList<FieldRow>? Rows(string kind) => kind switch
    {
        "ring" => Ring, "bar" => Bar, "chart" => Chart, "hand" => Hand, "needle" => Needle, _ => null,
    };

    // W/H rows for kinds whose size is not a plain width/height property (6.5).
    public static IReadOnlyList<FieldRow> Geometry(OpenElement e) => e switch
    {
        OpenRingElement => new[]
        {
            new FieldRow("width", FieldControl.Int, PathOf: _ => "diameter", RangeOf: _ => (4, 4096)),
            new FieldRow("height", FieldControl.Int, PathOf: _ => "diameter", RangeOf: _ => (4, 4096)),
        },
        OpenNeedleElement => new[]
        {
            new FieldRow("width", FieldControl.Int, PathOf: _ => "diameter", RangeOf: _ => (24, 4096)),
            new FieldRow("height", FieldControl.Int, PathOf: _ => "diameter", RangeOf: _ => (24, 4096)),
        },
        OpenBarElement => new[]
        {
            new FieldRow("width", FieldControl.Int, PathOf: b => Horizontal(b) ? "length" : "thickness", RangeOf: _ => (1, 8192)),
            new FieldRow("height", FieldControl.Int, PathOf: b => Horizontal(b) ? "thickness" : "length", RangeOf: _ => (1, 8192)),
        },
        OpenWeatherElement wx when wx.DisplayMode is "forecast3Row" or "forecast3Col" or "icon" or "moonIcon" => Array.Empty<FieldRow>(),
        OpenLabelElement or OpenDateTimeElement or OpenWeatherElement => new[]
        {
            // EditorWindow.AddSpecRow special-cases this row (font fit, not a property path).
            new FieldRow("height", FieldControl.Int, RangeOf: _ => (1, 8192)),
        },
        _ => Array.Empty<FieldRow>(),
    };

    // Text kinds: the width box is display only (6.5), except 3-day forecast templates which are resizable boxes.
    public static bool WidthReadOnly(OpenElement e) =>
        e is OpenLabelElement or OpenDateTimeElement
        || (e is OpenWeatherElement wx && wx.DisplayMode is not ("forecast3Row" or "forecast3Col"));

    // Int/number box text: invalid text gives null (inline error, no command), otherwise the clamped value.
    public static string? ClampText(string text, bool integer, double min, double max)
    {
        string t = text.Trim();
        if (integer)
        {
            if (!BigInteger.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out BigInteger big)) return null;
            if (big < (BigInteger)min) return ((long)min).ToString(CultureInfo.InvariantCulture);
            if (big > (BigInteger)max) return ((long)max).ToString(CultureInfo.InvariantCulture);
            return big.ToString(CultureInfo.InvariantCulture);
        }
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d)) return null;
        return Math.Clamp(d, min, max).ToString("R", CultureInfo.InvariantCulture);
    }

    public static bool IsOpacity(string name) => name is "alpha" or "fillAlpha" or "trackAlpha" or "dialAlpha";

    // Opacity boxes show 0..100 percent; the theme stores a 0..255 byte.
    public static string ToPercent(string stored) =>
        int.TryParse(stored, NumberStyles.None, CultureInfo.InvariantCulture, out int v)
            ? Math.Round(v * 100 / 255.0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)
            : stored;

    public static string? OpacityFromPercent(string text)
    {
        string? p = ClampText(text, true, 0, 100);
        return p is null ? null
            : Math.Round(int.Parse(p, CultureInfo.InvariantCulture) * 255 / 100.0, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture);
    }

    // Current value of a row as text ("true"/"false" for checks).
    public static string Read(OpenElement e, FieldRow row)
    {
        string path = row.Path(e);
        if (path == "segments") return SegmentsOf(e) is not null ? "true" : "false";
        if (path == "gradient") return GradientOf(e) is not null ? "true" : "false";
        if (path == "thresholds") return ThresholdsOf(e) is not null ? "true" : "false";
        if (path.StartsWith("segments.", StringComparison.Ordinal))
        {
            object? seg = SegmentsOf(e);
            return seg is null ? "0" : Fmt(Get(seg, path["segments.".Length..]));
        }
        return Fmt(Get(e, path));
    }

    public static bool SegmentsEnabled(OpenElement e) => SegmentsOf(e) is not null;

    // Command writing one row value; combo = entry text, check = "true"/"false".
    public static IEditorCommand Command(OpenElement e, FieldRow row, string value)
    {
        string path = row.Path(e);
        if (path == "gradient")
        {
            if (value == "false")
            {
                if (GradientOf(e) is { To.Length: > 0 } cur) s_lastGradientTo[e.Id] = cur.To;
                return new SetPropertyCommand(e.Id, "gradient", null);
            }
            string to = s_lastGradientTo.TryGetValue(e.Id, out var saved) && !string.IsNullOrEmpty(saved) ? saved : "#00D4FF";
            return new SetPropertyCommand(e.Id, "gradient", new OpenGradient { To = to });
        }
        if (path == "thresholds")
        {
            if (value == "false")
            {
                if (ThresholdsOf(e) is { } cur) s_lastThresholds[e.Id] = cur;
                return new SetPropertyCommand(e.Id, "thresholds", null);
            }
            var thr = s_lastThresholds.TryGetValue(e.Id, out var saved)
                ? new OpenThresholds { WarnAt = saved.WarnAt, WarnColor = saved.WarnColor, CritAt = saved.CritAt, CritColor = saved.CritColor }
                : new OpenThresholds();
            return new SetPropertyCommand(e.Id, "thresholds", thr);
        }
        if (path == "segments")
        {
            if (value == "false")
            {
                // Store last segments values before toggling off
                if (e is OpenRingElement ring)
                {
                    if (ring.Segments is not null)
                        s_lastRingSegments.AddOrUpdate(e.Id, _ => (ring.Segments.Arc, ring.Segments.Gap), (_, _) => (ring.Segments.Arc, ring.Segments.Gap));
                }
                else if (e is OpenBarElement barElem)
                {
                    if (barElem.Segments is not null)
                        s_lastBarSegments.AddOrUpdate(e.Id, _ => (barElem.Segments.Length, barElem.Segments.Gap), (_, _) => (barElem.Segments.Length, barElem.Segments.Gap));
                }
            }
            object? seg = value == "true" ? (e is OpenRingElement ? RestoreRingSegments(e.Id) : RestoreBarSegments(e.Id)) : null;
            return new SetPropertyCommand(e.Id, "segments", seg);
        }
        if (path.StartsWith("segments.", StringComparison.Ordinal))
        {
            object seg = e is OpenRingElement r
                ? new OpenRingSegments { Arc = r.Segments?.Arc ?? 0, Gap = r.Segments?.Gap ?? 0 }
                : new OpenBarSegments { Length = ((OpenBarElement)e).Segments?.Length ?? 0, Gap = ((OpenBarElement)e).Segments?.Gap ?? 0 };
            string member = char.ToUpperInvariant(path[9]) + path[10..];
            PropertyInfo p = seg.GetType().GetProperty(member)!;
            p.SetValue(seg, Convert.ChangeType(double.Parse(value, CultureInfo.InvariantCulture), p.PropertyType, CultureInfo.InvariantCulture));
            return new SetPropertyCommand(e.Id, "segments", seg);
        }
        if (path == "binding.max" && e.Binding is null)
        {
            // no binding yet: create one with the S11 defaults and the requested max
            var nb = new OpenBinding { Key = "", Sub = "", Min = 0, Max = double.Parse(value, CultureInfo.InvariantCulture), ShowUnit = true, History = 10 };
            return new SetPropertyCommand(e.Id, "binding", nb);
        }
        object v = row.Control switch
        {
            FieldControl.Check => value == "true",
            FieldControl.Combo => value,
            FieldControl.Int => (int)double.Parse(value, CultureInfo.InvariantCulture),
            _ => double.Parse(value, CultureInfo.InvariantCulture),
        };
        if (path == "thickness" && e is OpenBarElement bar && v is int th && bar.CornerRadius > th / 2)
        {
            // S15 6.5: re-clamp cornerRadius to <= thickness/2 in the same undo step.
            return new CompositeCommand(new IEditorCommand[]
            {
                new SetPropertyCommand(e.Id, path, v),
                new SetPropertyCommand(e.Id, "cornerRadius", th / 2),
            }, null);
        }
        // S15 6.5: image aspect ratio - when width/height changes, update the other dimension
        if (e is OpenImageElement img && (path == "width" || path == "height"))
        {
            double newDim = (double)v;
            double origWidth = img.Width;
            double origHeight = img.Height;
            // Calculate new other dimension to maintain aspect ratio
            double ratio = origWidth != 0 ? origWidth / origHeight : 1;
            double newOtherDim = path == "width" ? Math.Round(newDim / ratio) : Math.Round(newDim * ratio);
            // Only update if the other dimension would change
            double otherDim = path == "width" ? img.Height : img.Width;
            if (newOtherDim != otherDim)
            {
                string otherPath = path == "width" ? "height" : "width";
                return new CompositeCommand(new IEditorCommand[]
                {
                    new SetPropertyCommand(e.Id, path, v),
                    new SetPropertyCommand(e.Id, otherPath, newOtherDim),
                }, null);
            }
        }
        return new SetPropertyCommand(e.Id, path, v);
    }

    private static OpenGradient? GradientOf(OpenElement e) => e switch
    {
        OpenRingElement r => r.Gradient,
        OpenBarElement b => b.Gradient,
        _ => null,
    };

    private static OpenThresholds? ThresholdsOf(OpenElement e) => e switch
    {
        OpenRingElement r => r.Thresholds,
        OpenBarElement b => b.Thresholds,
        OpenNeedleElement n => n.Thresholds,
        _ => null,
    };

    private static object? SegmentsOf(OpenElement e) => e switch
    {
        OpenRingElement r => r.Segments,
        OpenBarElement b => b.Segments,
        _ => null,
    };

    private static OpenRingSegments RestoreRingSegments(string id)
    {
        if (s_lastRingSegments.TryGetValue(id, out var last))
            return new OpenRingSegments { Arc = last.Arc, Gap = last.Gap };
        return new OpenRingSegments();
    }

    private static OpenBarSegments RestoreBarSegments(string id)
    {
        if (s_lastBarSegments.TryGetValue(id, out var last))
            return new OpenBarSegments { Length = last.Length, Gap = last.Gap };
        return new OpenBarSegments();
    }

    private static object? Get(object root, string path)
    {
        object? cur = root;
        foreach (string part in path.Split('.'))
        {
            if (cur is null) return null;
            cur = cur.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)?.GetValue(cur);
        }
        return cur;
    }

    private static string Fmt(object? v) => v switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? string.Empty,
    };
}
