// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Formats.Nrbf;

namespace OpenTurzx.Core.Turtheme;

/// <summary>Maps decoded NRBF class records to the item model (spec S04 sec 3-5). Absent members keep .NET defaults.</summary>
internal static class TurthemeItemMapper
{
    private const string BasePrefix = "GraphItem+";

    private static string P(string n) => "<" + n + ">k__BackingField";

    public static IReadOnlyList<TurthemeItem> MapGraphList(ClassRecord theme)
    {
        string gl = P("GraphList");
        if (!theme.HasMember(gl)) return Array.Empty<TurthemeItem>();
        ClassRecord? obs = theme.GetClassRecord(gl);
        if (obs is null) return Array.Empty<TurthemeItem>();
        ClassRecord? list = C(obs, "Collection`1+items");
        if (list is null) return Array.Empty<TurthemeItem>();
        int size = I(list, "_size");
        if (!list.HasMember("_items")) throw new InvalidDataException("GraphList has no _items.");
        ArrayRecord? raw = list.GetArrayRecord("_items");
        if (raw is null)
        {
            if (size != 0) throw new InvalidDataException("GraphList _items is null but _size > 0.");
            return Array.Empty<TurthemeItem>();
        }
        if (raw is not SZArrayRecord<SerializationRecord> arr)
            throw new InvalidDataException("GraphList _items is not an object array.");
        SerializationRecord?[] elems = arr.GetArray();
        if (size < 0 || size > elems.Length) throw new InvalidDataException("GraphList _size out of range.");
        var items = new List<TurthemeItem>(size);
        for (int i = 0; i < size; i++)
        {
            if (elems[i] is not ClassRecord rec) throw new InvalidDataException("GraphList entry is not a class record.");
            items.Add(MapItem(rec));
        }
        return items;
    }

    private static string ShortName(ClassRecord r)
    {
        string full = r.TypeName.FullName;
        int dot = full.IndexOf('.');
        return dot > 0 ? full.Substring(dot + 1) : full;
    }

    private static TurthemeItem MapItem(ClassRecord r)
    {
        switch (ShortName(r))
        {
            case "GraphItem":
                return Base(r, "", new TurthemeGraphItem());
            case "GraphImage":
                return Base(r, BasePrefix, new TurthemeImage
                {
                    Step = D(r, "step"), ZoomRate = D(r, P("zoom_rate")), Bitmap = Bmp(r, P("bitmap")),
                    OBitmap = Bmp(r, P("O_bitmap")), ImgName = S(r, P("ImgName")),
                });
            case "GraphClock":
                return Base(r, BasePrefix, new TurthemeClock
                {
                    CenterX = I(r, P("centerX")), CenterY = I(r, P("centerY")), OY = I(r, P("o_Y")), OX = I(r, P("o_X")),
                    Angle = I(r, P("angle")), EndAngle = I(r, P("endAngle")), MoveOpoint = B(r, P("moveOpoint")),
                    Step = D(r, "GraphImage+step"), ZoomRate = D(r, "GraphImage+" + P("zoom_rate")),
                    Bitmap = Bmp(r, "GraphImage+" + P("bitmap")), OBitmap = Bmp(r, "GraphImage+" + P("O_bitmap")),
                    ImgName = S(r, "GraphImage+" + P("ImgName")),
                });
            case "GraphStatuBar":
            case "GraphDynamicBar":
                return Base(r, BasePrefix, new TurthemeStatuBar
                {
                    Direction = I(r, P("direction")), TrBack = B(r, P("trBack")), OwnUseGradient = B(r, P("useGradient")),
                    FillBack = B(r, P("fillBack")), LineWidth = I(r, P("lineWidth")), Width = I(r, P("width")),
                    Height = I(r, P("height")), Radius = I(r, P("radius")),
                    FrontColor = Col(r, P("FrontColor")), FrontAlpha = U8(r, P("FrontAlpha")),
                    BackColor = Col(r, P("BackColor")), BackAlpha = U8(r, P("BackAlpha")),
                    GradientColor = Col(r, P("GradientColor")), UseSubsection = B(r, P("useSubsection")),
                    SplitBlockWidth = I(r, P("SplitBlockWidth")), SplitBlankWidth = I(r, P("SplitBlankWidth")),
                });
            case "GraphArchBar":
                { TurthemeArchBar arch = Base(r, BasePrefix, new TurthemeArchBar
                {
                    UseBlock = B(r, P("useBlock")), OwnRevert = B(r, P("revert")),
                    Round = B(r, P("round")), TrBack = B(r, P("trBack")), FillBack = B(r, P("fillBack")),
                    ArchWidth = I(r, P("archWidth")), LineWidth = I(r, P("lineWidth")), Diameter = I(r, P("diameter")),
                    Height = I(r, P("height")), StartPer = I(r, P("startPer")), TotalAngel = I(r, P("totalAngel")),
                    FrontColor = Col(r, P("FrontColor")), FrontAlpha = U8(r, P("FrontAlpha")),
                    BackColor = Col(r, P("BackColor")), BackAlpha = U8(r, P("BackAlpha")),
                    SplitBlockWidth = I(r, P("SplitBlockWidth")), SplitBlankWidth = I(r, P("SplitBlankWidth")),
                    HasRingBorder = B(r, P("HasRingBorder")), GradientColor = Col(r, P("GradientColor")),
                });
                return arch with { UseGradient = arch.UseGradient || B(r, P("useGradient")) }; }
            case "GraphLine":
                return Base(r, BasePrefix, new TurthemeLine
                {
                    LineColor = Col(r, P("LineColor")), FillColor = Col(r, P("FillColor")), BorderColor = Col(r, P("BorderColor")),
                    LineWidth = I(r, P("lineWidth")), RollDirection = B(r, P("rollDirection")), Width = I(r, "_width"),
                    MaxValue = F(r, P("maxValue")), Height = I(r, "_height"), BorderWidth = I(r, P("borderWidth")),
                    ColumnWidth = I(r, P("columnWidth")), Coefficient = F(r, P("coefficient")),
                });
            case "GraphAnimation":
                return Base(r, BasePrefix, new TurthemeAnimation
                {
                    Step = D(r, "step"), ZoomRate = D(r, P("zoom_rate")), MidLevel = I(r, "midLevel"),
                    Bitmap = Bmp(r, P("bitmap")), OBitmap = Bmp(r, P("O_bitmap")), SBitmap = Bmp(r, P("S_bitmap")),
                    VideoName = S(r, P("videoName")), Crop = Crop(r, P("crop")), Direction = I(r, P("direction")),
                    FilePath = S(r, P("FilePath")), PotritMode = B(r, P("potritMode")), Ration = I(r, P("ration")),
                    SWidth = I(r, "SWith"), SHeight = I(r, "SHeight"),
                });
            default:
                throw new InvalidDataException("No model for item class: " + r.TypeName.FullName);
        }
    }

