// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Canvas pick (sec 2.2, E02). List order is z-order; the last element is top-most.
public sealed class HitTester(EditorDocument document)
{
    private (double X, double Y, string Id)? _last;

    public EditorDocument Document => document;

    // Top-most unlocked visible element whose rotated rectangle contains (x, y) in logical px.
    // alt = true cycles to the next element below at the same point.
    public string? Pick(double x, double y, bool alt = false)
    {
        var hits = new List<string>();
        for (int i = document.Elements.Count - 1; i >= 0; i--)
        {
            OpenElement e = document.Elements[i];
            if (document.IsEffectivelyVisible(e.Id) && !document.IsEffectivelyLocked(e.Id) && ElementGeometry.Contains(e, x, y))
            {
                hits.Add(e.Id);
            }
        }
        string? result = null;
        if (hits.Count > 0)
        {
            result = hits[0];
            if (alt && _last is { } l && l.X == x && l.Y == y)
            {
                int k = hits.IndexOf(l.Id);
                result = k >= 0 ? hits[(k + 1) % hits.Count] : hits[0];
            }
        }
        _last = result is null ? null : (x, y, result);
        return result;
    }
}

// Rubber band (sec 2.2, E13).
public static class RubberBand
{
    // Ids of visible unlocked elements fully inside the rectangle, in list order.
    public static IReadOnlyList<string> Select(EditorDocument document, int x0, int y0, int x1, int y1)
    {
        int l = Math.Min(x0, x1), r = Math.Max(x0, x1), t = Math.Min(y0, y1), b = Math.Max(y0, y1);
        return document.Elements
            .Where(e => document.IsEffectivelyVisible(e.Id) && !document.IsEffectivelyLocked(e.Id))
            .Where(e =>
            {
                var bb = ElementGeometry.Bounds(e);
                return bb.Left >= l && bb.Right <= r && bb.Top >= t && bb.Bottom <= b;
            })
            .Select(e => e.Id)
            .ToList();
    }
}
