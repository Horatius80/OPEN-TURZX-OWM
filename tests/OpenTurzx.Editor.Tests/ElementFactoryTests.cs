// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A28 (E37, E36): add each S03 kind with S03 defaults; Delete removes the element and keeps the asset. RED in E1c.
public sealed class ElementFactoryTests
{
    [Theory]
    [InlineData("image")]
    [InlineData("video")]
    [InlineData("label")]
    [InlineData("ring")]
    [InlineData("bar")]
    [InlineData("chart")]
    [InlineData("hand")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void A28_AddEachKind_UsesS03Defaults(string kind)
    {
        var doc = new EditorDocument(EditorTestKit.LoadTheme(), new FakeClock());

        OpenElement? created = ElementFactory.Create(doc, kind);
        Assert.NotNull(created);
        OpenElement el = created!;

        AssertCommonDefaults(el, kind);
        AssertKindDefaults(el);

        doc.Execute(new AddElementCommand(el));
        Assert.Equal(1, EditorTestKit.Count(doc));
        Assert.Same(el, doc.Find(el.Id));
    }

    [Fact]
    public void A28_DeleteElement_RemovesElementButKeepsAsset()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme(AssetFixtures.Image("img1", "assets/logo.png")),
            ("assets/logo.png", AssetFixtures.PngA()));
        Assert.NotNull(doc.Find("img1"));
        Assert.True(doc.Model.Assets.ContainsKey("assets/logo.png"));
        // Precondition from AssetManager (stub until E2): the image uses the asset.
        Assert.Equal(new[] { "img1" }, new AssetManager(doc).UsedBy("assets/logo.png"));

        doc.Execute(new DeleteElementCommand("img1"));

        Assert.Null(doc.Find("img1"));
        Assert.Equal(0, EditorTestKit.Count(doc));
        Assert.True(doc.Model.Assets.ContainsKey("assets/logo.png"));
        Assert.Empty(new AssetManager(doc).UsedBy("assets/logo.png"));
    }

    private static void AssertCommonDefaults(OpenElement el, string kind)
    {
        Assert.Equal(kind, el.Kind);
        Assert.False(string.IsNullOrEmpty(el.Id));
        Assert.Equal("", el.Title);
        Assert.True(el.Visible);
        Assert.Equal(0.0, el.Rotation);
        Assert.Equal(255, el.Alpha);
    }

    private static void AssertFontDefaults(OpenFont font)
    {
        Assert.Equal("Segoe UI", font.Family);
        Assert.Equal(24, font.Size);
        Assert.False(font.Bold);
        Assert.Equal("left", font.Align);
        Assert.Equal("#FFFFFF", font.Color);
    }

    private static void AssertKindDefaults(OpenElement el)
    {
        switch (el)
        {
            case OpenImageElement i:
                Assert.Equal(0, i.Width);
                Assert.Equal(0, i.Height);
                break;
            case OpenVideoElement v:
                Assert.Null(v.Source);
                Assert.Equal("cover", v.Fit);
                Assert.Equal(0, v.CropW);
                Assert.Equal(0, v.Turn);
                Assert.False(v.PortraitMode);
                break;
            case OpenLabelElement l:
                Assert.Equal("", l.Text);
                Assert.Equal(0, l.Width);
                AssertFontDefaults(l.Font);
                break;
            case OpenRingElement r:
                Assert.Equal(200, r.Diameter);
                Assert.Equal(20, r.Thickness);
                Assert.Equal(0.0, r.StartAngle);
                Assert.Equal(360.0, r.Sweep);
                Assert.False(r.Reverse);
                Assert.True(r.TrackVisible);
                Assert.Equal("#800080", r.FillColor);
                Assert.Equal("#D3D3D3", r.TrackColor);
                Assert.Equal(255, r.FillAlpha);
                Assert.Equal(255, r.TrackAlpha);
                Assert.False(r.Border);
                break;
            case OpenBarElement b:
                Assert.Equal("ltr", b.Direction);
                Assert.Equal(200, b.Length);
                Assert.Equal(30, b.Thickness);
                Assert.Equal(0, b.CornerRadius);
                Assert.Equal(1, b.BorderWidth);
                Assert.True(b.TrackVisible);
                Assert.True(b.TrackFilled);
                Assert.Equal("#800080", b.FillColor);
                Assert.Equal("#D3D3D3", b.TrackColor);
                break;
            case OpenChartElement c:
                Assert.Equal(200, c.Width);
                Assert.Equal(100, c.Height);
                Assert.Equal(10, c.ColumnWidth);
                Assert.Null(c.Scale);
                Assert.Equal("left", c.NewestSide);
                Assert.Equal("#FFFFFF", c.LineColor);
                Assert.Equal("#40FFFFFF", c.FillColor);
                Assert.Equal("#FFFFFF", c.BorderColor);
                Assert.Equal(2, c.LineWidth);
                Assert.Equal(0, c.BorderWidth);
                break;
            case OpenHandElement h:
                Assert.Equal(0, h.PivotX);
                Assert.Equal(0, h.PivotY);
                Assert.Equal(0.0, h.StartAngle);
                Assert.Equal(360.0, h.Sweep);
                Assert.False(h.Smooth);
                break;
            case OpenDateTimeElement d:
                Assert.Equal("HH:mm:ss", d.Pattern);
                Assert.Equal(0, d.Width);
                AssertFontDefaults(d.Font);
                break;
            case OpenWeatherElement w:
                Assert.Equal("text", w.Field);
                Assert.Equal("", w.Unit);
                Assert.False(w.Fahrenheit);
                Assert.Equal(0, w.Width);
                AssertFontDefaults(w.Font);
                break;
            default:
                Assert.Fail("unexpected element type " + el.GetType().Name);
                break;
        }
    }
}
