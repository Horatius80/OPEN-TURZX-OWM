// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text.Json;

namespace OpenTurzx.Core.OpenTheme;

// Plain data model of .otheme theme.json (spec S03 sec 2). Types only, no logic.
// Defaults are NOT encoded here; the loader must apply the sec 2 default tables.
// Colours are strings "#RRGGBB" / "#AARRGGBB" (sec 2 intro).

public sealed class OpenThemeDocument
{
    public string SchemaVersion { get; set; } = "1.0";          // sec 2 root
    public string Name { get; set; } = null!;
    public string Author { get; set; } = "";
    public OpenCanvas Canvas { get; set; } = null!;
    public string Background { get; set; } = "#000000";
    public int RefreshMs { get; set; } = 1000;
    public int VideoFrameRate { get; set; }
    public string? Preview { get; set; }
    public IReadOnlyList<OpenLayer> Layers { get; set; } = Array.Empty<OpenLayer>();
    public IReadOnlyList<OpenElement> Elements { get; set; } = Array.Empty<OpenElement>();
    public IReadOnlyDictionary<string, JsonElement> Meta { get; set; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<OpenThemeWarning> Warnings { get; set; } = Array.Empty<OpenThemeWarning>();
    public JsonElement Raw { get; set; }                       // original root object (unknown-property preservation, sec 6)
    // Every zip entry except theme.json, keyed by entry name ("assets/bg.png"), ordinal-sorted by the loader.
    public IReadOnlyDictionary<string, byte[]> Assets { get; set; } = new Dictionary<string, byte[]>(StringComparer.Ordinal);
}

public sealed class OpenLayer                                 // Editor layer group (optional; omitted on legacy themes)
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public bool Collapsed { get; set; }
    public bool IsBackground { get; set; }
}

public sealed class OpenCanvas                                // sec 2.1
{
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class OpenBinding                                // sec 2.3
{
    public string Key { get; set; } = null!;
    public string Sub { get; set; } = null!;
    public double Min { get; set; }
    public double Max { get; set; }
    public bool Invert { get; set; }
    public int? Decimals { get; set; }
    public string? Unit { get; set; }
    public bool ShowUnit { get; set; }
    public bool Fahrenheit { get; set; }
    public int History { get; set; }
}

public sealed class OpenFont                                   // sec 2.5
{
    public string Family { get; set; } = null!;
    public IReadOnlyList<string> Fallback { get; set; } = null!;
    public string? FontAsset { get; set; }
    public int Size { get; set; }
    public bool Bold { get; set; }
    public double LetterSpacing { get; set; }
    public string Align { get; set; } = null!;
    public string Color { get; set; } = null!;
    public OpenGradient? Gradient { get; set; }
}

public sealed class OpenGradient                               // {to, direction?}
{
    public string To { get; set; } = null!;
    public string? Direction { get; set; }
}

public sealed class OpenThresholds
{
    public double WarnAt { get; set; } = 70;
    public string WarnColor { get; set; } = "#F5AF32";
    public double CritAt { get; set; } = 85;
    public string CritColor { get; set; } = "#E85656";

