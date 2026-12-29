// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// T1007 (user decision 2026-12-26, approved overview-1/2.png): DialogFrame rail icon font is a parameter (default IconFont);
// the rename dialog shows E8AC in Font.SystemIcons; grey buttons keep the S20 corner radius (4).
// Off-screen, no OS input.
[Collection("Views")]
public class T1007DialogFrameTests
{
    private static Window Create(string kind) => kind == "Bg"
        ? new BgColorDialog()
        : new TextPromptDialog("Rename", "Name", "Theme 1");

    private static string Prefix(string kind) => kind == "Bg" ? "Edt.Dlg.BgColor." : "Edt.Dlg.TextPrompt.";

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static Button Btn(Window w, string id) => Assert.IsAssignableFrom<Button>(FindById(w, id));

    // The rail icon is the TextBlock in the left rail: walk to the TextBlock whose AutomationId is empty
    // (icon and close both have AutomationProperties.Name = string.Empty).
    private static TextBlock RailIcon(Window w)
    {
        foreach (var tb in All<TextBlock>(w))
            if (AutomationProperties.GetName(tb) == string.Empty && tb.FontSize == 26) return tb;
        throw new Xunit.Sdk.XunitException("rail icon TextBlock not found");
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var hit in All<T>(VisualTreeHelper.GetChild(root, i))) yield return hit;
        }
    }

    // Close button = Win.Close, always the default IconFont (never the rail fontKey).
    private static TextBlock CloseGlyph(Window w)
    {
        var close = Btn(w, "Win.Close");
        return All<TextBlock>(close).Single();
    }

    private static (Window W, UiSession Ui) Open(string kind, ThemeMode mode)
    {
        var ui = new UiSession();
        var w = ui.ShowOffscreen(() => Create(kind));
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        return (w, ui);
    }

    [Theory]
    [InlineData("Bg", ThemeMode.Dark)]
    [InlineData("Bg", ThemeMode.Light)]
    [InlineData("Text", ThemeMode.Dark)]
    [InlineData("Text", ThemeMode.Light)]
    public void DefaultCall_RailUsesIconFont_CloseAlwaysIconFont(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                // BgColorDialog passes the rail fontKey default ("IconFont"); TextPromptDialog now passes "Font.SystemIcons",
                // so assert per kind: Bg rail = IconFont resource, Text rail = Font.SystemIcons resource; close is always IconFont.
                var rail = RailIcon(w);
                var close = CloseGlyph(w);
                var iconFont = (FontFamily)w.FindResource("IconFont");
                if (kind == "Bg") Assert.Equal(iconFont, rail.FontFamily);
                else Assert.Equal((FontFamily)w.FindResource("Font.SystemIcons"), rail.FontFamily);
                Assert.Equal(iconFont, close.FontFamily);
                Assert.Equal("\uF369", close.Text);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Text", ThemeMode.Dark)]
    [InlineData("Text", ThemeMode.Light)]
    public void RenameDialog_RailIconIsE8ACInSystemIcons(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                var rail = RailIcon(w);
                Assert.Equal("\uE8AC", rail.Text);
                var systemIcons = (FontFamily)w.FindResource("Font.SystemIcons");
                Assert.Equal(systemIcons, rail.FontFamily);
                // Close button unchanged: default IconFont, F369.
                var iconFont = (FontFamily)w.FindResource("IconFont");
                var close = CloseGlyph(w);
                Assert.Equal(iconFont, close.FontFamily);
                Assert.Equal("\uF369", close.Text);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Text", ThemeMode.Dark)]
    [InlineData("Text", ThemeMode.Light)]
    public void TextPrompt_GreyButtonHasS20CornerRadius(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                // Secondary button in DialogWindow uses S20.Btn (CheckS21.xaml) => template border CornerRadius 4.
                // Compare the live template border of the cancel button with the S20 template border of the ok button
                // (both applied: same window, template instantiated).
                var ok = Btn(w, Prefix(kind) + "Ok");
                var cancel = Btn(w, Prefix(kind) + "Cancel");
                var okBd = (Border)All<Border>(ok).First(b => b.Child is ContentPresenter);
                var cancelBd = (Border)All<Border>(cancel).First(b => b.Child is ContentPresenter);
                Assert.Equal(okBd.CornerRadius, cancelBd.CornerRadius);
                Assert.Equal(new CornerRadius(4), cancelBd.CornerRadius);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Text", ThemeMode.Dark, "t1007-text-dark")]
    [InlineData("Text", ThemeMode.Light, "t1007-text-light")]
    public void Renders_RenameDialog_Png(string kind, ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "lang", "en.json"))) root = root.Parent;
            dir = Path.Combine(root!.FullName, "work", "t1007");
        }
        Directory.CreateDirectory(dir);
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            var file = Path.Combine(dir, name + ".png");
            ui.Invoke(() =>
            {
                var root = (FrameworkElement)w.Content;
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var stream = File.Create(file);
                png.Save(stream);
                return 0;
            });
            Assert.True(new FileInfo(file).Length > 1000, file);
        }
    }
}