    private static T Base<T>(ClassRecord r, string px, T item) where T : TurthemeItem => item with
    {
        AcceptDataList = StrList(r, px + P("AcceptDataList")),
        Hide = B(r, px + P("hide")),
        UseGradient = B(r, px + P("useGradient")),
        Enabled = B(r, px + P("enabled")),
        TypeName = S(r, px + P("TypeName")),
        SubTypeName = S(r, px + P("SubTypeName")),
        DisplayName = S(r, px + "_DisplayName"),
        PosX = I(r, px + P("posX")),
        PosY = I(r, px + P("posY")),
        Revert = B(r, px + P("revert")),
        Fahrenheit = B(r, px + P("fahrenheit")),
        MData = MData(r, px + P("m_data")),
        FontConfig = Font(r, px + P("fontConfig")),
    };

    /// <summary>Applies the sec 3 Theme members (beyond name/size/landscape/FrameRate/GraphList) onto <paramref name="t"/>.</summary>
    internal static TurthemeTheme WithThemeMembers(TurthemeTheme t, ClassRecord r) => t with
    {
        IsChanged = B(r, P("IsChanged")),
        SetColor = B(r, P("setColor")),
        FrontColor = Col(r, P("frontColor")),
        BackColor = Col(r, P("backColor")),
        IsVisualTheme = B(r, P("isVisualTheme")),
        IsTempTheme = B(r, P("isTempTheme")),
        IsAidaTheme = B(r, P("isAidaTheme")),
        IsAidaTransparent = B(r, P("isAidaTransparent")),
        AidaLoadMark = S(r, P("aidaLoadMark")),
        Reload = B(r, P("reload")),
        ThemePath = S(r, P("themePath")),
        ThemePic = Bmp(r, P("themePic")),
        VideoPath = S(r, P("videoPath")),
        OVideoPath = S(r, P("o_videoPath")),
        VideoTargetPath = S(r, P("videoTargetPath")),
        VideoName = S(r, P("videoName")),
    };

