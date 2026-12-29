// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A05 (E06, ED4) list drag keeps ids and render z-order matches list; E23 lock persistence round-trip.
public sealed class ListDragAndLockTests
{
    private static EditorDocument Bars(FakeClock clock, params (string Id, string Fill)[] items) =>
        GeometryKit.Doc(clock, 64, 64, items.Select(i => GeometryKit.Bar(i.Id, 0, 0, i.Fill)).ToArray());

    [Fact]
    public void A05_ListDragFirstToThird_ReordersAndRenderMatchesNewOrder()
    {
        var clock = new FakeClock();
        var abc = new[] { ("a", "#FF0000"), ("b", "#00FF00"), ("c", "#0000FF") };
        var doc = Bars(clock, abc);
        Assert.Equal(new[] { "a", "b", "c" }, EditorTestKit.Ids(doc));
        var before = EditorTestKit.Render(doc).Pixels.ToArray();
        Assert.True(EditorTestKit.CountPixelsDifferingFromCorner(EditorTestKit.Render(doc)) > 0);

        doc.Execute(new ReorderByDragCommand("a", 2));

        Assert.Equal(new[] { "b", "c", "a" }, EditorTestKit.Ids(doc));
        Assert.Equal(3, EditorTestKit.Count(doc));
        var expected = Bars(new FakeClock(), ("b", "#00FF00"), ("c", "#0000FF"), ("a", "#FF0000"));
        var after = EditorTestKit.Render(doc).Pixels;
        Assert.True(after.SequenceEqual(EditorTestKit.Render(expected).Pixels), "render z-order must match list");
        Assert.False(before.SequenceEqual(after), "precondition: reorder changes the render");
    }

}
