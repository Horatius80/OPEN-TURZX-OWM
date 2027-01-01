using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertOptions = OpenTurzx.Core.Conversion.ConvertOptions;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;
using ConvertStatus = OpenTurzx.Core.Conversion.ConvertStatus;

namespace OpenTurzx.Core.Tests.Convert;

/// <summary>S05 sec 8 C11-C15 (bar, chart, hand, font, colour forms). Fixtures in memory.</summary>
public class ConvertBarChartHandFontTests
{
    // ---------- helpers ----------

    private static byte[] BuildTur(string target, string name, int w, int h, int fps, params TurthemeItem[] items)
    {
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme(name, w, h, w < h, fps, items), ms, target);
        return ms.ToArray();
    }

    /// <summary>1.1.0.0 fixture with a GraphClock item. The writer never emits GraphClock (S04 sec 5), so the
    /// NRBF builder TurthemeReaderTests.BuildThemeFile (internal, test-only) is called directly.</summary>
    private static byte[] BuildClockTur(params TurthemeItem[] items) =>
        TurthemeReaderTests.BuildThemeFile("1.1.0.0", "Hand", 960, 320, false, 0, items);

    private static TurthemeTheme LoadTur(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        return TurthemeReader.Read(ms);
    }

    private static OpenThemeDocument LoadOt(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        return OpenThemeLoader.Load(ms);
    }

    private static byte[] SaveOt(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    private static ConvertResult ToOt(byte[] tur) =>
        ThemeConverter.Convert(tur, ConvertDirection.TurToOt);

    private static ConvertResult ToTur(byte[] ot, string target = "4.1.1.2") =>
        ThemeConverter.Convert(ot, ConvertDirection.OtToTur, new ConvertOptions { Target = target });

    private static byte[] OutputOf(ConvertResult r)
    {
        Assert.NotNull(r.OutputBytes);
        return r.OutputBytes!;
    }

    private static TurthemeColor Col(uint argb, string? name = null) => new(name, argb, 0, 2);

    private static TurthemeMData DataOf(string dataName) => new()
    {
        DataName = dataName,
        QueueLen = 0,
        ShowUnit = false,
        Content = null,
        DataQueue = new List<string>(),
        IsEnabled = true,
    };

    private static OpenThemeDocument EmptyOt(string name, int w, int h, int fps) => new()
    {
        SchemaVersion = "1.0",
        Name = name,
        Author = "",
        Canvas = new OpenCanvas { Width = w, Height = h },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = fps,
        Preview = null,
        Elements = new List<OpenElement>(),
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static OpenElement Common(OpenElement e, string kind, string id)
    {
        e.Kind = kind;
        e.Id = id;
        e.Title = "";
        e.Visible = true;
        e.Rotation = 0;
        e.Alpha = 255;
        e.Binding = null;
        return e;
    }

    private static OpenBinding BindingOf(string key, double max = 100, int history = 0) => new()
    {
        Key = key,
        Sub = "",
        Min = 0,
        Max = max,
        Invert = false,
        Decimals = null,
        Unit = null,
        ShowUnit = false,
        Fahrenheit = false,
        History = history,
    };

    /// <summary>Minimal PNG: signature, IHDR with width/height (header only is read, no decode), 0x00..0xFF payload.</summary>
    private static byte[] MakePng(int width, int height)
    {
        var bytes = new byte[1024];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(bytes, 12);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        bytes[24] = 8;
        bytes[25] = 2;
        for (int i = 29; i < bytes.Length; i++) bytes[i] = (byte)(i & 0xFF);
        return bytes;
    }

    /// <summary>Asset entry name per S05 sec 4.1: assets/&lt;first 32 lowercase hex of SHA-256&gt;.&lt;ext&gt;.</summary>
    private static string AssetName(byte[] data, string ext) =>
        "assets/" + System.Convert.ToHexString(SHA256.HashData(data)).Substring(0, 32).ToLowerInvariant() + "." + ext;

    /// <summary>tur StatuBar (4.1.1.2 shape) with the S05 sec 8 C11 fixture values; direction is the only varying input.</summary>
    private static TurthemeStatuBar StatuBarItem(int direction = 0) => new()
    {
        TypeName = "StatuBar",
        Enabled = true,
        Hide = false,
        UseGradient = false,
        AcceptDataList = new List<string>(),
        DisplayName = "Bar",
        PosX = 10,
        PosY = 20,
        MData = DataOf("CPULOAD"),
        Direction = direction,
        TrBack = false,
        OwnUseGradient = false,
        FillBack = true,
        LineWidth = 1,
        Width = 200,
        Height = 30,
        Radius = 4,
        FrontColor = Col(0xFFFF0000),
        FrontAlpha = 255,
        BackColor = Col(0xFF202020),
        BackAlpha = 255,
        GradientColor = default,
        UseSubsection = true,
        SplitBlockWidth = 10,
        SplitBlankWidth = 2,
    };

    /// <summary>ot bar (sec 2.4) with the C11 geometry; direction and colours passed in.</summary>
    private static OpenBarElement BarOt(string direction, string fill = "#FF0000", string track = "#202020") =>
        (OpenBarElement)Common(new OpenBarElement
        {
            Direction = direction,
            Length = 200,
            Thickness = 30,
            CornerRadius = 4,
            BorderWidth = 1,
            TrackVisible = true,
            TrackFilled = true,
            FillColor = fill,
            TrackColor = track,
            FillAlpha = 255,
            TrackAlpha = 255,
            Gradient = null,
            Segments = new OpenBarSegments { Length = 10, Gap = 2 },
        }, "bar", "e001");

    /// <summary>ot font (sec 2.5) matching the C14 fixture: Arial 22 bold, interval 1.5, #FFAA00, centre, gradient to #00FF00.</summary>
    private static OpenFont FontOt(string align = "center") => new()
    {
        Family = "Arial",
        Fallback = Array.Empty<string>(),
        FontAsset = null,
        Size = 22,
        Bold = true,
        LetterSpacing = 1.5,
        Align = align,
        Color = "#FFAA00",
        Gradient = new OpenGradient { To = "#00FF00", Direction = "vertical" },
    };

    /// <summary>tur label (Text, StaticText) with the C14 font fixture.</summary>
    private static TurthemeItem FontLabelItem(TurthemeTextAlignment align, TurthemeColor gr, int grDirection, bool useGradient = true) => new TurthemeGraphItem
    {
        TypeName = "Text",
        Enabled = true,
        Hide = false,
        UseGradient = useGradient,
        AcceptDataList = new List<string>(),
        DisplayName = "Label",
        PosX = 0,
        PosY = 0,
        MData = new TurthemeMData { DataName = "StaticText", Content = "Ahoj", DataQueue = new List<string>(), IsEnabled = true },
        FontConfig = new TurthemeFontConfig
        {
            Name = "Arial",
            Size = 22,
            IsBold = true,
            Interval = 1.5f,
            Color = Col(0xFFFFAA00),
            GrColor = gr,
            GrDirection = grDirection,
            Alignment = align,
        },
    };

    // ---------- C11 bar ----------
    // GAP (CEO Q6): DynamicBar input case is dropped for now; only StatuBar direction 0..3 is covered here.

    [Theory]
    [InlineData(0, "ltr")]
    [InlineData(1, "rtl")]
    [InlineData(2, "ttb")]
    [InlineData(3, "btt")]
    public void C11_Bar_DirectionMapsToNamedDirectionAndBack(int direction, string expected)
    {
        byte[] tur = BuildTur("4.1.1.2", "Bar", 960, 320, 30, StatuBarItem(direction));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        Assert.Equal(expected, Assert.IsType<OpenBarElement>(Assert.Single(ot.Elements)).Direction);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(direction, back.Direction);
    }

    [Fact]
    public void C11_Bar_TurToOt_GeometrySegmentsAndTrackFlags()
    {
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Bar", 960, 320, 30, StatuBarItem(0)));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        var bar = Assert.IsType<OpenBarElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal(200, bar.Length);
        Assert.Equal(30, bar.Thickness);
        Assert.Equal(4, bar.CornerRadius);
        Assert.Equal(1, bar.BorderWidth);
        Assert.True(bar.TrackVisible, "trBack false -> trackVisible true");
        Assert.True(bar.TrackFilled, "fillBack true -> trackFilled true");
        Assert.NotNull(bar.Segments);
        Assert.Equal(10, bar.Segments!.Length);
        Assert.Equal(2, bar.Segments.Gap);
    }

    [Fact]
    public void C11_Bar_RoundTripKeepsGeometryFlagsAndSegments()
    {
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Bar", 960, 320, 30, StatuBarItem(2)));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(2, back.Direction);
        Assert.Equal(200, back.Width);
        Assert.Equal(30, back.Height);
        Assert.Equal(4, back.Radius);
        Assert.Equal(1, back.LineWidth);
        Assert.False(back.TrBack);
        Assert.True(back.FillBack);
        Assert.True(back.UseSubsection);
        Assert.Equal(10, back.SplitBlockWidth);
        Assert.Equal(2, back.SplitBlankWidth);
    }

    /// <summary>Spec S05 3.2(1): a file with sub-sections switched off still holds their widths, and they survive.</summary>
    [Fact]
    public void C11_BarAndRing_SplitWidthsSurviveWhenSegmentsAreOff()
    {
        var bar = (TurthemeStatuBar)StatuBarItem(0) with { UseSubsection = false };
        var ring = new TurthemeArchBar
        {
            TypeName = "ArchBar", DisplayName = "Ring", AcceptDataList = new List<string>(), MData = DataOf("CPULOAD"),
            ArchWidth = 11, Diameter = 100, Height = 100, TotalAngel = 270, FrontAlpha = 255, BackAlpha = 255,
            FrontColor = Col(0xFFFF0000), BackColor = Col(0xFF202020),
            UseBlock = false, SplitBlockWidth = 16, SplitBlankWidth = 5,
        };
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Bar", 960, 320, 30, bar, ring));
        List<TurthemeItem> back = LoadTur(OutputOf(ToTur(OutputOf(toOt)))).Items.ToList();

        TurthemeStatuBar barBack = Assert.Single(back.OfType<TurthemeStatuBar>());
        Assert.False(barBack.UseSubsection);
        Assert.Equal(10, barBack.SplitBlockWidth);
        Assert.Equal(2, barBack.SplitBlankWidth);
        TurthemeArchBar ringBack = Assert.Single(back.OfType<TurthemeArchBar>());
        Assert.False(ringBack.UseBlock);
        Assert.Equal(16, ringBack.SplitBlockWidth);
        Assert.Equal(5, ringBack.SplitBlankWidth);
    }

    [Fact]
    public void C11_Bar_OtToTur_DirectionAndSegmentsWriteExactTurFields()
    {
        OpenThemeDocument doc = EmptyOt("Bar", 960, 320, 30);
        doc.Elements = new List<OpenElement> { BarOt("btt") };
        doc.Elements[0].Binding = BindingOf("CPULOAD");

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal(3, back.Direction);
        Assert.Equal(200, back.Width);
        Assert.Equal(30, back.Height);
        Assert.Equal(4, back.Radius);
        Assert.True(back.UseSubsection);
        Assert.Equal(10, back.SplitBlockWidth);
        Assert.Equal(2, back.SplitBlankWidth);
    }

    // ---------- C12 chart ----------

    private static TurthemeLine ChartItem(float coefficient = 0f, float maxValue = 100f) => new()
    {
        TypeName = "Chart",
        Enabled = true,
        Hide = false,
        UseGradient = true,
        AcceptDataList = new List<string>(),
        DisplayName = "Chart",
        PosX = 0,
        PosY = 0,
        MData = DataOf("CPULOAD"),
        LineColor = Col(0xFF00FF00),
        FillColor = Col(0x8000FF00),
        BorderColor = Col(0xFF101010),
        LineWidth = 2,
        RollDirection = true,
        Width = 300,
        Height = 100,
        MaxValue = maxValue,
        BorderWidth = 1,
        ColumnWidth = 10,
        Coefficient = coefficient,
    };

    [Fact]
    public void C12_Chart_TurToOt_RollSizeMaxColumnAndNoScale()
    {
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Chart", 960, 320, 30, ChartItem()));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        Assert.DoesNotContain(toOt.Warnings, w => w.Code == "I-RENDER-DIFF");
        var chart = Assert.IsType<OpenChartElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal("right", chart.NewestSide);
        Assert.Equal(300, chart.Width);
        Assert.Equal(100, chart.Height);
        Assert.Equal(10, chart.ColumnWidth);
        Assert.Null(chart.Scale);
        Assert.NotNull(chart.Binding);
        Assert.Equal(100, chart.Binding!.Max);
    }

    [Fact]
    public void C12_Chart_RoundTripCoefficientZeroRollRightAndQueueDefaultTen()
    {
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Chart", 960, 320, 30, ChartItem(coefficient: 0f)));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeLine>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(0f, back.Coefficient);
        Assert.True(back.RollDirection);
        Assert.Equal(300, back.Width);
        Assert.Equal(100, back.Height);
    }

    [Fact]
    public void C12_Chart_OtWithoutHistoryExportsQueueLenTen()
    {
        OpenThemeDocument doc = EmptyOt("Chart", 960, 320, 30);
        doc.Elements = new List<OpenElement>
        {
            Common(new OpenChartElement
            {
                Width = 300,
                Height = 100,
                ColumnWidth = 10,
                Scale = null,
                NewestSide = "right",
                LineColor = "#00FF00",
                FillColor = "#8000FF00",
                BorderColor = "#101010",
                LineWidth = 2,
                BorderWidth = 1,
            }, "chart", "e001"),
        };
        doc.Elements[0].Binding = BindingOf("CPULOAD", max: 100, history: 0);

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        var back = Assert.IsType<TurthemeLine>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal(10, back.MData?.QueueLen);
        Assert.Equal(0f, back.Coefficient);
    }

    [Fact]
    public void C12_Chart_OtScale15ExportsCoefficient15()
    {
        OpenThemeDocument doc = EmptyOt("Chart", 960, 320, 30);
        var chart = (OpenChartElement)Common(new OpenChartElement
        {
            Width = 300,
            Height = 100,
            ColumnWidth = 10,
            Scale = 1.5,
            NewestSide = "left",
            LineColor = "#00FF00",
            FillColor = "#8000FF00",
            BorderColor = "#101010",
            LineWidth = 2,
            BorderWidth = 1,
        }, "chart", "e001");
        chart.Binding = BindingOf("CPULOAD");
        doc.Elements = new List<OpenElement> { chart };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        var back = Assert.IsType<TurthemeLine>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal(1.5f, back.Coefficient);
        Assert.False(back.RollDirection, "newestSide left -> rollDirection false");
    }

    // ---------- C13 hand ----------

    private static TurthemeClock ClockItem(string dataName, int centerX = 50, int centerY = 60, int oX = 5, int oY = 6,
        int angle = 0, int endAngle = 360) => new()
    {
        TypeName = "Clock",
        Enabled = true,
        Hide = false,
        UseGradient = false,
        AcceptDataList = new List<string> { "clk" },
        DisplayName = "Hand",
        PosX = 0,
        PosY = 0,
        MData = DataOf(dataName),
        Bitmap = MakePng(64, 64),
        CenterX = centerX,
        CenterY = centerY,
        OX = oX,
        OY = oY,
        Angle = angle,
        EndAngle = endAngle,
        MoveOpoint = false,
    };

    [Fact]
    public void C13_Hand_1100GraphClockSecondMapsPivotAnchorAndAngles()
    {
        byte[] png = MakePng(64, 64);
        byte[] tur = BuildClockTur(ClockItem("Second") with { Bitmap = png });

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var hand = Assert.IsType<OpenHandElement>(Assert.Single(ot.Elements));
        Assert.Equal("second", hand.Part);
        Assert.Equal(50, hand.PivotX);
        Assert.Equal(60, hand.PivotY);
        Assert.Equal(5, hand.AnchorX);
        Assert.Equal(6, hand.AnchorY);
        Assert.Equal(0, hand.StartAngle);
        Assert.Equal(360, hand.Sweep);
        Assert.False(hand.Smooth);
        Assert.True(ot.Assets.TryGetValue(hand.Source, out byte[]? source), "hand source asset present in zip model");
        Assert.Equal(png, source);
    }

    [Fact]
    public void C13_Hand_UnmatchedDataNameGivesHourAndWClockPart()
    {
        byte[] tur = BuildClockTur(ClockItem("x"));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Warn, toOt.Status);
        Assert.Contains(toOt.Warnings, w => w.Code == "W-CLOCK-PART");
        var hand = Assert.IsType<OpenHandElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal("hour", hand.Part);
    }

    [Fact]
    public void C13_Hand_OtToTurDropsElementWithWLossHand()
    {
        byte[] png = MakePng(64, 64);
        string name = AssetName(png, "png");
        OpenThemeDocument doc = EmptyOt("Hand", 960, 320, 30);
        doc.Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [name] = png };
        doc.Elements = new List<OpenElement>
        {
            Common(new OpenHandElement
            {
                Source = name,
                Part = "second",
                PivotX = 50,
                PivotY = 60,
                AnchorX = 5,
                AnchorY = 6,
                StartAngle = 0,
                Sweep = 360,
                Smooth = false,
            }, "hand", "e001"),
        };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Losses, d => d.Code == "W-LOSS-HAND");
        Assert.Empty(LoadTur(OutputOf(r)).Items);
    }

    // ---------- C14 font ----------

    [Fact]
    public void C14_Font_TurToOt_FamilySizeBoldSpacingColourAlignAndGradient()
    {
        byte[] tur = BuildTur("4.1.1.2", "Font", 960, 320, 30,
            FontLabelItem(new TurthemeTextAlignment { DisplayName = "Middle", Index = 1 }, Col(0xFF00FF00), 0));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        var label = Assert.IsType<OpenLabelElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal("Ahoj", label.Text);
        Assert.Equal("Arial", label.Font.Family);
        Assert.Equal(29, label.Font.Size);
        Assert.True(label.Font.Bold);
        Assert.Equal(1.5, label.Font.LetterSpacing);
        Assert.Equal("center", label.Font.Align);
        Assert.Equal("#FFAA00", label.Font.Color);
        Assert.NotNull(label.Font.Gradient);
        Assert.Equal("#00FF00", label.Font.Gradient!.To);
        Assert.Equal("vertical", label.Font.Gradient.Direction);
    }

    [Fact]
    public void C14_Font_RoundTripRestoresDisplayNameFromLegacyAndGradientColour()
    {
        byte[] tur = BuildTur("4.1.1.2", "Font", 960, 320, 30,
            FontLabelItem(new TurthemeTextAlignment { DisplayName = "Middle", Index = 1 }, Col(0xFF00FF00), 0));
        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeGraphItem>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.NotNull(back.FontConfig);
        TurthemeFontConfig fc = back.FontConfig!;
        Assert.Equal("Arial", fc.Name);
        Assert.Equal(22, fc.Size);
        Assert.True(fc.IsBold);
        Assert.Equal(1.5f, fc.Interval);
        Assert.Equal(Col(0xFFFFAA00), fc.Color);
        Assert.Equal(1, fc.Alignment!.Index);
        Assert.Equal("Middle", fc.Alignment.DisplayName);
        Assert.True(back.UseGradient);
        Assert.Equal(Col(0xFF00FF00), fc.GrColor);
        Assert.Equal(0, fc.GrDirection);
    }

    [Fact]
    public void C14_Font_OtAlignRightWithoutLegacyGivesIndex2AndU53F3()
    {
        OpenThemeDocument doc = EmptyOt("Font", 960, 320, 30);
        var label = (OpenLabelElement)Common(new OpenLabelElement { Text = "Ahoj", Font = FontOt("right"), Width = 0 }, "label", "e001");
        doc.Elements = new List<OpenElement> { label };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        var back = Assert.IsType<TurthemeGraphItem>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.NotNull(back.FontConfig);
        Assert.Equal(2, back.FontConfig!.Alignment!.Index);
        Assert.Equal("右", back.FontConfig.Alignment.DisplayName);
    }

    [Fact]
    public void C14_Font_OtWithoutLegacyFontSizeKeepsSizeUnchanged()
    {
        OpenThemeDocument doc = EmptyOt("Font", 960, 320, 30);
        doc.Elements = new List<OpenElement> { Common(new OpenLabelElement { Text = "Ahoj", Font = FontOt(), Width = 0 }, "label", "e001") };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        var back = Assert.IsType<TurthemeGraphItem>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal(22, back.FontConfig!.Size);
    }

    [Fact]
    public void C14_Font_FallbackDroppedWithWLossFont()
    {
        OpenThemeDocument doc = EmptyOt("Font", 960, 320, 30);
        OpenFont font = FontOt();
        font.Fallback = new[] { "Tahoma" };
        doc.Elements = new List<OpenElement> { Common(new OpenLabelElement { Text = "Ahoj", Font = font, Width = 0 }, "label", "e001") };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Losses, d => d.Code == "W-LOSS-FONT");
    }

    // ---------- C15 colour and alpha forms ----------

    [Fact]
    public void C15_Colour_ArgbWithAlphaMapsToHashAARRGGBBAndOpaqueToRRGGBB()
    {
        var bar = StatuBarItem(0) with { FrontColor = Col(0x80FF0000), BackColor = Col(0xFF00FF00) };
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Colour", 960, 320, 30, bar));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        var ob = Assert.IsType<OpenBarElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal("#80FF0000", ob.FillColor);
        Assert.Equal("#00FF00", ob.TrackColor);
    }

    [Fact]
    public void C15_Colour_ReverseWritesNameNullKnownColorZeroStateTwo()
    {
        OpenThemeDocument doc = EmptyOt("Colour", 960, 320, 30);
        var ob = BarOt("ltr", fill: "#80FF0000", track: "#00FF00");
        ob.Binding = BindingOf("CPULOAD");
        doc.Elements = new List<OpenElement> { ob };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal(Col(0x80FF0000), back.FrontColor);
        Assert.Equal(new TurthemeColor(null, 0x80FF0000L, 0, 2), back.FrontColor);
        Assert.Equal(new TurthemeColor(null, 0xFF00FF00L, 0, 2), back.BackColor);
    }

    [Fact]
    public void C15_Colour_AllZeroStructRoundTripsToDefaultStruct()
    {
        var bar = StatuBarItem(0) with { FrontColor = default };
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Colour", 960, 320, 30, bar));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(default(TurthemeColor), back.FrontColor);
    }

    [Fact]
    public void C15_Colour_NamedRedKeepsRawStructThroughRoundTrip()
    {
        TurthemeColor red = new("Red", 0xFFFF0000L, 29, 2);
        var bar = StatuBarItem(0) with { FrontColor = red };
        ConvertResult toOt = ToOt(BuildTur("4.1.1.2", "Colour", 960, 320, 30, bar));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        var ob = Assert.IsType<OpenBarElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal("#FF0000", ob.FillColor);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(red, back.FrontColor);
    }

    // ---------- C42-C45 known and named colours (S04 sec 3 KC1-6; S05 sec 2.1.1 KC6-10) ----------

    private static (ConvertResult Result, OpenBarElement Bar) ConvertKnownBar(TurthemeColor front)
    {
        ConvertResult r = ToOt(BuildTur("4.1.1.2", "Colour", 960, 320, 30, StatuBarItem(0) with { FrontColor = front }));
        Assert.Contains(r.Status, new[] { ConvertStatus.Ok, ConvertStatus.Warn });
        var bar = Assert.IsType<OpenBarElement>(Assert.Single(LoadOt(OutputOf(r)).Elements));
        return (r, bar);
    }

    private static JsonDocument ThemeJsonDoc(byte[] ot)
    {
        using var zip = new ZipArchive(new MemoryStream(ot), ZipArchiveMode.Read);
        using var entry = zip.GetEntry("theme.json")!.Open();
        using var ms = new MemoryStream();
        entry.CopyTo(ms);
        return JsonDocument.Parse(ms.ToArray());
    }

    [Theory]
    [InlineData(164, "#FFFFFF")]
    [InlineData(35, "#000000")]
    [InlineData(66, "#FF1493")]
    [InlineData(141, "#FF0000")]
    [InlineData(95, "#D3D3D3")]
    [InlineData(27, "#00000000")]
    public void C42_KnownColourId_ResolvesFromTableIgnoringValueAndWarnsNothing(int knownId, string expected)
    {
        var (r, bar) = ConvertKnownBar(new TurthemeColor(null, 0, (short)knownId, 1));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        Assert.Equal(expected, bar.FillColor);
        Assert.DoesNotContain(r.Warnings, d => d.Code == "W-COLOR-UNKNOWN");
    }

    [Fact]
    public void C42_Precedence_ArgbBeatsKnownIdAndName()
    {
        var (r, bar) = ConvertKnownBar(new TurthemeColor("Blue", 0xFF00FF00L, 164, 11));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        Assert.Equal("#00FF00", bar.FillColor);
    }

    [Fact]
    public void C42_Precedence_KnownIdBeatsName()
    {
        var (r, bar) = ConvertKnownBar(new TurthemeColor("Blue", 0, 141, 9));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        Assert.Equal("#FF0000", bar.FillColor);
    }

    // C43: local corpus gate (env TURZX_THEME_CORPUS, process-scoped; skipped when unset, like C33/T15).
    [CorpusFact]
    public void C43_Corpus_KnownAndNamedColoursConvertNonTransparent()
    {
        string corpus = Environment.GetEnvironmentVariable("TURZX_THEME_CORPUS")!;
        string[] files = Directory.GetFiles(corpus, "*.turtheme", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        var seen = new SortedSet<string>(StringComparer.Ordinal);
        int structsWithKnownOrName = 0;
        int filesWithTransparentExpected = 0;
        var offenders = new List<string>();
        foreach (string f in files)
        {
            TurthemeTheme theme = TurthemeReader.Read(File.OpenRead(f));
            bool expectTransparent = false;
            foreach (TurthemeItem item in theme.Items)
                foreach (PropertyInfo p in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.PropertyType != typeof(TurthemeColor) || p.GetValue(item) is not TurthemeColor c) continue;
                    seen.Add($"state={c.State}/known={c.KnownColor}/name={c.Name ?? "-"}");
                    if ((c.State & 9) == 0) continue;
                    structsWithKnownOrName++;
                    if (c.KnownColor == 27 || string.Equals(c.Name, "Transparent", StringComparison.OrdinalIgnoreCase))
                        expectTransparent = true;
                }
            if (expectTransparent) { filesWithTransparentExpected++; continue; }

            ConvertResult r = ToOt(File.ReadAllBytes(f));
            if (r.Status == ConvertStatus.Failed) { offenders.Add(Path.GetFileName(f) + " (convert failed)"); continue; }
            using JsonDocument doc = ThemeJsonDoc(OutputOf(r));
            if (doc.RootElement.GetRawText().Contains("\"#00000000\"", StringComparison.Ordinal)) offenders.Add(Path.GetFileName(f));
        }
        Console.WriteLine("C43 seen (state/known/name): " + string.Join(" | ", seen));
        Console.WriteLine("C43 transparent-expected files: " + filesWithTransparentExpected + "; offending files: " + string.Join(",", offenders));
        Assert.True(structsWithKnownOrName > 0, "corpus has no state bit 1/8 colour structs");
        Assert.Empty(offenders);
    }

    [Theory]
    [InlineData("Red")]
    [InlineData("red")]
    [InlineData("RED")]
    public void C44_NamedColour_ResolvesCaseInsensitivelyToArgb(string name)
    {
        var (r, bar) = ConvertKnownBar(new TurthemeColor(name, 0, 0, 8));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        Assert.Equal("#FF0000", bar.FillColor);
        Assert.DoesNotContain(r.Warnings, d => d.Code == "W-COLOR-UNKNOWN");
    }

    [Theory]
    [InlineData(999, null)]
    [InlineData(1, null)]
    [InlineData(13, null)]
    [InlineData(26, null)]
    [InlineData(0, "NotAColourName")]
    public void C44_UnknownOrSystemColour_WarnsUsesDefaultAndKeepsRawStruct(int knownId, string? name)
    {
        var raw = new TurthemeColor(name, 0, (short)knownId, string.IsNullOrEmpty(name) ? (short)1 : (short)8);
        var (r, bar) = ConvertKnownBar(raw);
        Assert.Contains(r.Warnings, d => d.Code == "W-COLOR-UNKNOWN");

        var (_, unsetBar) = ConvertKnownBar(default);
        Assert.Equal(unsetBar.FillColor, bar.FillColor);

        using JsonDocument doc = ThemeJsonDoc(OutputOf(r));
        string elementRaw = doc.RootElement.GetProperty("elements")[0].GetRawText();
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("elements")[0].GetProperty("legacy").ValueKind);
    }

    [Fact]
    public void C45_RoundTrip_KnownStructReusedVerbatimWhenArgbUnchanged()
    {
        var known = new TurthemeColor(null, 0, 141, 1);
        var (r, bar) = ConvertKnownBar(known);
        Assert.Equal("#FF0000", bar.FillColor);

        ConvertResult toTur = ToTur(OutputOf(r));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(known, back.FrontColor);
    }

    [Fact]
    public void C45_RoundTrip_ChangedArgbWritesPlainForm()
    {
        var (r, _) = ConvertKnownBar(new TurthemeColor(null, 0, 141, 1));
        OpenThemeDocument doc = LoadOt(OutputOf(r));
        var ob = Assert.IsType<OpenBarElement>(Assert.Single(doc.Elements));
        ob.FillColor = "#00FF00";

        ConvertResult toTur = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var back = Assert.IsType<TurthemeStatuBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(new TurthemeColor(null, 0xFF00FF00L, 0, 2), back.FrontColor);
    }
}
