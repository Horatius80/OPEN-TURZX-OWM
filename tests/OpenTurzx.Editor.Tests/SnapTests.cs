// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A14 (E17) snapping: 6 screen px threshold, Alt disables, grid 10, unselected element edges.
public sealed class SnapTests
{
    [Fact]
    public void A14_NearCanvasCentre_SnapsWithinSixPixelsAndAltDisables()
    {
        // Canvas 400x300, centre (200,150). Element 20x10: x=194 centre 204 (2 px off), y=143 centre 148 (2 px off).
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("e", 194, 143, 20, 10));
        var snap = new Snapper(doc);

        Assert.Equal((190, 145), snap.Snap("e", 194, 143, 1.0, altDisables: false));
        Assert.Equal((194, 143), snap.Snap("e", 194, 143, 1.0, altDisables: true));
    }

    [Fact]
    public void A14_ThresholdIsSixScreenPixelsSoAtZoomTwoItIsThreeLogical()
    {
        // Centre offset 4 logical px: outside 3 logical px at 200 % zoom. y offset 2 logical px: inside.
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("e", 194, 143, 20, 10));
        var snap = new Snapper(doc);
        Assert.Equal((190, 145), snap.Snap("e", 194, 143, 1.0, altDisables: false));

        Assert.Equal((194, 145), snap.Snap("e", 194, 143, 2.0, altDisables: false));
    }

    [Fact]
    public void A14_FarFromCentre_NoSnap()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("e", 194, 143, 20, 10));
        var snap = new Snapper(doc);
        Assert.Equal((190, 145), snap.Snap("e", 194, 143, 1.0, altDisables: false));

        Assert.Equal((180, 100), snap.Snap("e", 180, 100, 1.0, altDisables: false));
    }

    [Fact]
    public void A14_GridTen_SnapsToMultiplesOfTen()
    {
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300, GeometryKit.Image("e", 100, 100, 20, 10));
        var snap = new Snapper(doc) { GridStep = 10 };

        Assert.Equal((40, 50), snap.Snap("e", 37, 52, 1.0, altDisables: false));
    }

    [Fact]
    public void A14_UnselectedElementEdge_IsASnapCandidate()
    {
        // Mover 20x10 at x=278: right edge 298 is 2 px from neighbour left edge 300 -> snaps so right edge = 300.
        var doc = GeometryKit.Doc(new FakeClock(), 400, 300,
            GeometryKit.Image("a", 278, 100, 20, 10),
            GeometryKit.Image("b", 300, 100, 50, 10));
        var snap = new Snapper(doc);

        Assert.Equal((280, 100), snap.Snap("a", 278, 100, 1.0, altDisables: false));
    }
}
