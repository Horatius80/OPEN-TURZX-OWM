// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// Shared "draws something" rules: used by OpenThemeRenderer and by the editor placeholder detector (S11 ED7).
public static class RenderRules
{
    // ring/bar/chart/needle need a binding to draw (sec 2.4).
    public static bool NeedsBinding(OpenElement e) => e is OpenRingElement or OpenBarElement or OpenChartElement or OpenNeedleElement;

    public static bool IsBound(OpenElement e) => e switch
    {
        OpenRingElement r => r.Binding is not null,
        OpenBarElement b => b.Binding is not null,
        OpenChartElement c => c.Binding is not null,
        OpenNeedleElement n => n.Binding is not null,
        OpenLabelElement l => l.Binding is not null,
        _ => false,
    };

    public static bool HasAsset(OpenThemeDocument doc, string? source) => source is not null && doc.Assets.ContainsKey(source);

    // True when the renderer produces no pixels for a visible element of these kinds.
    public static bool RendersNothing(OpenThemeDocument doc, OpenElement e) => e switch
    {
        OpenRingElement or OpenBarElement or OpenChartElement or OpenNeedleElement => !IsBound(e),
        OpenLabelElement l => l.Binding is null && string.IsNullOrEmpty(l.Text),
        OpenImageElement i => !HasAsset(doc, i.Source),
        OpenVideoElement v => !HasAsset(doc, v.Source) && !HasAsset(doc, v.Still),
        OpenHandElement h => !HasAsset(doc, h.Source),
        _ => false,
    };
}
