// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// T989 (user decision 2026-12-25, approved sheet3.png): unsaved changes and save choice dialogs use the shared DialogFrame look.
// Off-screen, no OS input. System close left Result=null; Win.Close must keep that.
[Collection("Views")]
public class T989DialogFrameTests
{
    private static Window Create(string kind) => kind == "Unsaved"
        ? new UnsavedPromptDialog()
        : new SaveChoiceDialog();

    private static string Prefix(string kind) => kind == "Unsaved" ? "Edt.Dlg.Unsaved." : "Edt.Dlg.SaveChoice.";

    private static string MainId(string kind) => kind == "Unsaved" ? "Apply" : "Ok";

    // T1004: the unsaved dialog has four answers; "Stay" is its cancel button.
    private static string CancelId(string kind) => kind == "Unsaved" ? "Stay" : "Cancel";

    private static string[] Others(string kind) => kind == "Unsaved" ? new[] { "Save", "Discard", "Stay" } : new[] { "Apply", "Cancel" };

    private static bool? ResultOf(Window w) => w is UnsavedPromptDialog u ? u.Result : ((SaveChoiceDialog)w).Result;

    private static int ChoiceOf(Window w) => w is UnsavedPromptDialog u ? u.Choice : ((SaveChoiceDialog)w).Choice;

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static Button Btn(Window w, string id) => Assert.IsAssignableFrom<Button>(FindById(w, id));

    private static (Window W, UiSession Ui) Open(string kind, ThemeMode mode)
    {
        var ui = new UiSession();
        var w = ui.ShowOffscreen(() => Create(kind));
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        return (w, ui);
    }

