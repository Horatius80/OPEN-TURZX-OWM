// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S11 ED7: placeholder detection reuses the Core "renders nothing" rules.
public sealed class PlaceholderDetectorTests
{
    private static readonly OpenBinding Bound = new() { Key = "CPULOAD", Sub = "", Max = 100 };

    private static (EditorDocument Doc, OpenElement El) Make(string kind, Action<OpenElement> setup)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FakeClock());
        var el = ElementFactory.Create(doc, kind)!;
        setup(el);
        doc.Model.Elements = new List<OpenElement> { el };
        return (doc, el);
    }

    private static IReadOnlyList<Placeholder> Detect(EditorDocument d) => PlaceholderDetector.Detect(d.Model);

    [Theory]
    [InlineData("ring")]
    [InlineData("bar")]
    [InlineData("chart")]
    public void UnboundNumericKinds_AreFlaggedWithBox(string kind)
    {
        var (doc, el) = Make(kind, e => SetBinding(e, null));
        var p = Assert.Single(Detect(doc));
        Assert.Equal(el.Id, p.ElementId);
        Assert.Equal(kind, p.Kind);
        var (w, h) = ElementGeometry.BoxSize(el);
        Assert.True(p.W > 0 && p.H > 0);
        Assert.Equal(w, p.W);
        Assert.Equal(h, p.H);
    }

    [Theory]
    [InlineData("ring")]
    [InlineData("bar")]
    [InlineData("chart")]
    public void BoundNumericKinds_AreNotFlagged(string kind)
    {
        var (doc, _) = Make(kind, e => SetBinding(e, Bound));
        Assert.Empty(Detect(doc));
    }

    [Fact]
    public void EmptyLabelWithoutBinding_IsFlagged()
    {
        var (doc, el) = Make("label", e => { ((OpenLabelElement)e).Text = ""; ((OpenLabelElement)e).Binding = null; });
        Assert.Equal(el.Id, Assert.Single(Detect(doc)).ElementId);
    }

    [Fact]
    public void LabelWithTextOrBinding_IsNotFlagged()
    {
        var (d1, _) = Make("label", e => ((OpenLabelElement)e).Text = "CPU");
        var (d2, _) = Make("label", e => { ((OpenLabelElement)e).Text = ""; ((OpenLabelElement)e).Binding = Bound; });
        Assert.Empty(Detect(d1));
        Assert.Empty(Detect(d2));
    }

    [Fact]
    public void ImageWithMissingAsset_IsFlagged_PresentAssetIsNot()
    {
        var (doc, el) = Make("image", e => ((OpenImageElement)e).Source = "assets/none.png");
        Assert.Equal(el.Id, Assert.Single(Detect(doc)).ElementId);
        doc.Model.Assets = new Dictionary<string, byte[]> { ["assets/none.png"] = new byte[] { 1, 2, 3 } };
        Assert.Empty(Detect(doc));
    }

    // S11 ED7 (RED): hand is a RenderRules.RendersNothing case (S03 hand: source asset, pivot placement).
    [Fact]
    public void HandWithoutAsset_IsFlagged()
    {
        var (doc, el) = Make("hand", e => ((OpenHandElement)e).Source = "");
        Assert.Equal(el.Id, Assert.Single(Detect(doc)).ElementId);
    }

    [Fact]
    public void HandWithMissingAssetFile_IsFlagged()
    {
        var (doc, el) = Make("hand", e => ((OpenHandElement)e).Source = "assets/hour.png");
        Assert.Equal(el.Id, Assert.Single(Detect(doc)).ElementId);
    }

    [Fact]
    public void HandWithValidAsset_IsNotFlagged()
    {
        var (doc, _) = Make("hand", e => ((OpenHandElement)e).Source = "assets/hour.png");
        doc.Model.Assets = new Dictionary<string, byte[]> { ["assets/hour.png"] = new byte[] { 1, 2, 3 } };
        Assert.Empty(Detect(doc));
    }

    // S11 ED7 (RED): placeholder box is non-empty and covers the hand pivot pixel (S03 3.10/3.12 pivot rule).
    [Fact]
    public void HandPlaceholder_DrawsInPivotBounds()
    {
        var (doc, _) = Make("hand", e => { var h = (OpenHandElement)e; h.Source = "assets/hour.png"; h.PivotX = 50; h.PivotY = 50; });
        var p = Assert.Single(Detect(doc));
        Assert.True(p.W > 0 && p.H > 0);
        Assert.True(p.X <= 50 && 50 < p.X + p.W);
        Assert.True(p.Y <= 50 && 50 < p.Y + p.H);
    }

    private static void SetBinding(OpenElement e, OpenBinding? b)
    {
        switch (e)
        {
            case OpenRingElement r: r.Binding = b; break;
            case OpenBarElement bar: bar.Binding = b; break;
            case OpenChartElement c: c.Binding = b; break;
        }
    }
}
