// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor;

public sealed record Placeholder(string ElementId, string Kind, double X, double Y, double W, double H);

// S11 ED7: elements that render nothing, for editor-only chrome. Predicate is Core RenderRules (shared with the renderer).
public static class PlaceholderDetector
{
    public static IReadOnlyList<Placeholder> Detect(OpenThemeDocument doc, RenderGeometryContext? ctx = null) => 
        doc.Elements.Where(e => e.Visible && RenderRules.RendersNothing(doc, e))
            .Select(e =>
            {
                var (x, y) = ElementGeometry.Origin(e, ctx);
                var (w, h) = ElementGeometry.BoxSize(e, ctx);
                return new Placeholder(e.Id, e.Kind, x, y, w, h);
            }).ToList();
}
