// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T21: selected item of a themed combo drop-down must be highlighted in LIGHT as well (S27.Br.ItemSel was Transparent).
// Expected colours follow S41 1.19/1.20: light = white overlay + bold text, dark = #1A5091.
// Real Light/Dark dictionaries (ThemeManager.Apply) + real CheckS21.xaml S27.ComboItem style + real ComboBox, opened programmatically.
[Collection("Views")]
public class T21ComboSelectedLightTests
{
    private static readonly Color LightSelected = Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF); // S41 1.19 (T185) supersedes S27.Br.ItemSel #D1DCE9
    private static readonly Color LightPopupBg = Color.FromArgb(0xFF, 0xF3, 0xF5, 0xFA);
    private static readonly Color DarkSelected = Color.FromArgb(0xFF, 0x1A, 0x50, 0x91);

    private sealed record Rows(Color Selected, Color Unselected, Color Item0Fg, FontWeight SelectedWeight);

    private static Rows Grab(ThemeMode mode)
    {
        using var ui = new UiSession(); // own STA: the shared Application thread poisons later own-thread Views tests (S08/P12)
        var win = ui.ShowOffscreen(() =>
        {
            var w = new Window { Width = 300, Height = 300 };
            ThemeManager.Apply(mode, w.Resources);
            w.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/CheckS21.xaml", UriKind.Relative) });
            var combo = new ComboBox { Width = 200 };
            combo.Items.Add("alpha");
            combo.Items.Add("beta");
            combo.Items.Add("gamma");
            combo.ItemContainerStyle = (Style)w.FindResource("S27.ComboItem");
            combo.SelectedIndex = 1;
            w.Content = combo;
            return w;
        });
        return ui.Invoke(() =>
        {
            var combo = (ComboBox)win.Content;
            win.UpdateLayout();
            combo.IsDropDownOpen = true;
            win.UpdateLayout();
            win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            ComboBoxItem ItemAt(int i)
            {
                var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(i);
                Assert.NotNull(item);
                item.ApplyTemplate();
                return item;
            }
            T Part<T>(int i, string name) where T : FrameworkElement
            {
                var part = ItemAt(i).Template.FindName(name, ItemAt(i)) as T;
                Assert.NotNull(part);
                return part;
            }
            // T185 template: transparent "Bd" base + "Sel" overlay faded in over 0.1 s; pump until the fade has finished.
            var sel = Part<Border>(1, "Sel");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (sel.Opacity < 1.0 && clock.Elapsed < TimeSpan.FromSeconds(2))
            {
                win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Thread.Sleep(10);
            }
            // Colour actually shown behind the text: the "Sel" overlay when fully opaque, the base when it is hidden.
            Color BgOf(int i)
            {
                var overlay = Part<Border>(i, "Sel");
                Assert.True(overlay.Opacity is 0.0 or 1.0, $"item {i} selection overlay opacity {overlay.Opacity}, expected 0 or 1.");
                var shown = overlay.Opacity == 1.0 ? overlay : Part<Border>(i, "Bd");
                return ((SolidColorBrush)shown.Background).Color;
            }
            var r = new Rows(BgOf(1), BgOf(0), ((SolidColorBrush)ItemAt(1).Foreground).Color, TextElement.GetFontWeight(Part<ContentPresenter>(1, "Tx")));
            combo.IsDropDownOpen = false;
            return r;
        });
    }

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double F(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
        }
        var (hi, lo) = (Math.Max(L(a), L(b)), Math.Min(L(a), L(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    [Fact]
    public void T21_Light_SelectedItem_IsHighlightedAndDistinctFromPopupBg()
    {
        var r = Grab(ThemeMode.Light);
        Assert.NotEqual(LightPopupBg, r.Selected);
        Assert.Equal(LightSelected, r.Selected);
        Assert.Equal(255, r.Selected.A);
        Assert.Equal(FontWeights.Bold, r.SelectedWeight);
        Assert.NotEqual(r.Unselected, r.Selected);
        Assert.True(Contrast(r.Item0Fg, r.Selected) >= 4.5, $"light selected text contrast {Contrast(r.Item0Fg, r.Selected):F2}, expected >= 4.5.");
    }

    [Fact]
    public void T21_Light_UnselectedItem_StaysTransparent()
    {
        var r = Grab(ThemeMode.Light);
        Assert.Equal(0, r.Unselected.A);
    }

    [Fact]
    public void T21_Dark_SelectedItem_StaysBlue()
    {
        var r = Grab(ThemeMode.Dark);
        Assert.Equal(DarkSelected, r.Selected);
    }
}