    public string? ResolveColor(double rate)
    {
        double pct = rate * 100.0;
        if (pct >= CritAt && !string.IsNullOrEmpty(CritColor)) return CritColor;
        if (pct >= WarnAt && !string.IsNullOrEmpty(WarnColor)) return WarnColor;
        return null;
    }
}

public sealed class OpenRingSegments                           // {arc, gap} deg
{
    public double Arc { get; set; }
    public double Gap { get; set; }
}

public sealed class OpenBarSegments                            // {length, gap} px
{
    public int Length { get; set; }
    public int Gap { get; set; }
}

// Common element properties (sec 2.2). Binding is null when the kind has none.
public abstract class OpenElement
{
    public string Kind { get; set; } = null!;
    public string Id { get; set; } = null!;
    public string Title { get; set; } = null!;
    public int X { get; set; }
    public int Y { get; set; }
    public bool Visible { get; set; }
    public bool Locked { get; set; }
    public string? LayerId { get; set; }
    public double Rotation { get; set; }
    public int Alpha { get; set; }
    public OpenBinding? Binding { get; set; }
    public JsonElement Raw { get; set; }                       // original JSON object (extension data for T03)
}

public sealed class OpenImageElement : OpenElement             // sec 2.4 image
{
    public string Source { get; set; } = null!;
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class OpenVideoElement : OpenElement             // sec 2.4 video
{
    public string? Source { get; set; }
    public string? Still { get; set; }
    public string? ExternalPath { get; set; }
    public string Fit { get; set; } = null!;
    public int CropX { get; set; }
    public int CropY { get; set; }
    public int CropW { get; set; }
    public int CropH { get; set; }
    public int Turn { get; set; }
    public bool PortraitMode { get; set; }
}

public sealed class OpenLabelElement : OpenElement             // sec 2.4 label
{
    public string Text { get; set; } = null!;
    public OpenFont Font { get; set; } = null!;
    public int Width { get; set; }
}

public sealed class OpenRingElement : OpenElement              // sec 2.4 ring
{
    public int Diameter { get; set; }
    public int Thickness { get; set; }
    public double StartAngle { get; set; }
    public double Sweep { get; set; }
    public bool Reverse { get; set; }
    public bool RoundCaps { get; set; }
    public bool TrackVisible { get; set; }
    public string FillColor { get; set; } = null!;
    public string TrackColor { get; set; } = null!;
    public int FillAlpha { get; set; }
    public int TrackAlpha { get; set; }
    public OpenGradient? Gradient { get; set; }
    public OpenRingSegments? Segments { get; set; }
    public OpenThresholds? Thresholds { get; set; }
    public bool Border { get; set; }
}

public sealed class OpenBarElement : OpenElement               // sec 2.4 bar
{
    public string Direction { get; set; } = null!;
    public int Length { get; set; }
    public int Thickness { get; set; }
    public int CornerRadius { get; set; }
    public int BorderWidth { get; set; }
    public int KnobSize { get; set; }                          // dot diameter at the fill head, 0 = none
    public bool TrackVisible { get; set; }
    public bool TrackFilled { get; set; }
    public string FillColor { get; set; } = null!;
    public string TrackColor { get; set; } = null!;
    public int FillAlpha { get; set; }
    public int TrackAlpha { get; set; }
    public OpenGradient? Gradient { get; set; }
    public OpenBarSegments? Segments { get; set; }
    public OpenThresholds? Thresholds { get; set; }
}

public sealed class OpenChartElement : OpenElement             // sec 2.4 chart
{
    public int Width { get; set; }
    public int Height { get; set; }
    public int ColumnWidth { get; set; }
    public double? Scale { get; set; }
    public string NewestSide { get; set; } = null!;
    public string LineColor { get; set; } = null!;
    public string FillColor { get; set; } = null!;
    public string BorderColor { get; set; } = null!;
    public int LineWidth { get; set; }
    public int BorderWidth { get; set; }
}

public sealed class OpenHandElement : OpenElement              // sec 2.4 hand
{
    public string Source { get; set; } = null!;
    public string Part { get; set; } = null!;
    public int PivotX { get; set; }
    public int PivotY { get; set; }
    public int? AnchorX { get; set; }                          // null = image centre
    public int? AnchorY { get; set; }                          // null = image centre
    public double StartAngle { get; set; }
    public double Sweep { get; set; }
    public bool Smooth { get; set; }
}

public sealed class OpenNeedleElement : OpenElement            // v0.1.3 analog needle gauge
{
    public int Diameter { get; set; } = 180;
    public string NeedleStyle { get; set; } = "classicAuto";
    public string Source { get; set; } = "";
    public double StartAngle { get; set; } = 225;
    public double Sweep { get; set; } = 270;
    public bool Reverse { get; set; }
    public string NeedleColor { get; set; } = "#FF5722";
    public string AccentColor { get; set; } = "#E6EDF3";
    public int LengthPct { get; set; } = 82;
    public int Width { get; set; } = 12;
    public double RectAspect { get; set; } = 1.0;
    public int HubSize { get; set; } = 16;
    public bool Shadow { get; set; } = true;
    public OpenThresholds? Thresholds { get; set; }

    // Optional subordinate dial (ciferník)
    public bool DialVisible { get; set; } = true;
    public string DialBgStyle { get; set; } = "flat";
    public string DialColor { get; set; } = "#1B2028";
    public int DialAlpha { get; set; } = 220;
    public int DialBorderWidth { get; set; } = 2;
    public string DialBorderColor { get; set; } = "#3A4659";
    public string DialTickStyle { get; set; } = "lines";
    public string DialTickColor { get; set; } = "#D8E2EF";
    public int DialTickSize { get; set; } = 12;
    public bool DialUseThresholds { get; set; } = true;
}

public sealed class OpenDateTimeElement : OpenElement          // sec 2.4 datetime
{
    public string Pattern { get; set; } = null!;
    public OpenFont Font { get; set; } = null!;
    public int Width { get; set; }
}

public sealed class OpenWeatherElement : OpenElement           // sec 2.4 weather
{
    public string Field { get; set; } = null!;
    public string Unit { get; set; } = null!;
    public bool Fahrenheit { get; set; }
    public string DisplayMode { get; set; } = "text";
    public string IconSet { get; set; } = "modern";
    public int IconSize { get; set; } = 32;
    public string IconPosition { get; set; } = "left";

    public string IconTextAlign { get; set; } = "center";
    public int IconGap { get; set; } = 6;
    public string IconColor { get; set; } = "";
    public string Format { get; set; } = "";
    public bool ShowPop { get; set; } = true;
    public OpenFont Font { get; set; } = null!;
    public int Width { get; set; }
    public int Height { get; set; }
}

/// <summary>Element with an unknown kind (sec 6): kept in the model, skipped at render.</summary>
public sealed class OpenUnknownElement : OpenElement
{
}

/// <summary>Validation warning (sec 6.1 W- codes); theme still loads.</summary>
public sealed record OpenThemeWarning(string Code, string Message, string? Path = null);

/// <summary>Validation error (sec 6.1 E- codes); theme rejected.</summary>
public sealed class OpenThemeLoadException : Exception
{
    public OpenThemeLoadException(string code, string message, string? path = null) : base(message)
    {
        Code = code;
        Path = path;
    }

    public string Code { get; }
    public string? Path { get; }
}
