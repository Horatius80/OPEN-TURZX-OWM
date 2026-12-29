// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App.ViewModels;

// S11 E5 seam (ED6): Thm.Edit / Thm.New open the theme editor window through this interface.
// The concrete window and its EditorDocument live in OpenTurzx.App (this project stays free of editor types).
public interface IEditorWindowOpener
{
    void OpenTheme(string themeKey);
    void OpenNew();
    void OpenNew(string name, int width, int height, string backgroundHex) => OpenNew();
}
