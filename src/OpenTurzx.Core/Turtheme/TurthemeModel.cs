// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Core.Turtheme;

// Plain data model of .turtheme items (spec S04 sec 3). Signature only, no logic.
// Missing members in older file versions keep the .NET default (spec S04 sec 5).

/// <summary>System.Drawing.Color: members name, value (ARGB in 64 bits), knownColor, state.</summary>
public readonly record struct TurthemeColor(string? Name, long Value, short KnownColor, short State);

/// <summary>System.Drawing.Rectangle: members x, y, width, height.</summary>
public readonly record struct TurthemeRect(int X, int Y, int Width, int Height);

/// <summary>UsbMonitorL.TextAlignment.</summary>
public sealed record TurthemeTextAlignment
{
    /// <summary>Serialized "displayName".</summary>
    public string? DisplayName { get; init; }
    /// <summary>Serialized "index" (0 left, 1 middle, 2 right).</summary>
    public int Index { get; init; }
}

/// <summary>UsbMonitorL.FontConfig.</summary>
public sealed record TurthemeFontConfig
{
    /// <summary>Serialized "isBold".</summary>
    public bool IsBold { get; init; }
    /// <summary>Serialized "name".</summary>
    public string? Name { get; init; }
    /// <summary>Serialized "size".</summary>
    public int Size { get; init; }
    /// <summary>Serialized "interval".</summary>
    public float Interval { get; init; }
    /// <summary>Serialized "color".</summary>
    public TurthemeColor Color { get; init; }
    /// <summary>Serialized "GrColor" (absent in oldest shape).</summary>
    public TurthemeColor GrColor { get; init; }
    /// <summary>Serialized "GrDirection" (absent in oldest shape).</summary>
    public int GrDirection { get; init; }
    /// <summary>Serialized "alignment".</summary>
    public TurthemeTextAlignment? Alignment { get; init; }
}

/// <summary>UsbMonitorL.M_Data (data binding of an item).</summary>
public sealed record TurthemeMData
{
    /// <summary>Serialized "content".</summary>
    public string? Content { get; init; }
    /// <summary>Serialized "DataQueue" (Queue of string; items head to tail).</summary>
    public IReadOnlyList<string>? DataQueue { get; init; }
    /// <summary>Serialized "queueLen".</summary>
    public int QueueLen { get; init; }
    /// <summary>Serialized "ShowUnit".</summary>
    public bool ShowUnit { get; init; }
    /// <summary>Serialized "DataName".</summary>
    public string? DataName { get; init; }
    /// <summary>Serialized "Sanma_Eng_Name".</summary>
    public string? SanmaEngName { get; init; }
    /// <summary>Serialized "SubName".</summary>
    public string? SubName { get; init; }
    /// <summary>Serialized "b_DataName".</summary>
    public string? BDataName { get; init; }
    /// <summary>Serialized "DisplayName".</summary>
    public string? DisplayName { get; init; }
    /// <summary>Serialized "Rate".</summary>
    public double Rate { get; init; }
    /// <summary>Serialized "ValueWithUnit".</summary>
    public string? ValueWithUnit { get; init; }
    /// <summary>Serialized "_Value".</summary>
    public string? Value { get; init; }
    /// <summary>Serialized "_IsEnabled".</summary>
    public bool IsEnabled { get; init; }
}

/// <summary>UsbMonitorL.TransFormInfo (absent in 1.1.0.0).</summary>
public sealed record TurthemeTransFormInfo
{
    /// <summary>Serialized "ret".</summary>
    public int Ret { get; init; }
    /// <summary>Serialized "rotate".</summary>
    public int Rotate { get; init; }
    /// <summary>Serialized "rect".</summary>
    public TurthemeRect Rect { get; init; }
}

/// <summary>Base of all items: the 13 GraphItem members (serialized with prefix "GraphItem+" in derived classes).</summary>
public abstract record TurthemeItem
{
    /// <summary>Serialized "AcceptDataList" (List of string).</summary>
    public IReadOnlyList<string>? AcceptDataList { get; init; }
    /// <summary>Serialized "hide".</summary>
    public bool Hide { get; init; }
    /// <summary>Serialized "useGradient" (base member; absent in 1.1.0.0).</summary>
    public bool UseGradient { get; init; }
    /// <summary>Serialized "enabled".</summary>
    public bool Enabled { get; init; }
    /// <summary>Serialized "TypeName".</summary>
    public string? TypeName { get; init; }
    /// <summary>Serialized "SubTypeName".</summary>
    public string? SubTypeName { get; init; }
    /// <summary>Serialized "_DisplayName".</summary>
    public string? DisplayName { get; init; }
    /// <summary>Serialized "posX".</summary>
    public int PosX { get; init; }
    /// <summary>Serialized "posY".</summary>
    public int PosY { get; init; }
    /// <summary>Serialized "revert" (base member; absent in 1.1.0.0).</summary>
    public bool Revert { get; init; }
    /// <summary>Serialized "fahrenheit" (absent in 1.1.0.0).</summary>
    public bool Fahrenheit { get; init; }
    /// <summary>Serialized "m_data".</summary>
    public TurthemeMData? MData { get; init; }
    /// <summary>Serialized "fontConfig".</summary>
    public TurthemeFontConfig? FontConfig { get; init; }
}

