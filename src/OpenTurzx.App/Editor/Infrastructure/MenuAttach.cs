// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System.Windows;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>Attached glyph (Fluent icon-font char) and shortcut hint for MenuBtn items.</summary>
    public static class MenuAttach
    {
        public static readonly DependencyProperty GlyphProperty = DependencyProperty.RegisterAttached("Glyph", typeof(string), typeof(MenuAttach), new PropertyMetadata(""));
        public static readonly DependencyProperty HintProperty = DependencyProperty.RegisterAttached("Hint", typeof(string), typeof(MenuAttach), new PropertyMetadata(""));
        public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(System.Windows.Media.Geometry), typeof(MenuAttach), new PropertyMetadata(null));
        /// <summary>Opt-in: draw the glyph with the bundled IconFont instead of Studio.IconFont.</summary>
        public static readonly DependencyProperty UseIconFontProperty = DependencyProperty.RegisterAttached("UseIconFont", typeof(bool), typeof(MenuAttach), new PropertyMetadata(false));
        public static bool GetUseIconFont(DependencyObject o) { return (bool)o.GetValue(UseIconFontProperty); }
        public static void SetUseIconFont(DependencyObject o, bool v) { o.SetValue(UseIconFontProperty, v); }
        public static System.Windows.Media.Geometry GetIcon(DependencyObject o) { return (System.Windows.Media.Geometry)o.GetValue(IconProperty); }
        public static void SetIcon(DependencyObject o, System.Windows.Media.Geometry v) { o.SetValue(IconProperty, v); }
        public static string GetGlyph(DependencyObject o) { return (string)o.GetValue(GlyphProperty); }
        public static void SetGlyph(DependencyObject o, string v) { o.SetValue(GlyphProperty, v); }
        public static string GetHint(DependencyObject o) { return (string)o.GetValue(HintProperty); }
        public static void SetHint(DependencyObject o, string v) { o.SetValue(HintProperty, v); }
    }
}
