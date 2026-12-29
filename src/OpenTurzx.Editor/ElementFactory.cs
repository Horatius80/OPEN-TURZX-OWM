// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// E37 element factory: S03 defaults come from the Core loader (single source), id unique in the document.
public static class ElementFactory
{
    public static OpenElement? Create(EditorDocument document, string kind) =>
        OpenThemeLoader.CreateDefault(kind, document.NewUniqueId(kind));
}
