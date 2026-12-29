// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>Shared EditBox behavior: Enter commits (UpdateSource, keep focus, select all); Esc reverts to the model value.</summary>
    public static class EditBoxBehavior
    {
        public static readonly DependencyProperty CommitOnEnterProperty = DependencyProperty.RegisterAttached("CommitOnEnter", typeof(bool), typeof(EditBoxBehavior), new PropertyMetadata(false, OnChanged));
        public static bool GetCommitOnEnter(DependencyObject o) { return (bool)o.GetValue(CommitOnEnterProperty); }
        public static void SetCommitOnEnter(DependencyObject o, bool v) { o.SetValue(CommitOnEnterProperty, v); }

        private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tb = d as TextBox; if (tb == null) return;
            tb.PreviewKeyDown -= OnKey;
            if ((bool)e.NewValue) tb.PreviewKeyDown += OnKey;
        }

        private static void OnKey(object sender, KeyEventArgs e)
        {
            var tb = (TextBox)sender;
            if (tb.AcceptsReturn || tb.IsReadOnly) return;
            if (e.Key == Key.Enter || e.Key == Key.Return)
            {
                var be = tb.GetBindingExpression(TextBox.TextProperty);
                if (be == null) return;
                be.UpdateSource();
                // inside a dialog (not MainWindow) let Enter reach the default button
                var w = Window.GetWindow(tb);
                if (w != null && !(w is MainWindow)) return;
                tb.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                var be = tb.GetBindingExpression(TextBox.TextProperty);
                if (be == null) return;
                var w = Window.GetWindow(tb);
                if (w != null && !(w is MainWindow)) return;
                be.UpdateTarget(); Validation.ClearInvalid(be);
                tb.SelectAll();
                e.Handled = true;
            }
        }
    }
}
