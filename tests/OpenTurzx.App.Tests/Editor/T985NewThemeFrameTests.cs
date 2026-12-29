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

// T985 (user decision 2026-12-25, approved sheet3.png): NewThemeDialog uses the shared DialogFrame look.
// Off-screen, no OS input. System close left Result=null; Win.Close must keep that.
[Collection("Views")]
public class T985NewThemeFrameTests
{
    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return d.FullName;
        throw new FileNotFoundException("lang/en.json not found");
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static (Window W, UiSession Ui) Open(ThemeMode mode)
    {
        var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new NewThemeDialog(new string[0]));
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        return (w, ui);
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void NewTheme_UsesSharedFrame_NoSystemTitleBar(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var s = ui.Invoke(() =>
            {
                var chrome = WindowChrome.GetWindowChrome(w);
                return (
                    WindowStyle: w.WindowStyle,
                    CaptionHeight: chrome?.CaptionHeight ?? -1,
                    HasClose: FindById(w, "Win.Close") is not null,
                    Width: w.Width,
                    NameBoxPresent: FindById(w, "Edt.Dlg.NewTheme.Name") is not null);
            });
            Assert.Equal(WindowStyle.None, s.WindowStyle);
            Assert.Equal(56, s.CaptionHeight);
            Assert.True(s.HasClose);
            // user decision 2026-12-25: DialogFrame adds rail (58+2) and header (56+2+2) to the old 440 width.
            Assert.Equal(500, s.Width, 1);
            Assert.True(s.NameBoxPresent, "Original content must stay inside the frame.");
        }
    }

    // T1012 (user decision 2026-12-26, approved overview-1/2.png): rail icon = E8A5 in Font.SystemIcons.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void NewTheme_RailIconIsE8A5InSystemIcons(ThemeMode mode)
    {
        var (w, session) = Open(mode);
        using var ui = session;
        var s = ui.Invoke(() =>
        {
            var rail = RailIcon(w)!;
            return (rail.Text, Same: rail.FontFamily.Equals((FontFamily)w.FindResource("Font.SystemIcons")));
        });
        Assert.Equal("\uE8A5", s.Text);
        Assert.True(s.Same, "Rail icon must use Font.SystemIcons.");
    }

    private static TextBlock? RailIcon(DependencyObject root)
    {
        if (root is TextBlock { FontSize: 26 } tb && AutomationProperties.GetName(tb) == string.Empty) return tb;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (RailIcon(VisualTreeHelper.GetChild(root, i)) is { } hit) return hit;
        return null;
    }

    [Fact]
    public void NewTheme_CloseButton_ClosesWindow_ResultStaysNull()
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new NewThemeDialog(new string[0]));
        var dlg = (NewThemeDialog)w;
        var closed = false;
        ui.Invoke(() => { dlg.Closed += (_, _) => closed = true; return 0; });
        ui.Invoke(() =>
        {
            var close = (Button)FindById(w, "Win.Close")!;
            close.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, close));
            return 0;
        });
        Assert.True(ui.Invoke(() => closed));
        Assert.Null(ui.Invoke(() => dlg.Result));
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void NewTheme_ButtonsUseSharedLook(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var s = ui.Invoke(() =>
            {
                static bool Res(FrameworkElement e, string key) => ReferenceEquals(e.Style, e.FindResource(key));
                var ok = (Button)w.FindName("OkBtn")!;
                var cancel = (Button)w.FindName("CancelBtn")!;
                return (
                    OkStyle: Res(ok, "S20.Btn"),
                    CancelFill: ReferenceEquals(cancel.Background, w.FindResource("S18.Br.BtnOffFill")),
                    CancelInk: ReferenceEquals(cancel.Foreground, w.FindResource("S18.Br.FF000000")),
                    OkDefault: ok.IsDefault,
                    CancelCancel: cancel.IsCancel);
            });
            Assert.True(s.OkStyle, "OkBtn must use style S20.Btn.");
            Assert.True(s.CancelFill, "CancelBtn must use S18.Br.BtnOffFill.");
            Assert.True(s.CancelInk, "CancelBtn ink must be S18.Br.FF000000.");
            Assert.True(s.OkDefault, "OkBtn stays IsDefault.");
            Assert.True(s.CancelCancel, "CancelBtn stays IsCancel.");
        }
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void NewTheme_Renders_FramePng(ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(RepoRoot(), "work", "t985");
        Directory.CreateDirectory(dir);
        var (w, ui) = Open(mode);
        using (ui)
        {
            var file = Path.Combine(dir, $"newtheme-{name}.png");
            ui.Invoke(() =>
            {
                w.UpdateLayout();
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

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void NewTheme_CancelAndOkHaveSameCornerRadius(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var s = ui.Invoke(() =>
            {
                var ok = (Button)w.FindName("OkBtn")!;
                var cancel = (Button)w.FindName("CancelBtn")!;
                ok.ApplyTemplate();
                cancel.ApplyTemplate();
                
                var okBorder = ok.Template!.FindName("Bd", ok) as FrameworkElement;
                var cancelBorder = cancel.Template!.FindName("Bd", cancel) as FrameworkElement;
                
                var okCornerRadius = okBorder is FrameworkElement okFe ? (CornerRadius)okFe.GetValue(Border.CornerRadiusProperty) : new CornerRadius(-1);
                var cancelCornerRadius = cancelBorder is FrameworkElement cancelFe ? (CornerRadius)cancelFe.GetValue(Border.CornerRadiusProperty) : new CornerRadius(-1);
                
                return (
                    OkCornerRadius: okCornerRadius,
                    CancelCornerRadius: cancelCornerRadius,
                    OkHeight: ok.ActualHeight,
                    CancelHeight: cancel.ActualHeight,
                    OkWidth: ok.ActualWidth,
                    CancelWidth: cancel.ActualWidth,
                    SameStyle: ReferenceEquals(ok.Style, cancel.Style),
                    CancelMargin: cancel.Margin);
            });
            
            Assert.True(s.OkCornerRadius == s.CancelCornerRadius, "Cancel and OK must have identical corner radius");
            Assert.True(s.SameStyle, "Cancel and OK must use the same Style");
            Assert.Equal(new Thickness(8, 0, 0, 0), s.CancelMargin);
            Assert.Equal(36d, s.OkHeight);
            Assert.Equal(36d, s.CancelHeight);
            Assert.Equal(84d, s.OkWidth);
            Assert.Equal(84d, s.CancelWidth);
        }
    }
}
