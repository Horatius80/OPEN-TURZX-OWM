// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>Code-built dialog helpers (Prepare/Btn/Row copied from the original StudioUi; brush keys mapped to Studio.*; ids/names added).</summary>
    public static class StudioUi
    {
        private static ResourceDictionary _styles;
        /// <summary>S15: editor-scoped Studio styles (implicit styles must never reach App.Resources).</summary>
        public static ResourceDictionary Styles => _styles ??= new ResourceDictionary { Source = new System.Uri("/OpenTURZX;component/Themes/StudioStyles.xaml", System.UriKind.Relative) };
        public static void MergeStyles(FrameworkElement fe)
        {
            if (fe != null && !fe.Resources.MergedDictionaries.Contains(Styles)) fe.Resources.MergedDictionaries.Add(Styles);
        }
        public static Style Style(string key) => Styles[key] as Style;
        public static void Prepare(Window w)
        {
            MergeStyles(w);
            w.ResizeMode = ResizeMode.NoResize; w.ShowInTaskbar = false;
            w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            w.SetResourceReference(Control.BackgroundProperty, "Studio.Bg");
            w.SetResourceReference(Control.FontFamilyProperty, "Studio.UiFont");
            w.SetResourceReference(Control.ForegroundProperty, "Studio.Text");
            w.FontSize = 13; w.UseLayoutRounding = true;
            w.ShowActivated = false;
        }
        public static Button Btn(string text, bool def, bool cancel, string id = null)
        {
            var b = new Button { Content = text, IsDefault = def, IsCancel = cancel };
            var st = Style(def ? "DlgButtonAccent" : "DlgButton");
            if (st != null) b.Style = st; else b.MinWidth = 84;
            AutomationProperties.SetName(b, text);
            if (id != null) AutomationProperties.SetAutomationId(b, id);
            return b;
        }
        public static StackPanel Row()
        {
            return new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        }
    }
}