    private static bool B(ClassRecord r, string n) => r.HasMember(n) && r.GetBoolean(n);
    private static int I(ClassRecord r, string n) => r.HasMember(n) ? r.GetInt32(n) : 0;
    private static byte U8(ClassRecord r, string n) => r.HasMember(n) ? r.GetByte(n) : (byte)0;
    private static float F(ClassRecord r, string n) => r.HasMember(n) ? r.GetSingle(n) : 0f;
    private static double D(ClassRecord r, string n) => r.HasMember(n) ? r.GetDouble(n) : 0d;
    private static string? S(ClassRecord r, string n) => r.HasMember(n) ? r.GetString(n) : null;
    private static ClassRecord? C(ClassRecord r, string n) => r.HasMember(n) ? r.GetClassRecord(n) : null;

    private static TurthemeColor Col(ClassRecord r, string n)
    {
        ClassRecord? c = C(r, n);
        if (c is null) return default;
        return new TurthemeColor(S(c, "name"), c.HasMember("value") ? c.GetInt64("value") : 0,
            c.HasMember("knownColor") ? c.GetInt16("knownColor") : (short)0,
            c.HasMember("state") ? c.GetInt16("state") : (short)0);
    }

    private static byte[]? Bmp(ClassRecord r, string n)
    {
        ClassRecord? b = C(r, n);
        if (b is null || !b.HasMember("Data")) return null;
        if (b.GetArrayRecord("Data") is not SZArrayRecord<byte> data)
            throw new InvalidDataException("Bitmap Data is not a byte array.");
        return data.GetArray();
    }

    private static string[]? StringArray(ClassRecord owner, string n)
    {
        if (!owner.HasMember(n)) return null;
        if (owner.GetArrayRecord(n) is not SZArrayRecord<string> a) throw new InvalidDataException("Expected string array: " + n);
        return a.GetArray().Select(s => s ?? "").ToArray();
    }

    private static IReadOnlyList<string>? StrList(ClassRecord r, string n)
    {
        ClassRecord? l = C(r, n);
        if (l is null) return null;
        string[] arr = StringArray(l, "_items") ?? Array.Empty<string>();
        int size = I(l, "_size");
        if (size < 0 || size > arr.Length) throw new InvalidDataException("List _size out of range.");
        return arr.Take(size).ToArray();
    }

    private static IReadOnlyList<string>? Queue(ClassRecord r, string n)
    {
        ClassRecord? q = C(r, n);
        if (q is null) return null;
        string[] arr = StringArray(q, "_array") ?? Array.Empty<string>();
        int size = I(q, "_size"), head = I(q, "_head");
        if (size < 0 || size > arr.Length || (size > 0 && (head < 0 || head >= arr.Length)))
            throw new InvalidDataException("Queue fields out of range.");
        var res = new string[size];
        for (int i = 0; i < size; i++) res[i] = arr[(head + i) % arr.Length];
        return res;
    }

    private static TurthemeMData? MData(ClassRecord r, string n)
    {
        ClassRecord? m = C(r, n);
        if (m is null) return null;
        return new TurthemeMData
        {
            Content = S(m, P("content")), DataQueue = Queue(m, P("DataQueue")), QueueLen = I(m, P("queueLen")),
            ShowUnit = B(m, P("ShowUnit")), DataName = S(m, P("DataName")), SanmaEngName = S(m, P("Sanma_Eng_Name")),
            SubName = S(m, P("SubName")), BDataName = S(m, P("b_DataName")), DisplayName = S(m, P("DisplayName")),
            Rate = D(m, P("Rate")), ValueWithUnit = S(m, P("ValueWithUnit")), Value = S(m, "_Value"),
            IsEnabled = B(m, "_IsEnabled"),
        };
    }

    private static TurthemeFontConfig? Font(ClassRecord r, string n)
    {
        ClassRecord? f = C(r, n);
        if (f is null) return null;
        ClassRecord? a = C(f, P("alignment"));
        return new TurthemeFontConfig
        {
            IsBold = B(f, P("isBold")), Name = S(f, P("name")), Size = I(f, P("size")), Interval = F(f, P("interval")),
            Color = Col(f, P("color")), GrColor = Col(f, P("GrColor")), GrDirection = I(f, P("GrDirection")),
            Alignment = a is null ? null : new TurthemeTextAlignment { DisplayName = S(a, P("displayName")), Index = I(a, P("index")) },
        };
    }

    private static TurthemeTransFormInfo? Crop(ClassRecord r, string n)
    {
        ClassRecord? t = C(r, n);
        if (t is null) return null;
        ClassRecord? rc = C(t, P("rect"));
        return new TurthemeTransFormInfo
        {
            Ret = I(t, P("ret")), Rotate = I(t, P("rotate")),
            Rect = rc is null ? default : new TurthemeRect(I(rc, "x"), I(rc, "y"), I(rc, "width"), I(rc, "height")),
        };
    }
}
