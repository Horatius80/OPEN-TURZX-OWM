// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A15 (E18) property panel per kind: exactly the S03 properties (names, ranges); unknown kind read-only;
// mixed multi-select shows mixed and one command applies to all. Binding is edited by the picker (E19), not listed.
// Theme properties (E38) are editable from the panel when nothing is selected. RED in E2.
public sealed class PropertyPanelTests
{
    private const string Common = "id title x y visible rotation alpha";
    private const string FontNames =
        "font.family font.fallback font.fontAsset font.size font.bold font.letterSpacing font.align font.color font.gradient";

    public static IEnumerable<object[]> KindCases()
    {
        yield return new object[] { "image", "{\"kind\":\"image\",\"id\":\"e\",\"source\":\"assets/logo.png\"}",
            $"{Common} source width height" };
        yield return new object[] { "video", "{\"kind\":\"video\",\"id\":\"e\"}",
            $"{Common} source still externalPath fit cropX cropY cropW cropH turn portraitMode" };
        yield return new object[] { "label", "{\"kind\":\"label\",\"id\":\"e\",\"text\":\"t\"}",
            $"{Common} text width {FontNames}" };
        yield return new object[] { "ring", "{\"kind\":\"ring\",\"id\":\"e\",\"binding\":{\"key\":\"CPULOAD\"}}",
            $"{Common} diameter thickness startAngle sweep reverse roundCaps trackVisible fillColor trackColor fillAlpha trackAlpha gradient segments thresholds border" };
        yield return new object[] { "bar", "{\"kind\":\"bar\",\"id\":\"e\",\"binding\":{\"key\":\"CPULOAD\"}}",
            $"{Common} direction length thickness cornerRadius borderWidth knobSize trackVisible trackFilled fillColor trackColor fillAlpha trackAlpha gradient segments thresholds" };
        yield return new object[] { "chart", "{\"kind\":\"chart\",\"id\":\"e\",\"binding\":{\"key\":\"CPULOAD\"}}",
            $"{Common} width height columnWidth scale newestSide lineColor fillColor borderColor lineWidth borderWidth" };
        yield return new object[] { "hand", "{\"kind\":\"hand\",\"id\":\"e\",\"source\":\"assets/logo.png\",\"part\":\"hour\"}",
            $"{Common} source part pivotX pivotY anchorX anchorY startAngle sweep smooth" };
        yield return new object[] { "datetime", "{\"kind\":\"datetime\",\"id\":\"e\"}",
            $"{Common} pattern width {FontNames}" };
        yield return new object[] { "weather", "{\"kind\":\"weather\",\"id\":\"e\"}",
            $"{Common} displayMode field format unit fahrenheit iconSet iconSize iconPosition iconTextAlign iconGap iconColor showPop width height {FontNames}" };
    }

    [Theory]
    [MemberData(nameof(KindCases))]
    public void A15_PanelExposesExactlyTheS03Properties(string kind, string elementJson, string expectedNames)
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(elementJson),
            ("assets/logo.png", AssetFixtures.PngA()));
        Assert.NotNull(doc.Find("e"));
        Assert.Equal(kind, doc.Find("e")!.Kind);

        string[] expected = expectedNames.Split(' ').OrderBy(n => n, StringComparer.Ordinal).ToArray();
        string[] actual = new PropertyPanelModel(doc, new[] { "e" }).Fields
            .Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void A15_RangesFollowS03_ForRingAndLabelFields()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme("{\"kind\":\"ring\",\"id\":\"r\",\"binding\":{\"key\":\"CPULOAD\"}}",
                "{\"kind\":\"label\",\"id\":\"l\",\"text\":\"t\"}"));

        IReadOnlyList<PropertyField> ring = new PropertyPanelModel(doc, new[] { "r" }).Fields;
        PropertyField diameter = ring.Single(f => f.Name == "diameter");
        Assert.Equal<double?>(4.0, diameter.Min);
        Assert.Equal<double?>(4096.0, diameter.Max);
        PropertyField startAngle = ring.Single(f => f.Name == "startAngle");
        Assert.Equal<double?>(0.0, startAngle.Min);
        Assert.Equal<double?>(360.0, startAngle.Max);

        IReadOnlyList<PropertyField> label = new PropertyPanelModel(doc, new[] { "l" }).Fields;
        PropertyField size = label.Single(f => f.Name == "font.size");
        Assert.Equal<double?>(4.0, size.Min);
        Assert.Equal<double?>(512.0, size.Max);
    }

    [Fact]
    public void A15_UnknownKind_PanelIsReadOnlyAndRejectsEdits()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme("{\"kind\":\"hologram\",\"id\":\"h1\",\"x\":0}"));
        Assert.NotNull(doc.Find("h1"));

        var panel = new PropertyPanelModel(doc, new[] { "h1" });

        Assert.True(panel.IsReadOnly);
        Assert.False(panel.SetValue("x", "5"));
        Assert.Equal(0, doc.Find("h1")!.X);
    }

    [Fact]
    public void A15_MixedMultiSelect_ShowsMixedAndOneCommandAppliesToAll()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(
            "{\"kind\":\"label\",\"id\":\"a\",\"x\":10,\"text\":\"t\"}",
            "{\"kind\":\"bar\",\"id\":\"b\",\"x\":20,\"binding\":{\"key\":\"CPULOAD\"}}"));
        Assert.NotNull(doc.Find("a"));
        Assert.NotNull(doc.Find("b"));

        var panel = new PropertyPanelModel(doc, new[] { "a", "b" });
        string[] names = panel.Fields.Select(f => f.Name).ToArray();
        Assert.DoesNotContain("text", names);
        Assert.DoesNotContain("length", names);
        PropertyField x = panel.Fields.Single(f => f.Name == "x");
        Assert.True(x.Mixed);

        Assert.True(panel.SetValue("x", "50"));
        Assert.Equal(50, doc.Find("a")!.X);
        Assert.Equal(50, doc.Find("b")!.X);

        Assert.True(doc.History.Undo());
        Assert.Equal(10, doc.Find("a")!.X);
        Assert.Equal(20, doc.Find("b")!.X);
        Assert.False(doc.History.Undo());
    }

    [Fact]
    public void A28_ThemeProperties_EditableWhenNothingSelected()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme());
        var panel = new PropertyPanelModel(doc, Array.Empty<string>());

        Assert.True(panel.IsThemePanel);
        Assert.True(panel.SetValue("name", "Renamed"));
        Assert.Equal("Renamed", doc.Model.Name);
        Assert.True(panel.SetValue("refreshMs", "2000"));
        Assert.Equal(2000, doc.Model.RefreshMs);
    }
}