    [Theory]
    [InlineData("Unsaved", ThemeMode.Dark)]
    [InlineData("Unsaved", ThemeMode.Light)]
    [InlineData("SaveChoice", ThemeMode.Dark)]
    [InlineData("SaveChoice", ThemeMode.Light)]
    public void Dialog_UsesSharedFrame_ContentKeepsSize(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                Assert.Equal(WindowStyle.None, w.WindowStyle);
                Assert.Equal(56, WindowChrome.GetWindowChrome(w)?.CaptionHeight);
                Assert.Equal(ResizeMode.NoResize, w.ResizeMode);
                Assert.NotNull(FindById(w, "Win.Close"));
                var ok = Btn(w, Prefix(kind) + MainId(kind));
                var row = (FrameworkElement)VisualTreeHelper.GetParent(ok);
                var body = (FrameworkElement)VisualTreeHelper.GetParent(row);
                // T1004: the unsaved dialog sizes to its content, whose approved width is 461.
                if (kind == "Unsaved") Assert.True(body.ActualWidth >= 461, "body width " + body.ActualWidth);
                else Assert.Equal(440, w.MinWidth);
                Assert.True(w.ActualWidth >= body.ActualWidth + 36 + 60, "window width " + w.ActualWidth);
                foreach (var b in ((Panel)row).Children.OfType<Button>())
                {
                    var box = b.TransformToAncestor(body).TransformBounds(new Rect(b.RenderSize));
                    Assert.True(box.Left >= -0.5 && box.Right <= body.ActualWidth + 0.5, "clipped button " + box);
                }
                var text = ((Panel)body).Children.OfType<TextBlock>().First();
                Assert.True(text.ActualHeight > 0 && text.ActualWidth <= body.ActualWidth, "prompt " + text.ActualWidth);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Unsaved", ThemeMode.Dark)]
    [InlineData("Unsaved", ThemeMode.Light)]
    [InlineData("SaveChoice", ThemeMode.Dark)]
    [InlineData("SaveChoice", ThemeMode.Light)]
    public void Dialog_ButtonsUseSharedLook(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                var ok = Btn(w, Prefix(kind) + MainId(kind));
                Assert.Same(ok.FindResource("S20.Btn"), ok.Style);
                // T1004: Enter answers only the SaveChoice dialog; the unsaved dialog has no default answer.
                Assert.Equal(kind == "SaveChoice", ok.IsDefault);
                Assert.False(Btn(w, Prefix(kind) + CancelId(kind)).IsDefault);
                Assert.False(ok.Focusable);
                Assert.Equal(kind == "Unsaved" ? 40 : 36, ok.ActualHeight, 1);
                Assert.True(ok.ActualWidth >= 100, "Ok width " + ok.ActualWidth);
                Assert.True(Btn(w, Prefix(kind) + CancelId(kind)).IsCancel);
                var others = Others(kind);
                foreach (var part in others)
                {
                    var b = Btn(w, Prefix(kind) + part);
                    Assert.True(ReferenceEquals(b.Background, w.FindResource("S18.Br.BtnOffFill")), part + " fill");
                    Assert.True(ReferenceEquals(b.Foreground, w.FindResource("S18.Br.FF000000")), part + " ink");
                }
                return 0;
            });
        }
    }

    // T1008 (user decision 2026-12-26, approved overview-1/2.png): rail icon = E74E (Save) in Font.SystemIcons;
    // grey buttons get the S20 corner radius (4) like the secondary button in DialogWindow.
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

    [Theory]
    [InlineData("Unsaved", ThemeMode.Dark)]
    [InlineData("Unsaved", ThemeMode.Light)]
    [InlineData("SaveChoice", ThemeMode.Dark)]
    [InlineData("SaveChoice", ThemeMode.Light)]
    public void Dialog_RailIconIsE74EInSystemIcons(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                var rail = RailIcon(w);
                Assert.Equal("", rail.Text);
                var systemIcons = (FontFamily)w.FindResource("Font.SystemIcons");
                Assert.Equal(systemIcons, rail.FontFamily);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Unsaved", ThemeMode.Dark)]
    [InlineData("Unsaved", ThemeMode.Light)]
    [InlineData("SaveChoice", ThemeMode.Dark)]
    [InlineData("SaveChoice", ThemeMode.Light)]
    public void Dialog_GreyButtonHasS20CornerRadius(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                // Secondary button in DialogWindow uses S20.Btn (CheckS21.xaml) => template border CornerRadius 4.
                var ok = Btn(w, Prefix(kind) + MainId(kind));
                foreach (var part in Others(kind))
                {
                    var b = Btn(w, Prefix(kind) + part);
                    var bd = (Border)All<Border>(b).First(x => x.Child is ContentPresenter);
                    Assert.Equal(new CornerRadius(4), bd.CornerRadius);
                }
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Unsaved")]
    [InlineData("SaveChoice")]
    public void Dialog_CloseButton_EqualsSystemClose(string kind)
    {
        var (w, ui) = Open(kind, ThemeMode.Dark);
        using (ui)
        {
            var closing = 0;
            var closed = false;
            ui.Invoke(() => { w.Closing += (_, _) => closing++; w.Closed += (_, _) => closed = true; return 0; });
            ui.Invoke(() =>
            {
                var close = Btn(w, "Win.Close");
                close.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, close));
                return 0;
            });
            Assert.True(ui.Invoke(() => closed));
            Assert.Equal(1, ui.Invoke(() => closing));
            Assert.Null(ui.Invoke(() => ResultOf(w)));
            Assert.Equal(0, ui.Invoke(() => ChoiceOf(w)));
        }
    }

    [Theory]
    [InlineData("Unsaved", ThemeMode.Dark, "unsaved-dark")]
    [InlineData("Unsaved", ThemeMode.Light, "unsaved-light")]
    [InlineData("SaveChoice", ThemeMode.Dark, "savechoice-dark")]
    [InlineData("SaveChoice", ThemeMode.Light, "savechoice-light")]
    public void Dialog_Renders_FramePng(string kind, ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "lang", "en.json"))) root = root.Parent;
            dir = Path.Combine(root!.FullName, "work", "t989");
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
