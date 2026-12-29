// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T57 RED (audit B C3, S15 6.5): bar resize swap/clamp and text best-fit font size by height.
// Runtime lookup (no compile-RED): the T57 seams are resolved by reflection until Stage 3 adds them.
public sealed class TransformResizeTests
{
    private static MethodInfo? Seam(string name) => typeof(TransformController).GetMethod(name, BindingFlags.Public | BindingFlags.Static);

    private static IEditorCommand? ResizeBar(EditorDocument doc, string id, int w, int h)
    {
        var m = Seam("ResizeBar");
        Assert.True(m is not null, "TransformController.ResizeBar(EditorDocument, string, int, int) is missing (T57).");
        return (IEditorCommand?)m!.Invoke(null, new object[] { doc, id, w, h });
    }

    private static IEditorCommand? FitText(EditorDocument doc, string id, int h, Func<OpenElement, double> measure)
    {
        var m = Seam("ResizeTextToHeight");
        Assert.True(m is not null, "TransformController.ResizeTextToHeight(EditorDocument, string, int, Func<OpenElement,double>) is missing (T57).");
        return (IEditorCommand?)m!.Invoke(null, new object[] { doc, id, h, measure });
    }

    private static EditorDocument NewDoc() =>
        new(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 400, Height = 300 } }, new FakeClock());

    private static OpenBarElement AddBar(EditorDocument doc, string dir, int length, int thickness, int radius)
    {
        var bar = (OpenBarElement)ElementFactory.Create(doc, "bar")!;
        bar.Id = "b";
        bar.Direction = dir;
        bar.Length = length;
        bar.Thickness = thickness;
        bar.CornerRadius = radius;
        doc.Execute(new AddElementCommand(bar));
        return bar;
    }

    private static OpenElement AddText(EditorDocument doc, string kind, int size)
    {
        var el = ElementFactory.Create(doc, kind)!;
        el.Id = "t";
        FontOf(el).Size = size;
        doc.Execute(new AddElementCommand(el));
        return el;
    }

    private static OpenFont FontOf(OpenElement el) => el switch
    {
        OpenLabelElement l => l.Font,
        OpenDateTimeElement d => d.Font,
        OpenWeatherElement w => w.Font,
        _ => throw new InvalidOperationException(),
    };

    // Deterministic fake render: line height = 1.25 x font size.
    private static double Fake(OpenElement el) => FontOf(el).Size * 1.25;

    [Theory]
    [InlineData("ltr")]
    [InlineData("rtl")]
    public void ResizeBar_Horizontal_WidthIsLength_HeightIsThickness(string dir)
    {
        var doc = NewDoc();
        var bar = AddBar(doc, dir, 100, 20, 5);
        var cmd = ResizeBar(doc, "b", 200, 30);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal((200, 30), (bar.Length, bar.Thickness));
    }

    [Theory]
    [InlineData("ttb")]
    [InlineData("btt")]
    public void ResizeBar_Vertical_WidthIsThickness_HeightIsLength(string dir)
    {
        var doc = NewDoc();
        var bar = AddBar(doc, dir, 100, 20, 5);
        var cmd = ResizeBar(doc, "b", 30, 200);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal((200, 30), (bar.Length, bar.Thickness));
    }

    [Fact]
    public void ResizeBar_ClampsToOneAndEightThousand192()
    {
        var doc = NewDoc();
        var bar = AddBar(doc, "ltr", 100, 20, 0);
        var min = ResizeBar(doc, "b", 0, -5);
        Assert.NotNull(min);
        doc.Execute(min!);
        Assert.Equal((1, 1), (bar.Length, bar.Thickness));
        var max = ResizeBar(doc, "b", 99999, 99999);
        Assert.NotNull(max);
        doc.Execute(max!);
        Assert.Equal((8192, 8192), (bar.Length, bar.Thickness));
    }

    [Fact]
    public void ResizeBar_CornerRadiusReclampedToHalfThickness_OneUndoStep()
    {
        var doc = NewDoc();
        var bar = AddBar(doc, "ltr", 100, 40, 20);
        var cmd = ResizeBar(doc, "b", 100, 10);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal(10, bar.Thickness);
        Assert.Equal(5, bar.CornerRadius);
        doc.History.Undo();
        Assert.Equal((40, 20), (bar.Thickness, bar.CornerRadius));
        doc.History.Undo(); // the Add step; nothing else left over from the resize
        Assert.False(doc.History.CanUndo);
    }

    [Fact]
    public void ResizeBar_UnknownIdOrNonBar_ReturnsNull()
    {
        var doc = NewDoc();
        AddText(doc, "label", 20);
        Assert.Null(ResizeBar(doc, "missing", 10, 10));
        Assert.Null(ResizeBar(doc, "t", 10, 10));
    }

    [Theory]
    [InlineData("label")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void FitText_BestFit_PicksSizeWhoseMeasuredHeightIsClosest(string kind)
    {
        var doc = NewDoc();
        var el = AddText(doc, kind, 20);
        var cmd = FitText(doc, "t", 50, Fake);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal(40, FontOf(el).Size); // 40 * 1.25 == 50
        doc.History.Undo();
        Assert.Equal(20, FontOf(el).Size);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1)]
    public void FitText_TinyHeight_ClampsToFour(int h)
    {
        var doc = NewDoc();
        var el = AddText(doc, "label", 20);
        var cmd = FitText(doc, "t", h, Fake);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal(4, FontOf(el).Size);
    }

    [Fact]
    public void FitText_HugeHeight_ClampsTo512()
    {
        var doc = NewDoc();
        var el = AddText(doc, "label", 20);
        var cmd = FitText(doc, "t", 100000, Fake);
        Assert.NotNull(cmd);
        doc.Execute(cmd!);
        Assert.Equal(512, FontOf(el).Size);
    }

    [Fact]
    public void FitText_MeasuredHeightZero_NoCommand()
    {
        var doc = NewDoc();
        AddText(doc, "label", 20);
        Assert.Null(FitText(doc, "t", 50, _ => 0));
    }

    [Fact]
    public void FitText_FontNull_NoCrash_NoCommand()
    {
        var doc = NewDoc();
        var el = (OpenLabelElement)AddText(doc, "label", 20);
        el.Font = null!;
        var cmd = Record.Exception(() => FitText(doc, "t", 50, _ => 25));
        Assert.Null(cmd);
        Assert.Null(FitText(doc, "t", 50, _ => 25));
    }

    [Fact]
    public void FitText_UnknownIdOrNonText_ReturnsNull()
    {
        var doc = NewDoc();
        AddBar(doc, "ltr", 100, 20, 0);
        Assert.Null(FitText(doc, "missing", 50, Fake));
        Assert.Null(FitText(doc, "b", 50, Fake));
    }
}