/// <summary>Class UsbMonitorL.GraphItem itself (TypeName Data or Text).</summary>
public sealed record TurthemeGraphItem : TurthemeItem;

/// <summary>Class UsbMonitorL.GraphStatuBar (TypeName StatuBar).</summary>
public sealed record TurthemeStatuBar : TurthemeItem
{
    /// <summary>Serialized "direction".</summary>
    public int Direction { get; init; }
    /// <summary>Serialized "trBack".</summary>
    public bool TrBack { get; init; }
    /// <summary>Serialized own "useGradient" (distinct from the base member).</summary>
    public bool OwnUseGradient { get; init; }
    /// <summary>Serialized "fillBack".</summary>
    public bool FillBack { get; init; }
    /// <summary>Serialized "lineWidth".</summary>
    public int LineWidth { get; init; }
    /// <summary>Serialized "width".</summary>
    public int Width { get; init; }
    /// <summary>Serialized "height".</summary>
    public int Height { get; init; }
    /// <summary>Serialized "radius".</summary>
    public int Radius { get; init; }
    /// <summary>Serialized "FrontColor".</summary>
    public TurthemeColor FrontColor { get; init; }
    /// <summary>Serialized "FrontAlpha" (4.1.1.2 only).</summary>
    public byte FrontAlpha { get; init; }
    /// <summary>Serialized "BackColor".</summary>
    public TurthemeColor BackColor { get; init; }
    /// <summary>Serialized "BackAlpha" (4.1.1.2 only).</summary>
    public byte BackAlpha { get; init; }
    /// <summary>Serialized "GradientColor".</summary>
    public TurthemeColor GradientColor { get; init; }
    /// <summary>Serialized "useSubsection".</summary>
    public bool UseSubsection { get; init; }
    /// <summary>Serialized "SplitBlockWidth" (4.1.1.2 only).</summary>
    public int SplitBlockWidth { get; init; }
    /// <summary>Serialized "SplitBlankWidth" (4.1.1.2 only).</summary>
    public int SplitBlankWidth { get; init; }
}

/// <summary>Class UsbMonitorL.GraphArchBar (TypeName ArchBar).</summary>
public sealed record TurthemeArchBar : TurthemeItem
{
    /// <summary>Serialized "useBlock".</summary>
    public bool UseBlock { get; init; }
    /// <summary>Serialized own "revert" (3.1.1.0 and later; distinct from the base member).</summary>
    public bool OwnRevert { get; init; }
    /// <summary>Serialized "round".</summary>
    public bool Round { get; init; }
    /// <summary>Serialized "trBack".</summary>
    public bool TrBack { get; init; }
    /// <summary>Serialized "fillBack".</summary>
    public bool FillBack { get; init; }
    /// <summary>Serialized "archWidth".</summary>
    public int ArchWidth { get; init; }
    /// <summary>Serialized "lineWidth".</summary>
    public int LineWidth { get; init; }
    /// <summary>Serialized "diameter".</summary>
    public int Diameter { get; init; }
    /// <summary>Serialized "height".</summary>
    public int Height { get; init; }
    /// <summary>Serialized "startPer".</summary>
    public int StartPer { get; init; }
    /// <summary>Serialized "totalAngel" (sic).</summary>
    public int TotalAngel { get; init; }
    /// <summary>Serialized "FrontColor".</summary>
    public TurthemeColor FrontColor { get; init; }
    /// <summary>Serialized "FrontAlpha" (4.1.1.2 only).</summary>
    public byte FrontAlpha { get; init; }
    /// <summary>Serialized "BackColor".</summary>
    public TurthemeColor BackColor { get; init; }
    /// <summary>Serialized "BackAlpha" (4.1.1.2 only).</summary>
    public byte BackAlpha { get; init; }
    /// <summary>Serialized "SplitBlockWidth" (4.1.1.2 only).</summary>
    public int SplitBlockWidth { get; init; }
    /// <summary>Serialized "SplitBlankWidth" (4.1.1.2 only).</summary>
    public int SplitBlankWidth { get; init; }
    /// <summary>Serialized "HasRingBorder" (4.1.1.2 only).</summary>
    public bool HasRingBorder { get; init; }
    /// <summary>Serialized "GradientColor".</summary>
    public TurthemeColor GradientColor { get; init; }
}

