// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T073 RED: the checked RadioButton dot in NewThemeDialog must contrast >= 3:1 with the dialog background in
// Studio dark and light (stock Aero2 dot is a hard-coded #212121, invisible on #202020). Colours are read from
// the rendered brushes in the visual tree, never hard-coded.
[Collection("Views")]
public class T073RadioDotContrastTests
{
    public static IEnumerable<object[]> Themes() =>
        new[] { "StudioDark.xaml", "StudioLight.xaml" }.Select(f => new object[] { f });

    private sealed record Probe(Color Bg, List<Color> CheckedDots, List<Color> UncheckedDots);

    private static Probe Run(string themeFile)
    {
        using var ui = new UiSession();
        return ui.Invoke(() =>
        {
            var w = new NewThemeDialog(new string[0]);
            w.Resources.MergedDictionaries.Insert(0, new ResourceDictionary
            { Source = new Uri("/OpenTURZX;component/Themes/" + themeFile, UriKind.Relative) });
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = StudioTestHost.OffscreenCoord; w.Top = StudioTestHost.OffscreenCoord;
            w.Show();
            try
            {
                var h = (RadioButton)w.FindName("OrientH");
                var v = (RadioButton)w.FindName("OrientV");
                h.IsChecked = true; v.IsChecked = false;
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var bg = Assert.IsType<SolidColorBrush>(w.Background).Color;
                return new Probe(bg, Dots(h), Dots(v));
            }
            finally { w.Close(); }
        });
    }

    // Visible, non-transparent solid-filled shapes inside the radio = the dot/glyph candidates.
    private static List<Color> Dots(RadioButton rb)
    {
        rb.ApplyTemplate();
        var res = new List<Color>();
        void Walk(DependencyObject d)
        {
            if (d is Shape s && s.IsVisible && EffectiveOpacity(s) > 0.01 && s.Fill is SolidColorBrush b && b.Color.A > 0)
                res.Add(b.Color);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(rb);
        return res;
    }

    private static double EffectiveOpacity(UIElement e)
    {
        double o = 1;
        for (DependencyObject d = e; d is not null; d = VisualTreeHelper.GetParent(d))
            if (d is UIElement u) o *= u.Opacity;
        return o;
    }

    private static double Lum(Color c)
    {
        static double L(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        double x = Lum(a), y = Lum(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void T073_CheckedRadio_DotContrastsWithDialogBackground(string theme)
    {
        var p = Run(theme);
        Assert.True(p.CheckedDots.Count > 0, $"{theme}: checked radio shows no filled dot/glyph shape.");
        var best = p.CheckedDots.Max(c => Contrast(c, p.Bg));
        Assert.True(best >= 3.0, $"{theme}: best dot contrast {best:F2}:1 < 3:1 (bg {p.Bg}, dots {string.Join(",", p.CheckedDots)}).");
    }

    [Theory]
    [MemberData(nameof(Themes))]
    public void T073_UncheckedRadio_ShowsNoFilledDot(string theme)
    {
        var p = Run(theme);
        Assert.True(p.CheckedDots.Count > 0, $"{theme}: checked radio has no dot (non-vacuous guard).");
        Assert.True(p.UncheckedDots.Count == 0, $"{theme}: unchecked radio shows {p.UncheckedDots.Count} filled shape(s).");
    }
}
