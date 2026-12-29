// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

public partial class Faze3CShotTests
{
    [Fact]
    public void Item2_NewThemeDialogs()
    {
        using var ui = new UiSession();
        var loc = Loc();
        foreach (var opt in new[] { "", "A", "B" })
        {
            var dlg = ui.ShowOffscreen(() =>
            {
                var w = new OpenTurzx.App.Editor.Dialogs.NewThemeDialog();
                ThemeManager.Apply(ThemeMode.Dark, w.Resources);
                return w;
            });
            ui.Invoke(() =>
            {
                if (opt.Length == 0)
                {
                    Save(dlg, "2-before-editor-dialog.png", "BEFORE (REAL) - Editor 'New theme' (NewThemeDialog): size, orientation, background; no name", true);
                    return 0;
                }
                var root = (StackPanel)dlg.Content;
                var lbl = new TextBlock { Text = loc.Get("edt.dlg.newtheme.name.label"), Style = (Style)dlg.FindResource("FieldLabel") };
                var box = new TextBox { Style = (Style)dlg.FindResource("EditBox"), Text = "My theme", Margin = new Thickness(0, 4, 0, 14) };
                root.Children.Insert(0, box);
                root.Children.Insert(0, lbl);
                if (opt == "B")
                {
                    // children now: 0 lbl,1 box,2 preset,3 device,4 orient lbl,5 orient,6 bg lbl,7 bg row
                    root.Children[6].Visibility = Visibility.Collapsed;
                    root.Children[7].Visibility = Visibility.Collapsed;
                }
                dlg.UpdateLayout();
                Save(dlg, $"2-after-{opt}.png", opt == "A"
                    ? "AFTER (TARGET) option A - ONE dialog = Editor dialog + Name field on top (size, orientation, background)"
                    : "AFTER (TARGET) option B - ONE dialog = Name + size + orientation; background colour dropped (set in Editor later)", false);
                return 0;
            });
        }
    }

    // Stock Win32 MessageBox look-alike: native dialogs cannot be captured in-process (documented in README).
    private static void StockShot(string file, string title, string msg, string glyph, Brush glyphBrush, string[] buttons)
    {
        var ff = new FontFamily("Segoe UI");
        var grid = new Grid { Width = 420, Background = Brushes.White };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var cap = new TextBlock { Text = title, FontFamily = ff, FontSize = 12, Margin = new Thickness(10, 7, 0, 7) };
        var body = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 22, 16, 22) };
        body.Children.Add(new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = glyphBrush, Margin = new Thickness(0, 0, 14, 0),
            Child = new TextBlock { Text = glyph, Foreground = Brushes.White, FontFamily = ff, FontWeight = FontWeights.Bold, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        body.Children.Add(new TextBlock { Text = msg, FontFamily = ff, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 320, VerticalAlignment = VerticalAlignment.Center });
        var strip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Background = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)) };
        foreach (var b in buttons) strip.Children.Add(new Border { Width = 76, Height = 24, Margin = new Thickness(6, 12, 6, 12), Background = new SolidColorBrush(Color.FromRgb(0xE1, 0xE1, 0xE1)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xAD, 0xAD, 0xAD)), BorderThickness = new Thickness(1), Child = new TextBlock { Text = b, FontFamily = ff, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
        var stripHost = new Border { Background = strip.Background, Child = strip };
        Grid.SetRow(cap, 0); Grid.SetRow(body, 1); Grid.SetRow(stripHost, 2);
        grid.Children.Add(cap); grid.Children.Add(body); grid.Children.Add(stripHost);
        grid.Measure(new Size(420, 1000)); grid.Arrange(new Rect(grid.DesiredSize)); grid.UpdateLayout();
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)grid.ActualWidth, (int)grid.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(grid);
        SavePng(rtb, file, "BEFORE (REAL app call, stock Win32 MessageBox redrawn: native box not capturable in-process)", true);
    }

    [Fact]
    public void Item3_MessageBoxes()
    {
        using var ui = new UiSession();
        var loc = Loc();
        const string crash = "OpenTURZX hit an unexpected error and must close. Details: C:\\Users\\me\\AppData\\Local\\OpenTURZX\\logs\\crash-20261203-101500.txt";
        const string warn = "The permanent elevated helper was not removed. Remove it manually in an administrator prompt: schtasks /delete /tn \"OpenTURZX-Helper\" /f   and   rmdir /s /q \"C:\\ProgramData\\OpenTURZX\"";
        const string ask = "Also delete your OpenTURZX settings?";
        ui.Invoke(() =>
        {
            var red = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
            var amber = new SolidColorBrush(Color.FromRgb(0xE0, 0xA0, 0x00));
            var blue = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD4));
            StockShot("3-before-crash.png", "OpenTURZX", crash, "X", red, new[] { "OK" });
            StockShot("3-before-installer-warn.png", "OpenTURZX", warn, "!", amber, new[] { "OK" });
            StockShot("3-before-installer-ask.png", "OpenTURZX", ask, "?", blue, new[] { "Yes", "No" });
            return 0;
        });
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            var m = mode == ThemeMode.Dark ? "dark" : "light";
            Show(ui, loc, mode, $"3-after-crash-{m}.png", "Dlg.Error", crash, "Copy details", "OK", false, false);
            Show(ui, loc, mode, $"3-after-installer-warn-{m}.png", "Dlg.Notice", warn, null, "OK", false, false);
            Show(ui, loc, mode, $"3-after-installer-ask-{m}.png", "Dlg.Confirm", ask, null, "Yes", true, true);
        }
    }

    private static void Show(UiSession ui, OpenTurzx.Core.Localization.LocalizationService loc, ThemeMode mode, string file, string id, string msg, string? extra, string ok, bool hasCancel, bool defaultNo)
    {
        var w = ui.ShowOffscreen(() =>
        {
            var d = DialogWindow.Create(new ConfirmRequest(id == "Dlg.Notice" ? "Dlg.Error" : id, "dlg.btn.ok", "dlg.btn.ok", defaultNo ? DialogButton.Cancel : DialogButton.Ok), loc);
            ThemeManager.Apply(mode, d.Resources);
            var tbs = All<TextBlock>(d).ToList();
            tbs[1].Text = "OpenTURZX"; tbs[2].Text = msg; d.Title = "OpenTURZX";
            var btns = All<Button>(d).ToList();
            if (id == "Dlg.Error") { btns[0].Content = extra ?? "Copy details"; if (extra is null) btns[0].Visibility = Visibility.Collapsed; btns[1].Content = ok; }
            else { btns[0].Content = ok; btns[1].Content = hasCancel ? "No" : "Cancel"; if (!hasCancel) btns[1].Visibility = Visibility.Collapsed; }
            return d;
        });
        ui.Invoke(() => { Save(w, file, $"AFTER (TARGET) - themed DialogWindow, {mode}; Esc = {(id == "Dlg.Confirm" ? "No" : "OK/close")}; ids {id}.Ok" + (id == "Dlg.Confirm" ? "/.Cancel" : ""), false); return 0; });
    }
}