/// <summary>Class UsbMonitorL.GraphLine (TypeName Chart).</summary>
public sealed record TurthemeLine : TurthemeItem
{
    /// <summary>Serialized "LineColor".</summary>
    public TurthemeColor LineColor { get; init; }
    /// <summary>Serialized "FillColor".</summary>
    public TurthemeColor FillColor { get; init; }
    /// <summary>Serialized "BorderColor".</summary>
    public TurthemeColor BorderColor { get; init; }
    /// <summary>Serialized "lineWidth".</summary>
    public int LineWidth { get; init; }
    /// <summary>Serialized "rollDirection".</summary>
    public bool RollDirection { get; init; }
    /// <summary>Serialized "_width".</summary>
    public int Width { get; init; }
    /// <summary>Serialized "maxValue".</summary>
    public float MaxValue { get; init; }
    /// <summary>Serialized "_height".</summary>
    public int Height { get; init; }
    /// <summary>Serialized "borderWidth".</summary>
    public int BorderWidth { get; init; }
    /// <summary>Serialized "columnWidth".</summary>
    public int ColumnWidth { get; init; }
    /// <summary>Serialized "coefficient".</summary>
    public float Coefficient { get; init; }
}

/// <summary>Class UsbMonitorL.GraphAnimation (TypeName Animation; 1.1.1.0 and later).</summary>
public sealed record TurthemeAnimation : TurthemeItem
{
    /// <summary>Serialized "step".</summary>
    public double Step { get; init; }
    /// <summary>Serialized "zoom_rate".</summary>
    public double ZoomRate { get; init; }
    /// <summary>Serialized "midLevel".</summary>
    public int MidLevel { get; init; }
    /// <summary>Serialized "bitmap": encoded image bytes (Bitmap.Data) or null.</summary>
    public byte[]? Bitmap { get; init; }
    /// <summary>Serialized "O_bitmap": encoded image bytes or null.</summary>
    public byte[]? OBitmap { get; init; }
    /// <summary>Serialized "S_bitmap": encoded image bytes or null.</summary>
    public byte[]? SBitmap { get; init; }
    /// <summary>Serialized "videoName".</summary>
    public string? VideoName { get; init; }
    /// <summary>Serialized "crop".</summary>
    public TurthemeTransFormInfo? Crop { get; init; }
    /// <summary>Serialized "direction".</summary>
    public int Direction { get; init; }
    /// <summary>Serialized "FilePath".</summary>
    public string? FilePath { get; init; }
    /// <summary>Serialized "potritMode" (sic).</summary>
    public bool PotritMode { get; init; }
    /// <summary>Serialized "ration".</summary>
    public int Ration { get; init; }
    /// <summary>Serialized "SWith" (sic).</summary>
    public int SWidth { get; init; }
    /// <summary>Serialized "SHeight".</summary>
    public int SHeight { get; init; }
}

/// <summary>Class UsbMonitorL.GraphImage (TypeName Image).</summary>
public record TurthemeImage : TurthemeItem
{
    /// <summary>Serialized "step" (field, f64).</summary>
    public double Step { get; init; }
    /// <summary>Serialized "zoom_rate".</summary>
    public double ZoomRate { get; init; }
    /// <summary>Serialized "bitmap" (Bitmap Data bytes; null when absent).</summary>
    public byte[]? Bitmap { get; init; }
    /// <summary>Serialized "O_bitmap" (Bitmap Data bytes; null when absent).</summary>
    public byte[]? OBitmap { get; init; }
    /// <summary>Serialized "ImgName".</summary>
    public string? ImgName { get; init; }
}

/// <summary>Class UsbMonitorL.GraphClock : GraphImage (TypeName Clock; 1.1.0.0 only). Inherited image members use the "GraphImage+" prefix.</summary>
public sealed record TurthemeClock : TurthemeImage
{
    /// <summary>Serialized "centerX".</summary>
    public int CenterX { get; init; }
    /// <summary>Serialized "centerY".</summary>
    public int CenterY { get; init; }
    /// <summary>Serialized "o_Y".</summary>
    public int OY { get; init; }
    /// <summary>Serialized "o_X".</summary>
    public int OX { get; init; }
    /// <summary>Serialized "angle".</summary>
    public int Angle { get; init; }
    /// <summary>Serialized "endAngle".</summary>
    public int EndAngle { get; init; }
    /// <summary>Serialized "moveOpoint".</summary>
    public bool MoveOpoint { get; init; }
}
