// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenTurzx.Core.OpenTheme;

public enum OpenPropertyType { Int, Number, Bool, Text, Colour, Enum, Asset, Object }

// One S03 sec 2 table row: name (dotted for font), type, range (Text = length range), enum values.
public sealed record OpenPropertySpec(string Name, OpenPropertyType Type, double? Min = null, double? Max = null,
    IReadOnlyList<string>? Values = null, bool Nullable = false, bool ReadOnly = false);

// S03 sec 2 property names and ranges, defined once (editor property panel, validation). Binding is not listed (sec 2.3).
public static class OpenThemeSchema
{
    private static OpenPropertySpec I(string n, double? min, double? max, bool nullable = false) => new(n, OpenPropertyType.Int, min, max, null, nullable);
    private static OpenPropertySpec N(string n, double? min, double? max, bool nullable = false) => new(n, OpenPropertyType.Number, min, max, null, nullable);
    private static OpenPropertySpec B(string n) => new(n, OpenPropertyType.Bool);
    private static OpenPropertySpec T(string n, double? min, double? max) => new(n, OpenPropertyType.Text, min, max);
    private static OpenPropertySpec C(string n) => new(n, OpenPropertyType.Colour);
    private static OpenPropertySpec E(string n, params string[] v) => new(n, OpenPropertyType.Enum, null, null, v);
    private static OpenPropertySpec A(string n) => new(n, OpenPropertyType.Asset);
    private static OpenPropertySpec O(string n) => new(n, OpenPropertyType.Object);

    public static readonly IReadOnlyList<OpenPropertySpec> Common = new[]
    {
        T("id", 1, 64), T("title", 0, 128), I("x", -32768, 32767), I("y", -32768, 32767), B("visible"),
        N("rotation", -360, 360), I("alpha", 0, 255),
    };

    public static readonly IReadOnlyList<OpenPropertySpec> Font = new[]
    {
        T("font.family", 0, 128), O("font.fallback"), A("font.fontAsset"), I("font.size", 4, 512), B("font.bold"),
        N("font.letterSpacing", -32, 64), E("font.align", "left", "center", "right"), C("font.color"), O("font.gradient"),
    };

    public static readonly IReadOnlyList<OpenPropertySpec> Theme = new[]
    {
        T("name", 1, 128), T("author", 0, 128), C("background"), I("refreshMs", 100, 60000), I("videoFrameRate", 0, 60),
        I("canvas.width", 64, 4096), I("canvas.height", 64, 4096),
    };

    // Kind-specific properties (common first is the caller's job). Null = unknown kind.
    public static IReadOnlyList<OpenPropertySpec>? ForKind(string kind) => kind switch
    {
        "image" => new[] { A("source"), I("width", 0, 8192), I("height", 0, 8192) },
        "video" => new[] { A("source"), A("still"), T("externalPath", 0, null), E("fit", "fill", "contain", "cover", "stretch"),
            I("cropX", 0, null), I("cropY", 0, null),
            new OpenPropertySpec("cropW", OpenPropertyType.Int, 0, null, null, false, true),
            new OpenPropertySpec("cropH", OpenPropertyType.Int, 0, null, null, false, true),
            E("turn", "0", "90", "180", "270"), B("portraitMode") },
        "label" => new[] { T("text", 0, 1024), I("width", 0, 8192) }.Concat(Font).ToArray(),
        "ring" => new[] { I("diameter", 4, 4096), I("thickness", 1, 2048), N("startAngle", 0, 360), N("sweep", 0, 360),
            B("reverse"), B("roundCaps"), B("trackVisible"), C("fillColor"), C("trackColor"), I("fillAlpha", 0, 255),
            I("trackAlpha", 0, 255), O("gradient"), O("segments"), O("thresholds"), B("border") },
        "bar" => new[] { E("direction", "ltr", "rtl", "ttb", "btt"), I("length", 1, 8192), I("thickness", 1, 8192),
            I("cornerRadius", 0, 4096), I("borderWidth", 0, 32), I("knobSize", 0, 8192), B("trackVisible"), B("trackFilled"), C("fillColor"),
            C("trackColor"), I("fillAlpha", 0, 255), I("trackAlpha", 0, 255), O("gradient"), O("segments"), O("thresholds") },
        "chart" => new[] { I("width", 1, 8192), I("height", 1, 8192), I("columnWidth", 1, 512), N("scale", null, null, true),
            E("newestSide", "left", "right"), C("lineColor"), C("fillColor"), C("borderColor"), I("lineWidth", 0, 32),
            I("borderWidth", 0, 32) },
        "hand" => new[] { A("source"), E("part", "hour", "minute", "second"), I("pivotX", null, null), I("pivotY", null, null),
            I("anchorX", null, null, true), I("anchorY", null, null, true), N("startAngle", -360, 360),
            N("sweep", -720, 720), B("smooth") },
        "needle" => new[] {
            I("diameter", 24, 4096),
            E("needleStyle", "classicAuto", "sportNeedle", "modernSlim", "technicalInstrument",
                "cyberBlade", "fantasyAstrolabe", "fantasySword", "fantasyCrescent",
                "floatingChevron", "floatingDot", "floatingTriangle", "floatingRect", "custom"),
            A("source"),
            N("startAngle", 0, 360), N("sweep", 10, 360), B("reverse"),
            C("needleColor"), C("accentColor"),
            I("lengthPct", 20, 100), I("width", 2, 120), N("rectAspect", 0.2, 5.0), I("hubSize", 0, 120), B("shadow"),
            O("thresholds"),
            B("dialVisible"),
            E("dialBgStyle", "flat", "radial", "neumorphic", "rings"),
            C("dialColor"), I("dialAlpha", 0, 255),
            I("dialBorderWidth", 0, 24), C("dialBorderColor"),
            E("dialTickStyle", "none", "lines", "dots", "wedges", "blocks"),
            C("dialTickColor"), I("dialTickSize", 3, 64), B("dialUseThresholds"),
        },
        "datetime" => new[] { T("pattern", 0, 64), I("width", 0, 8192) }.Concat(Font).ToArray(),
        "weather" => new[] { E("displayMode", "text", "icon", "both", "forecast3Row", "forecast3Col", "moonIcon", "moonText", "moonBoth"),
            E("field", "text", "temperature", "feels", "min", "max", "condition", "humidity", "pressure", "clouds", "visibility", "windSpeed", "gust", "windDir", "beaufort", "sunrise", "sunset", "rain1h", "aqi", "pm25", "moonPhase", "moonIllum", "moonAge", "city"),
            T("format", 0, 128), T("unit", 0, 8), B("fahrenheit"),
            E("iconSet", "monoOutline", "monoFilled", "colorOutline", "colorFilled", "classicColor", "realistic"),
            I("iconSize", 8, 512), E("iconPosition", "left", "right", "top", "bottom"), E("iconTextAlign", "start", "center", "end"), I("iconGap", 0, 128),
            C("iconColor"), B("showPop"), I("width", 0, 8192), I("height", 0, 8192) }.Concat(Font).ToArray(),
        _ => null,
    };

    // Range upper bound that depends on another value (sec 2.4: ring thickness <= diameter, bar cornerRadius <= thickness/2).
    public static double? DynamicMax(OpenElement element, string name) => (element, name) switch
    {
        (OpenRingElement r, "thickness") => Math.Max(1, r.Diameter),
        (OpenBarElement b, "cornerRadius") => b.Thickness / 2,
        _ => null,
    };
}
