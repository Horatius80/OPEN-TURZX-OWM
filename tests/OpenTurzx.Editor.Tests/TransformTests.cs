// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A13 (E16) resize with Shift ratio, ring diameter range, rotate with Shift 15-degree snap, -360..360 clamp.
public sealed class TransformTests
{
    private static EditorDocument Doc(FakeClock clock) => GeometryKit.Doc(clock, 400, 300,
        GeometryKit.Image("i", 10, 10, 100, 50),
        GeometryKit.Ring("r", 150, 50, 200));

    [Fact]
    public void A13_ResizeBox_SetsExactSize()
    {
        var doc = Doc(new FakeClock());
        var cmd = TransformController.ResizeBox(doc, "i", 200, 60, keepRatio: false);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        var img = Assert.IsType<OpenImageElement>(doc.Find("i"));
        Assert.Equal((200, 60), (img.Width, img.Height));
    }

    [Fact]
    public void A13_ResizeBoxShift_KeepsOriginalAspectRatio()
    {
        var doc = Doc(new FakeClock());
        var cmd = TransformController.ResizeBox(doc, "i", 200, 60, keepRatio: true);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        var img = Assert.IsType<OpenImageElement>(doc.Find("i"));
        Assert.Equal(2.0, (double)img.Width / img.Height, 2);
    }

    [Fact]
    public void A13_ResizeBox_ClampedToEightThousand192()
    {
        var doc = Doc(new FakeClock());
        var cmd = TransformController.ResizeBox(doc, "i", 9000, 10, keepRatio: false);
        Assert.NotNull(cmd);

        doc.Execute(cmd!);

        var img = Assert.IsType<OpenImageElement>(doc.Find("i"));
        Assert.Equal((8192, 10), (img.Width, img.Height));
    }

    [Fact]
    public void A13_ResizeRing_DiameterChangesWithinRange()
    {
        var doc = Doc(new FakeClock());
        var grow = TransformController.ResizeRing(doc, "r", 300);
        Assert.NotNull(grow);
        doc.Execute(grow!);
        Assert.Equal(300, Assert.IsType<OpenRingElement>(doc.Find("r")).Diameter);

        var big = TransformController.ResizeRing(doc, "r", 5000);
        Assert.NotNull(big);
        doc.Execute(big!);
        Assert.Equal(4096, Assert.IsType<OpenRingElement>(doc.Find("r")).Diameter);

        var small = TransformController.ResizeRing(doc, "r", 2);
        Assert.NotNull(small);
        doc.Execute(small!);
        Assert.Equal(4, Assert.IsType<OpenRingElement>(doc.Find("r")).Diameter);
    }

    [Fact]
    public void A13_RotateShiftSnapsToFifteenDegrees()
    {
        var doc = Doc(new FakeClock());

        var first = TransformController.Rotate(doc, "i", 37, snap15: true);
        Assert.NotNull(first);
        doc.Execute(first!);
        Assert.Equal(30.0, doc.Find("i")!.Rotation);

        var second = TransformController.Rotate(doc, "i", 53, snap15: true);
        Assert.NotNull(second);
        doc.Execute(second!);
        Assert.Equal(60.0, doc.Find("i")!.Rotation);
    }

    [Fact]
    public void A13_RotateClampedToMinusThreeSixtyToThreeSixty()
    {
        var doc = Doc(new FakeClock());

        var over = TransformController.Rotate(doc, "i", 500, snap15: false);
        Assert.NotNull(over);
        doc.Execute(over!);
        Assert.Equal(360.0, doc.Find("i")!.Rotation);

        var under = TransformController.Rotate(doc, "i", -500, snap15: false);
        Assert.NotNull(under);
        doc.Execute(under!);
        Assert.Equal(-360.0, doc.Find("i")!.Rotation);
    }
}
