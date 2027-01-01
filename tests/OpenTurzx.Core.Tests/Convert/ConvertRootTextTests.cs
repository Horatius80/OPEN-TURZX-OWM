// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;
using System.Text.Json;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Tests.Turtheme;
using Xunit;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;
using ConvertStatus = OpenTurzx.Core.Conversion.ConvertStatus;

namespace OpenTurzx.Core.Tests.Convert;

/// <summary>S05 sec 8 C01-C06 (root both ways, label static/data, datetime, weather). Fixtures in memory.</summary>
public class ConvertRootTextTests
{
    // ---------- helpers ----------

    private static byte[] BuildTur(string target, string name, int w, int h, int fps, params TurthemeItem[] items)
    {
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme(name, w, h, w < h, fps, items), ms, target);
        return ms.ToArray();
    }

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
        ThemeConverter.Convert(ot, ConvertDirection.OtToTur, new OpenTurzx.Core.Conversion.ConvertOptions { Target = target });

    private static byte[] OutputOf(ConvertResult r)
    {
        Assert.NotNull(r.OutputBytes);
        return r.OutputBytes!;
    }

    private static TurthemeGraphItem DataItem(string typeName, string dataName, int queueLen = 0, bool showUnit = false,
        bool fahrenheit = false, string? content = null, string? value = null, string? sub = null) =>
        new()
        {
            TypeName = typeName,
            Enabled = true,
            Hide = false,
            Fahrenheit = fahrenheit,
            AcceptDataList = new List<string>(),
            MData = new TurthemeMData
            {
                DataName = dataName,
                SubName = sub,
                QueueLen = queueLen,
                ShowUnit = showUnit,
                Content = content,
                Value = value,
                DataQueue = new List<string>(),
                IsEnabled = true,
            },
        };

    private static OpenFont DefaultFont() => new()
    {
        Family = "Arial",
        Fallback = new List<string>(),
        Size = 22,
        Bold = false,
        LetterSpacing = 0,
        Align = "left",
        Color = "#FFFFFF",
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
        Meta = new Dictionary<string, JsonElement>(),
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

    // ---------- C01 ----------

    [Fact]
    public void C01_Root_TurToOt_MapsNameCanvasFrameRateBackgroundPreviewAndLegacyTheme()
    {
        // Fixture: 4.1.1.2 theme, name, 960x320, FrameRate 24. backColor #112233 and themePic PNG are
        // required by sec 8 C01 but TurthemeTheme has no members for them (see report question 1).
        byte[] png = new byte[1100];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 2, 0, 0, 0, 2 }.CopyTo(png, 0);
        png[40] = 0xFF;
        var turTheme = new TurthemeTheme("Root Theme", 960, 320, false, 24, Array.Empty<TurthemeItem>())
        {
            BackColor = new TurthemeColor(null, 0xFF112233L, 0, 2),
            ThemePic = png,
        };
        using var tms = new MemoryStream();
        TurthemeWriter.Write(turTheme, tms, "4.1.1.2");
        byte[] tur = tms.ToArray();

        ConvertResult r = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, r.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(r));

        Assert.Equal("Root Theme", ot.Name);
        Assert.Equal(960, ot.Canvas.Width);
        Assert.Equal(320, ot.Canvas.Height);
        Assert.Equal(24, ot.VideoFrameRate);
        Assert.Equal("#112233", ot.Background);
        Assert.NotNull(ot.Preview);
        Assert.True(ot.Assets.ContainsKey(ot.Preview!), "preview asset present in zip");

        Assert.True(ot.Meta.TryGetValue("legacy", out JsonElement legacy), "meta.legacy present");
        Assert.True(legacy.TryGetProperty("theme", out JsonElement theme), "meta.legacy.theme present");
        string[] flags = { "frontColor", "setColor", "IsChanged", "isVisualTheme", "isTempTheme",
            "isAidaTheme", "isAidaTransparent", "aidaLoadMark", "reload", "themePath" };
        foreach (string f in flags)
            Assert.True(theme.TryGetProperty(f, out _), "legacy.theme." + f);
    }

    // ---------- C02 ----------

    [Fact]
    public void C02_Root_OtToTur_RestoresNameSizeFrameRateAndNotLandscape()
    {
        byte[] ot = SaveOt(EmptyOt("Root Theme", 960, 320, 24));

        ConvertResult r = ToTur(ot, "4.1.1.2");
        Assert.Equal(ConvertStatus.Ok, r.Status);
        TurthemeTheme tur = LoadTur(OutputOf(r));

        Assert.Equal("Root Theme", tur.Name);
        Assert.Equal(960, tur.Width);
        Assert.Equal(320, tur.Height);
        Assert.Equal(24, tur.FrameRate);
        Assert.False(tur.IsLandscape);
        Assert.Empty(tur.Items);
        // IsChanged is absent from the 4.1.1.2 layout (S04 T03). Byte-level ASCII search is enough here.
        Assert.DoesNotContain("IsChanged", Encoding.ASCII.GetString(OutputOf(r)));
    }

    [Fact]
    public void C02b_Root_OtToTur_PortraitCanvasSetsIsLandscape()
    {
        byte[] ot = SaveOt(EmptyOt("Portrait", 480, 1920, 25));

        ConvertResult r = ToTur(ot, "4.1.1.2");
        Assert.Equal(ConvertStatus.Ok, r.Status);
        TurthemeTheme tur = LoadTur(OutputOf(r));

        Assert.Equal(480, tur.Width);
        Assert.Equal(1920, tur.Height);
        Assert.True(tur.IsLandscape);
    }

    // ---------- C03 ----------

    [Theory]
    [InlineData(null, "CPU PW", "CPU PW")]
    [InlineData("Ahoj", "CPU PW", "Ahoj")]
    [InlineData(null, null, "")]
    public void C03_LabelStatic_TextFallsBackToMDataValue(string? content, string? value, string expected)
    {
        byte[] tur = BuildTur("4.1.1.2", "Static", 960, 320, 30,
            DataItem("Text", "StaticText", content: content, value: value));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var label = Assert.IsType<OpenLabelElement>(Assert.Single(ot.Elements));
        Assert.Equal(expected, label.Text);
    }

    [Fact]
    public void C03_LabelStatic_TextRoundTripsBothWays()
    {
        byte[] tur = BuildTur("4.1.1.2", "Static", 960, 320, 30,
            DataItem("Text", "StaticText", content: "Ahoj 漢字"));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        Assert.Single(ot.Elements);
        var label = Assert.IsType<OpenLabelElement>(ot.Elements[0]);
        Assert.Equal("Ahoj 漢字", label.Text);
        Assert.Null(label.Binding);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        TurthemeTheme back = LoadTur(OutputOf(toTur));
        Assert.Single(back.Items);
        Assert.Equal("Text", back.Items[0].TypeName);
        Assert.Equal("StaticText", back.Items[0].MData?.DataName);
        Assert.Equal("Ahoj 漢字", back.Items[0].MData?.Content);
    }

    // Spec S05 3.2(1), 3.3: an unedited text restores the raw content, also when the text came from "_Value".
    [Theory]
    [InlineData(null, "TEMP", "TEMP", null)]
    [InlineData("", "TEMP", "", "")]
    [InlineData("Ahoj", "TEMP", "Ahoj", "Ahoj")]
    [InlineData(null, "TEMP", "Edited", "Edited")]
    public void C03_LabelStatic_RawContentSurvivesUnlessEdited(string? content, string value, string text, string? expected)
    {
        byte[] tur = BuildTur("4.1.1.2", "Static", 960, 320, 30,
            DataItem("Text", "StaticText", content: content, value: value));
        OpenThemeDocument ot = LoadOt(OutputOf(ToOt(tur)));
        Assert.IsType<OpenLabelElement>(Assert.Single(ot.Elements)).Text = text;
        using var edited = new MemoryStream();
        OpenThemeWriter.Save(ot, edited);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(edited.ToArray())));
        TurthemeMData? data = Assert.Single(back.Items).MData;
        Assert.Equal(expected, data?.Content);
        Assert.Equal(value, data?.Value);
    }

    // ---------- C04 ----------

    [Fact]
    public void C04_LabelData_BindingKeyShowUnitFahrenheitHistoryRoundTrip()
    {
        byte[] tur = BuildTur("4.1.1.2", "Data", 960, 320, 30,
            DataItem("Data", "CPULOAD", queueLen: 10, showUnit: true, fahrenheit: true));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var label = Assert.IsType<OpenLabelElement>(Assert.Single(ot.Elements));
        Assert.NotNull(label.Binding);
        Assert.Equal("CPULOAD", label.Binding!.Key);
        Assert.True(label.Binding.ShowUnit);
        Assert.True(label.Binding.Fahrenheit);
        Assert.Equal(10, label.Binding.History);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(OutputOf(toOt))));
        Assert.Single(back.Items);
        Assert.Equal("CPULOAD", back.Items[0].MData?.DataName);
        Assert.True(back.Items[0].MData?.ShowUnit);
        Assert.True(back.Items[0].Fahrenheit);
        Assert.Equal(10, back.Items[0].MData?.QueueLen);
    }

    [Fact]
    public void C04b_LabelData_QueueLenZeroOmitsHistoryAndReturnsZero()
    {
        byte[] tur = BuildTur("4.1.1.2", "Data0", 960, 320, 30, DataItem("Data", "CPULOAD", queueLen: 0));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var label = Assert.IsType<OpenLabelElement>(Assert.Single(ot.Elements));
        Assert.NotNull(label.Binding);
        Assert.Equal(0, label.Binding!.History);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(OutputOf(toOt))));
        Assert.Single(back.Items);
        Assert.Equal(0, back.Items[0].MData?.QueueLen);
    }

    // ---------- C05 ----------

    [Fact]
    public void C05_Datetime_DateTimeDayMapToExactPatternsAndBack()
    {
        byte[] tur = BuildTur("4.1.1.2", "Clock", 960, 320, 30,
            DataItem("Data", "DATE"), DataItem("Data", "TIME"), DataItem("Data", "DAY"));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        Assert.Equal(3, ot.Elements.Count);
        Assert.Equal("yyyy-MM-dd", Assert.IsType<OpenDateTimeElement>(ot.Elements[0]).Pattern);
        Assert.Equal("HH:mm:ss", Assert.IsType<OpenDateTimeElement>(ot.Elements[1]).Pattern);
        Assert.Equal("ddd", Assert.IsType<OpenDateTimeElement>(ot.Elements[2]).Pattern);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(OutputOf(toOt))));
        Assert.Equal(3, back.Items.Count);
        Assert.Equal("DATE", back.Items[0].MData?.DataName);
        Assert.Equal("TIME", back.Items[1].MData?.DataName);
        Assert.Equal("DAY", back.Items[2].MData?.DataName);
    }

    [Fact]
    public void C05c_DayNum_MapsToLabelBindingAndBack()
    {
        byte[] tur = BuildTur("4.1.1.2", "DayNum", 960, 320, 30, DataItem("Data", "DAY", sub: "Num"));

        ConvertResult toOt = ToOt(tur);
        Assert.DoesNotContain(toOt.Warnings, w => w.Code == "W-SCALE-KEY");
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var label = Assert.IsType<OpenLabelElement>(Assert.Single(ot.Elements));
        Assert.Equal("DAY", label.Binding?.Key);
        Assert.Equal("Num", label.Binding?.Sub);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(OutputOf(toOt))));
        Assert.Equal("DAY", back.Items[0].MData?.DataName);
        Assert.Equal("Num", back.Items[0].MData?.SubName);
    }

    [Fact]
    public void C05e_DayNumCn_MapsToLabelBindingAndBack()
    {
        byte[] tur = BuildTur("4.1.1.2", "DayNumCn", 960, 320, 30, DataItem("Data", "DAY", sub: "Num_cn"));

        ConvertResult toOt = ToOt(tur);
        Assert.DoesNotContain(toOt.Warnings, w => w.Code == "W-SCALE-KEY");
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var label = Assert.IsType<OpenLabelElement>(Assert.Single(ot.Elements));
        Assert.Equal("DAY", label.Binding?.Key);
        Assert.Equal("Num_cn", label.Binding?.Sub);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(OutputOf(toOt))));
        Assert.Equal("DAY", back.Items[0].MData?.DataName);
        Assert.Equal("Num_cn", back.Items[0].MData?.SubName);
    }

    [Fact]
    public void C05d_DayEn_StaysDatetimeDdd()
    {
        byte[] tur = BuildTur("4.1.1.2", "DayEn", 960, 320, 30, DataItem("Data", "DAY", sub: "Day_en"));

        OpenThemeDocument ot = LoadOt(OutputOf(ToOt(tur)));
        Assert.Equal("ddd", Assert.IsType<OpenDateTimeElement>(Assert.Single(ot.Elements)).Pattern);
    }

    [Theory]
    [InlineData("DATE", "Y", "yyyy")]
    [InlineData("DATE", "M", "MM")]
    [InlineData("DATE", "D", "dd")]
    [InlineData("DATE", "M_en", "MMM")]
    [InlineData("DATE", "M_cn", "MMM")]
    [InlineData("DATE", "M_loc", "MMMM")]
    [InlineData("DATE", "D.M.Y", "dd.MM.yyyy")]
    [InlineData("DATE", "D. M. Y", "d. M. yyyy")]
    [InlineData("DATE", "D/M/Y", "dd/MM/yyyy")]
    [InlineData("DATE", "Y.M.D", "yyyy.MM.dd")]
    [InlineData("DATE", "D.M.", "dd.MM.")]
    [InlineData("DATE", null, "yyyy-MM-dd")]
    [InlineData("DATE", "other", "yyyy-MM-dd")]
    [InlineData("TIME", "h:m", "HH:mm")]
    [InlineData("TIME", "h:m_ap", "hh:mm tt")]
    [InlineData("TIME", "h:m:s_ap", "hh:mm:ss tt")]
    [InlineData("TIME", "h_12", "hh")]
    [InlineData("TIME", "h_24", "HH")]
    [InlineData("TIME", "m", "mm")]
    [InlineData("TIME", "s", "ss")]
    [InlineData("TIME", null, "HH:mm:ss")]
    [InlineData("TIME", "other", "HH:mm:ss")]
    [InlineData("DAY", "Day_en", "ddd")]
    [InlineData("DAY", "Day_cn", "ddd")]
    [InlineData("DAY", "Day_loc", "dddd")]
    [InlineData("DAY", null, "ddd")]
    [InlineData("DAY", "other", "ddd")]
    public void C05f_Datetime_SubNameMapsToPatternAndRoundTrips(string key, string? sub, string pattern)
    {
        byte[] tur = BuildTur("4.1.1.2", "Sub", 960, 320, 30, DataItem("Data", key, sub: sub));

        byte[] ot = OutputOf(ToOt(tur));
        Assert.Equal(pattern, Assert.IsType<OpenDateTimeElement>(Assert.Single(LoadOt(ot).Elements)).Pattern);

        ConvertResult r = ToTur(ot);
        Assert.DoesNotContain(r.Warnings, w => w.Code == "W-PATTERN");
        TurthemeMData? md = Assert.Single(LoadTur(OutputOf(r)).Items).MData;
        Assert.Equal(key, md?.DataName);
        Assert.Equal(sub, md?.SubName);
    }

    [Theory]
    [InlineData("yyyy-MM-dd", "DATE", null)]
    [InlineData("MMM", "DATE", "M_en")]
    [InlineData("d. M. yyyy", "DATE", "D. M. Y")]
    [InlineData("HH:mm:ss", "TIME", null)]
    [InlineData("hh:mm tt", "TIME", "h:m_ap")]
    [InlineData("ddd", "DAY", "Day_en")]
    [InlineData("dddd", "DAY", "Day_loc")]
    public void C05g_Datetime_NativePatternExportsTableKeyAndSubName(string pattern, string key, string? sub)
    {
        OpenThemeDocument doc = EmptyOt("Native", 960, 320, 30);
        var dt = (OpenDateTimeElement)Common(new OpenDateTimeElement(), "datetime", "e001");
        dt.Pattern = pattern;
        dt.Font = DefaultFont();
        doc.Elements = new List<OpenElement> { dt };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.DoesNotContain(r.Warnings, w => w.Code == "W-PATTERN");
        TurthemeMData? md = Assert.Single(LoadTur(OutputOf(r)).Items).MData;
        Assert.Equal(key, md?.DataName);
        Assert.Equal(sub, md?.SubName);
    }

    [Theory]
    [InlineData("h:m", "HH:mm:ss", null)]
    [InlineData("h:m", "hh:mm tt", "h:m_ap")]
    public void C05h_Datetime_ChangedPatternDropsStaleLegacySubName(string legacySub, string pattern, string? sub)
    {
        byte[] tur = BuildTur("4.1.1.2", "Edited", 960, 320, 30, DataItem("Data", "TIME", sub: legacySub));
        OpenThemeDocument doc = LoadOt(OutputOf(ToOt(tur)));
        Assert.IsType<OpenDateTimeElement>(Assert.Single(doc.Elements)).Pattern = pattern;

        TurthemeMData? md = Assert.Single(LoadTur(OutputOf(ToTur(SaveOt(doc)))).Items).MData;
        Assert.Equal("TIME", md?.DataName);
        Assert.Equal(sub, md?.SubName);
    }

    [Fact]
    public void C05b_Datetime_NonStandardPatternMapsToNearestWithWarningAndContent()
    {
        OpenThemeDocument doc = EmptyOt("Pattern", 960, 320, 30);
        var dt = (OpenDateTimeElement)Common(new OpenDateTimeElement(), "datetime", "e001");
        dt.Pattern = "dd.MM.yyyy HH:mm";
        dt.Font = DefaultFont();
        doc.Elements = new List<OpenElement> { dt };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Warnings, w => w.Code == "W-PATTERN");
        TurthemeTheme back = LoadTur(OutputOf(r));
        Assert.Single(back.Items);
        Assert.Equal("DATE", back.Items[0].MData?.DataName);
        Assert.Equal("dd.MM.yyyy HH:mm", back.Items[0].MData?.Content);
    }

    // ---------- C06 ----------

    [Fact]
    public void C06_Weather_TextFieldMapsBothWays()
    {
        byte[] tur = BuildTur("4.1.1.2", "Weather", 960, 320, 30, DataItem("Data", "Weather"));

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var we = Assert.IsType<OpenWeatherElement>(Assert.Single(ot.Elements));
        Assert.Equal("text", we.Field);
        Assert.Equal("", we.Unit);
        Assert.Null(we.Binding);

        TurthemeTheme back = LoadTur(OutputOf(ToTur(OutputOf(toOt))));
        Assert.Single(back.Items);
        Assert.Equal("Weather", back.Items[0].MData?.DataName);
    }

    [Fact]
    public void C06b_Weather_NonTextFieldDroppedWithLossCode()
    {
        OpenThemeDocument doc = EmptyOt("WeatherLoss", 960, 320, 30);
        var we = (OpenWeatherElement)Common(new OpenWeatherElement(), "weather", "e001");
        we.Field = "temperature";
        we.Unit = "";
        we.Fahrenheit = false;
        we.Font = DefaultFont();
        doc.Elements = new List<OpenElement> { we };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Losses, l => l.Code == "W-LOSS-WEATHER-FIELD");
        TurthemeTheme back = LoadTur(OutputOf(r));
        Assert.Empty(back.Items);
    }

    // ---------- C38 VIS vectors (S05 sec 7.2 VIS-C4) ----------

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    public void C38_Tur_to_ot_visible_is_not_hide_and_ignores_enabled(bool hide, bool enabled, bool expectVisible)
    {
        byte[] tur = BuildTur("4.1.1.2", "V", 960, 320, 24, DataItem("Data", "CPULOAD") with { Hide = hide, Enabled = enabled });
        OpenThemeDocument doc = LoadOt(OutputOf(ToOt(tur)));
        Assert.Single(doc.Elements);
        Assert.Equal(expectVisible, doc.Elements[0].Visible);
    }

    [Theory]
    [InlineData(false, false, true, false, false)]
    [InlineData(false, true, true, false, true)]
    [InlineData(true, false, false, true, false)]
    [InlineData(true, true, false, true, true)]
    [InlineData(false, false, false, true, false)]
    [InlineData(true, false, true, false, false)]
    public void C38_Ot_to_tur_writes_hide_as_not_visible_and_enabled_from_legacy(
        bool legacyHide, bool legacyEnabled, bool visible, bool expectHide, bool expectEnabled)
    {
        byte[] tur = BuildTur("4.1.1.2", "V", 960, 320, 24, DataItem("Data", "CPULOAD") with { Hide = legacyHide, Enabled = legacyEnabled });
        OpenThemeDocument doc = LoadOt(OutputOf(ToOt(tur)));
        Assert.Single(doc.Elements);
        doc.Elements[0].Visible = visible;
        TurthemeTheme back = LoadTur(OutputOf(ToTur(SaveOt(doc))));
        TurthemeItem item = Assert.Single(back.Items);
        Assert.Equal(expectHide, item.Hide);
        Assert.Equal(expectEnabled, item.Enabled);
    }

    // ---------- C39 real-theme shape (S05 sec 7.2) ----------

    private static TurthemeItem[] RealShapeItems(bool hide)
    {
        var items = new List<TurthemeItem>();
        for (int i = 0; i < 4; i++) items.Add(DataItem("Data", "CPULOAD") with { Hide = hide, Enabled = false });
        for (int i = 0; i < 3; i++) items.Add(DataItem("Text", "txt", content: "Hi") with { Hide = hide, Enabled = false });
        for (int i = 0; i < 3; i++) items.Add(DataItem("Data", "GPULOAD") with { Hide = hide, Enabled = false });
        return items.ToArray();
    }

    [Fact]
    public void C39_Real_shape_all_visible_and_no_W_ALL_HIDDEN()
    {
        ConvertResult r = ToOt(BuildTur("4.1.1.2", "Real", 960, 320, 24, RealShapeItems(hide: false)));
        OpenThemeDocument doc = LoadOt(OutputOf(r));
        Assert.Equal(10, doc.Elements.Count);
        Assert.All(doc.Elements, e => Assert.True(e.Visible, e.Kind + " must be visible"));
        Assert.DoesNotContain(r.Warnings, w => w.Code == "W-ALL-HIDDEN");
    }

    [Fact]
    public void C39_All_hidden_real_shape_raises_W_ALL_HIDDEN()
    {
        ConvertResult r = ToOt(BuildTur("4.1.1.2", "Hidden", 960, 320, 24, RealShapeItems(hide: true)));
        OpenThemeDocument doc = LoadOt(OutputOf(r));
        Assert.Equal(10, doc.Elements.Count);
        Assert.All(doc.Elements, e => Assert.False(e.Visible));
        Assert.Contains(r.Warnings, w => w.Code == "W-ALL-HIDDEN");
    }
}
