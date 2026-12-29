// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Windows;
using System.Windows.Controls;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>
    /// fix49: toolbar button content = icon, text, optional dropdown arrow (children 0,1,2).
    /// Wide: one row (icon, text, arrow). Compact: icon on top, text (+ arrow) centered below.
    /// Mode comes from the inherited attached property Compact (set on the toolbar panel).
    /// </summary>
    public class TbContent : Panel
    {
        public static readonly DependencyProperty CompactProperty = DependencyProperty.RegisterAttached(
            "Compact", typeof(bool), typeof(TbContent),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsArrange, OnCompactChanged));

        public static bool GetCompact(DependencyObject d) { return (bool)d.GetValue(CompactProperty); }
        public static void SetCompact(DependencyObject d, bool v) { d.SetValue(CompactProperty, v); }

        private static void OnCompactChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var t = d as TbContent;
            if (t != null) { t.InvalidateMeasure(); t.InvalidateArrange(); }
        }

        private const double GapWide = 8, GapArrow = 6, GapCompact = 2;

        private UIElement Child(int i) { return i < InternalChildren.Count ? InternalChildren[i] : null; }

        private static Size Meas(UIElement e, Size avail)
        {
            if (e == null) return new Size(0, 0);
            e.Measure(avail);
            return e.DesiredSize;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
            Size ic = Meas(Child(0), inf), tx = Meas(Child(1), inf), ar = Meas(Child(2), inf);
            bool hasT = Child(1) != null && tx.Width > 0, hasA = Child(2) != null;
            if (!GetCompact(this))
            {
                double w = ic.Width + (hasT ? GapWide + tx.Width : 0) + (hasA ? GapArrow + ar.Width : 0);
                double h = Math.Max(ic.Height, Math.Max(tx.Height, ar.Height));
                return new Size(w, h);
            }
            double rowW = tx.Width + (hasA ? (hasT ? GapArrow : 0) + ar.Width : 0);
            double rowH = Math.Max(tx.Height, ar.Height);
            return new Size(Math.Max(ic.Width, rowW), ic.Height + (hasT || hasA ? GapCompact + rowH : 0));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            UIElement i0 = Child(0), i1 = Child(1), i2 = Child(2);
            Size ic = i0 != null ? i0.DesiredSize : new Size(), tx = i1 != null ? i1.DesiredSize : new Size(), ar = i2 != null ? i2.DesiredSize : new Size();
            bool hasT = i1 != null && tx.Width > 0, hasA = i2 != null;
            if (!GetCompact(this))
            {
                double w = ic.Width + (hasT ? GapWide + tx.Width : 0) + (hasA ? GapArrow + ar.Width : 0);
                double h = Math.Max(ic.Height, Math.Max(tx.Height, ar.Height));
                double x = Math.Max(0, (finalSize.Width - w) / 2), y = Math.Max(0, (finalSize.Height - h) / 2);
                if (i0 != null) { i0.Arrange(new Rect(x, y + (h - ic.Height) / 2, ic.Width, ic.Height)); x += ic.Width; }
                if (hasT) { x += GapWide; i1.Arrange(new Rect(x, y + (h - tx.Height) / 2, tx.Width, tx.Height)); x += tx.Width; }
                if (hasA) { x += GapArrow; i2.Arrange(new Rect(x, y + (h - ar.Height) / 2, ar.Width, ar.Height)); }
                return finalSize;
            }
            double rowW = tx.Width + (hasA ? (hasT ? GapArrow : 0) + ar.Width : 0);
            double rowH = Math.Max(tx.Height, ar.Height);
            double total = ic.Height + (hasT || hasA ? GapCompact + rowH : 0);
            double top = Math.Max(0, (finalSize.Height - total) / 2);
            if (i0 != null) i0.Arrange(new Rect(Math.Max(0, (finalSize.Width - ic.Width) / 2), top, ic.Width, ic.Height));
            double ry = top + ic.Height + GapCompact, rx = Math.Max(0, (finalSize.Width - rowW) / 2);
            if (hasT) { i1.Arrange(new Rect(rx, ry + (rowH - tx.Height) / 2, tx.Width, tx.Height)); rx += tx.Width + (hasA ? GapArrow : 0); }
            if (hasA) i2.Arrange(new Rect(rx, ry + (rowH - ar.Height) / 2, ar.Width, ar.Height));
            return finalSize;
        }
    }
}
