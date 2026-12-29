// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenTurzx.App.Views;

// S17 "Disk row overflow". Children in order: label (TextBlock), icon (TextBlock), bar (FrameworkElement), value (TextBlock).
// The panel spans the card minus 6 px each side; it recomputes everything from the base font on every pass (no drift).
public sealed class DiskRowPanel : Panel
{
    public const double MinBar = 20, NormalBar = 60, MarginHi = 14, MarginLo = 6, PanelOverhang = 6;
    private const double LabelIconGap = 4, IconBarGap = 6, ValueGap = 12, MinFontDip = 9.0 * 96.0 / 72.0, PointDip = 96.0 / 72.0;
    private const string WorstValue = "88°";

    public static readonly DependencyProperty BaseFontSizeProperty =
        DependencyProperty.Register(nameof(BaseFontSize), typeof(double), typeof(DiskRowPanel),
            new FrameworkPropertyMetadata(19.5, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double BaseFontSize { get => (double)GetValue(BaseFontSizeProperty); set => SetValue(BaseFontSizeProperty, value); }

    private double _inset, _labelW, _iconW, _barW, _valueW, _reserve;
    private bool _hasIcon, _cut;

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count < 4) return default;
        var label = (TextBlock)InternalChildren[0];
        var icon = (TextBlock)InternalChildren[1];
        var bar = (FrameworkElement)InternalChildren[2];
        var value = (TextBlock)InternalChildren[3];
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var wp = double.IsInfinity(available.Width) ? 270 - (2 * PanelOverhang) : available.Width;

        var size = BaseFontSize;
        _cut = false;
        label.FontSize = size;
        value.FontSize = size;
        value.Measure(inf);
        _valueW = value.DesiredSize.Width;
        _reserve = WorstWidth(value, size);
        _hasIcon = HasGlyph(icon);
        icon.Visibility = _hasIcon ? Visibility.Visible : Visibility.Collapsed;
        icon.FontSize = size * 21.0 / 19.5;
        icon.Measure(inf);
        _iconW = _hasIcon ? icon.DesiredSize.Width : 0;
        var iconBlock = _hasIcon ? LabelIconGap + _iconW + IconBarGap : IconBarGap;

        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.TextWrapping = TextWrapping.NoWrap;
        label.Measure(inf);
        _labelW = label.DesiredSize.Width;

        double Bar(double m) => wp - (2 * (m - PanelOverhang)) - _labelW - iconBlock - ValueGap - _reserve;

        // Fallback 1+2: keep font, shrink bar to 60, then reduce side margins 14 -> 6.
        var margin = MarginHi;
        while (Bar(margin) < NormalBar && margin > MarginLo) margin -= 1;
        _barW = Bar(margin);
        if (_barW < NormalBar && _barW >= MinBar)
            Trace.TraceWarning("DiskRow: bar {0:0.#} px below {1} px (margins {2})", _barW, NormalBar, margin);

        // Fallback 4: bar would drop under 20 px -> shrink label font 1 pt at a time (floor 9 pt), then ellipsis.
        if (_barW < MinBar)
        {
            Trace.TraceWarning("DiskRow: label too long, bar would be {0:0.#} px", _barW);
            while (_barW < MinBar && size - PointDip >= MinFontDip - 0.001)
            {
                size = Math.Max(MinFontDip, size - PointDip);
                label.FontSize = size;
                label.Measure(inf);
                _labelW = label.DesiredSize.Width;
                _barW = Bar(MarginLo);
            }

            if (_barW < MinBar)
            {
                var limit = wp - (2 * (MarginLo - PanelOverhang)) - iconBlock - ValueGap - _reserve - MinBar;
                _cut = true;
                _labelW = Math.Max(0, Math.Min(_labelW, limit));
                _barW = MinBar;
            }

            margin = MarginLo;
        }

        _inset = margin - PanelOverhang;
        bar.Measure(new Size(Math.Max(0, _barW), double.PositiveInfinity));
        label.Measure(_cut ? new Size(_labelW, double.PositiveInfinity) : inf);
        var h = Math.Max(Math.Max(label.DesiredSize.Height, value.DesiredSize.Height), _hasIcon ? icon.DesiredSize.Height : 0);
        return new Size(double.IsInfinity(available.Width) ? wp : available.Width, h);
    }

    protected override Size ArrangeOverride(Size final)
    {
        if (InternalChildren.Count < 4) return final;
        var label = (TextBlock)InternalChildren[0];
        var icon = (TextBlock)InternalChildren[1];
        var bar = (FrameworkElement)InternalChildren[2];
        var value = (TextBlock)InternalChildren[3];
        double Y(UIElement e, double dy = 0) => ((final.Height - e.DesiredSize.Height) / 2) + dy;

        var x = _inset;
        label.Arrange(new Rect(x, Y(label), _cut ? _labelW : label.DesiredSize.Width, label.DesiredSize.Height));
        x += _labelW;
        if (_hasIcon)
        {
            x += LabelIconGap;
            icon.Arrange(new Rect(x, Y(icon), _iconW, icon.DesiredSize.Height));
            x += _iconW;
        }
        else icon.Arrange(new Rect(0, 0, 0, 0));

        x += IconBarGap;
        bar.Arrange(new Rect(x, Y(bar, 2), _barW, bar.DesiredSize.Height));
        // Value is right-clamped to the card margin; a wider-than-reserved value grows left into the gap, never into the bar.
        var vw = Math.Max(0, Math.Min(_valueW, final.Width - (2 * _inset) - _barW));
        value.Arrange(new Rect(final.Width - _inset - vw, Y(value), vw, value.DesiredSize.Height));
        return final;
    }

    private static double WorstWidth(TextBlock like, double size)
    {
        var tf = new Typeface(like.FontFamily, like.FontStyle, like.FontWeight, like.FontStretch);
        var dpi = VisualTreeHelper.GetDpi(like).PixelsPerDip;
        return new FormattedText(WorstValue, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, tf, size, Brushes.Black, dpi).WidthIncludingTrailingWhitespace;
    }

    private static bool HasGlyph(TextBlock icon)
    {
        if (string.IsNullOrEmpty(icon.Text)) return false;
        var tf = new Typeface(icon.FontFamily, icon.FontStyle, icon.FontWeight, icon.FontStretch);
        return tf.TryGetGlyphTypeface(out var gt) && gt.CharacterToGlyphMap.ContainsKey(icon.Text[0]);
    }
}
