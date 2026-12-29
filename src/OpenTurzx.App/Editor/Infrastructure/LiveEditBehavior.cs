// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>T788: rejects a committed value that is not an integer in Min..Max (the source is not updated, the box shows the default WPF error). Blank = ignored by the model.</summary>
    internal sealed class IntRangeRule : ValidationRule
    {
        public int Min { get; set; }
        public int Max { get; set; }
        public override ValidationResult Validate(object value, CultureInfo cultureInfo)
        {
            var text = (value as string ?? "").Trim();
            int v;
            if (text.Length == 0 || (int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v) && v >= Min && v <= Max)) return ValidationResult.ValidResult;
            return new ValidationResult(false, Min.ToString(CultureInfo.InvariantCulture) + " – " + Max.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Minimal undo surface used by LiveEditBehavior (one focus session = one undo step).</summary>
    public interface IEditUndo { int Position { get; } void BreakMerge(); void Discard(); }

    /// <summary>Live inspector box (X, Y, W, H, font size, text content). Binding stays LostFocus; this behaviour commits valid input on every keystroke
    /// without rewriting the box, makes one focus session = one undo step, Esc = revert to the focus-start value, blur/Enter show the clamped or last valid value.
    /// Range: "min,max" for integers, "text" for free text.</summary>
    public static class LiveEditBehavior
    {
        public static readonly DependencyProperty RangeProperty = DependencyProperty.RegisterAttached("Range", typeof(string), typeof(LiveEditBehavior), new PropertyMetadata(null, OnRangeChanged));
        public static string GetRange(DependencyObject o) { return (string)o.GetValue(RangeProperty); }
        public static void SetRange(DependencyObject o, string v) { o.SetValue(RangeProperty, v); }

        private sealed class Session { public bool Active; public bool Busy; public string StartText; public int StartPos; }
        private static readonly DependencyProperty SessionProperty = DependencyProperty.RegisterAttached("Session", typeof(Session), typeof(LiveEditBehavior));

        private static void OnRangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var tb = d as TextBox; if (tb == null) return;
            tb.GotKeyboardFocus -= OnGotFocus; tb.PreviewLostKeyboardFocus -= OnPreviewLost; tb.LostKeyboardFocus -= OnLost;
            tb.TextChanged -= OnTextChanged; tb.RemoveHandler(UIElement.PreviewKeyDownEvent, (KeyEventHandler)OnKey);
            if (e.NewValue == null) return;
            tb.GotKeyboardFocus += OnGotFocus; tb.PreviewLostKeyboardFocus += OnPreviewLost; tb.LostKeyboardFocus += OnLost;
            tb.TextChanged += OnTextChanged; tb.AddHandler(UIElement.PreviewKeyDownEvent, (KeyEventHandler)OnKey, true);
        }

        private static Session Get(TextBox tb)
        {
            var s = (Session)tb.GetValue(SessionProperty);
            if (s == null) { s = new Session(); tb.SetValue(SessionProperty, s); }
            return s;
        }

        /// <summary>Seam: the editor shell sets this to resolve the undo stack that owns a text box (null = no undo integration).</summary>
        public static Func<TextBox, IEditUndo> UndoProvider { get; set; }

        private static IEditUndo Stack(TextBox tb) { return UndoProvider == null ? null : UndoProvider(tb); }

        private static bool IsText(TextBox tb) { return GetRange(tb) == "text"; }

        /// <summary>0 = valid, 1 = number but out of range (clamped returned), 2 = not a number.</summary>
        private static int Check(TextBox tb, out int clamped)
        {
            clamped = 0;
            var p = (GetRange(tb) ?? "0,0").Split(',');
            int min = int.Parse(p[0], CultureInfo.InvariantCulture), max = int.Parse(p[1], CultureInfo.InvariantCulture), v;
            if (!int.TryParse((tb.Text ?? "").Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v)) return 2;
            clamped = Math.Max(min, Math.Min(max, v));
            return clamped == v ? 0 : 1;
        }

        private static void Refresh(TextBox tb, Session s)
        {
            var be = tb.GetBindingExpression(TextBox.TextProperty);
            if (be == null) return;
            s.Busy = true;
            try { be.UpdateTarget(); Validation.ClearInvalid(be); }
            finally { s.Busy = false; }
        }

        private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var tb = (TextBox)sender; var s = Get(tb);
            if (s.Active || e.OriginalSource != tb) return;
            var st = Stack(tb);
            s.Active = true; s.StartText = tb.Text; s.StartPos = st == null ? 0 : st.Position;
            if (st != null) st.BreakMerge();
        }

        private static void OnPreviewLost(object sender, KeyboardFocusChangedEventArgs e)
        {
            var tb = (TextBox)sender; var s = Get(tb);
            if (!s.Active || e.OriginalSource != tb) return;
            if (IsText(tb)) { DropIfUnchanged(tb, s); return; }
            Normalize(tb, s);
            DropIfUnchanged(tb, s);
        }

        /// <summary>fix66: retyping the focus-start value removes the entry this session created (no undo, no redo).</summary>
        private static void DropIfUnchanged(TextBox tb, Session s)
        {
            var st = Stack(tb);
            if (st == null || st.Position != s.StartPos + 1) return;
            bool same;
            if (IsText(tb)) same = string.Equals(tb.Text ?? "", s.StartText ?? "", StringComparison.Ordinal);
            else
            {
                int c, a; if (Check(tb, out c) != 0) return;
                same = int.TryParse((s.StartText ?? "").Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out a) && a == c;
            }
            if (same) st.Discard();
        }

        /// <summary>Invalid text -> last valid model value; out of range -> clamped text (committed by the binding / Enter).</summary>
        private static void Normalize(TextBox tb, Session s)
        {
            int c; int r = Check(tb, out c);
            if (r == 0) return;
            if (r == 2) { AbandonToStart(tb, s); return; }
            s.Busy = true;
            try { tb.Text = c.ToString(CultureInfo.InvariantCulture); } finally { s.Busy = false; }
        }

        /// <summary>fix67: empty / non-number = abandoned edit, back to the focus-start value (same route as Esc), no undo entry.</summary>
        private static void AbandonToStart(TextBox tb, Session s)
        {
            var st = Stack(tb);
            if (st != null && st.Position == s.StartPos + 1) st.Discard();
            else if (st != null && st.Position != s.StartPos) { Refresh(tb, s); return; }
            else
            {
                var be = tb.GetBindingExpression(TextBox.TextProperty);
                s.Busy = true; try { tb.Text = s.StartText; } finally { s.Busy = false; }
                if (be != null) be.UpdateSource();
            }
            Refresh(tb, s);
        }

        private static void OnLost(object sender, KeyboardFocusChangedEventArgs e)
        {
            var tb = (TextBox)sender; var s = Get(tb);
            if (!s.Active || e.OriginalSource != tb) return;
            s.Active = false;
            // after the LostFocus binding commit: show the committed value (clamp/rounding), clear any error, end the merge session
            tb.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (tb.IsKeyboardFocused) return;
                Refresh(tb, s);
                var st = Stack(tb); if (st != null) st.BreakMerge();
            }), DispatcherPriority.Input);
        }

        private static void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            var tb = (TextBox)sender; var s = Get(tb);
            if (!s.Busy && !tb.IsKeyboardFocused && !IsText(tb) && tb.IsLoaded && tb.IsEnabled) { CommitUnfocused(tb, s); return; } // fix105 T6: UIA SetValue / programmatic edit, no keyboard focus
            if (!s.Active || s.Busy || !tb.IsKeyboardFocused || IsText(tb)) return; // text content: binding is already PropertyChanged
            int c; if (Check(tb, out c) != 0) return; // partial / invalid / out of range: model untouched, no error while typing
            var be = tb.GetBindingExpression(TextBox.TextProperty);
            if (be == null) return;
            string typed = tb.Text; int caret = tb.CaretIndex, ss = tb.SelectionStart, sl = tb.SelectionLength;
            be.UpdateSource();
            if (tb.Text != typed) // fix67: the edit refresh must not rewrite the focused box
            {
                s.Busy = true;
                try { tb.Text = typed; tb.Select(ss, sl); if (sl == 0) tb.CaretIndex = caret; }
                finally { s.Busy = false; }
            }
        }

        /// <summary>fix105 T6: a valid number set while the box has no keyboard focus (UIA ValuePattern, screen reader) commits at once (one undo step per set).
        /// Skipped when the text already equals the bound value (binding refresh / model change).</summary>
        private static void CommitUnfocused(TextBox tb, Session s)
        {
            int c; if (Check(tb, out c) != 0) return;
            var be = tb.GetBindingExpression(TextBox.TextProperty);
            if (be == null || be.Status != BindingStatus.Active) return;
            var src = be.ResolvedSource; var name = be.ResolvedSourcePropertyName;
            if (src != null && !string.IsNullOrEmpty(name))
            {
                var pi = src.GetType().GetProperty(name);
                if (pi != null)
                {
                    var cur = pi.GetValue(src, null);
                    if (cur != null && Convert.ToString(cur, CultureInfo.InvariantCulture) == c.ToString(CultureInfo.InvariantCulture)) return;
                }
            }
            var st = Stack(tb); if (st != null) st.BreakMerge();
            be.UpdateSource();
            if (st != null) st.BreakMerge();
        }

        private static void OnKey(object sender, KeyEventArgs e)
        {
            var tb = (TextBox)sender; var s = Get(tb);
            if (!s.Active || tb.AcceptsReturn || tb.IsReadOnly) return;
            var w = Window.GetWindow(tb);
            if (e.Key == Key.Enter || e.Key == Key.Return)
            {
                if (IsText(tb)) return;
                Normalize(tb, s);
                var be = tb.GetBindingExpression(TextBox.TextProperty);
                if (be != null) { be.UpdateSource(); DropIfUnchanged(tb, s); Refresh(tb, s); }
                if (w is MainWindow) tb.SelectAll();
            }
            else if (e.Key == Key.Escape)
            {
                if (w != null && !(w is MainWindow)) return;
                var st = Stack(tb);
                if (st != null && st.Position == s.StartPos + 1) st.Discard();
                else if (tb.Text != s.StartText || (st != null && st.Position != s.StartPos))
                {
                    var be = tb.GetBindingExpression(TextBox.TextProperty);
                    s.Busy = true; try { tb.Text = s.StartText; } finally { s.Busy = false; }
                    if (be != null) be.UpdateSource();
                }
                Refresh(tb, s);
                tb.SelectAll();
                e.Handled = true;
            }
        }
    }
}
