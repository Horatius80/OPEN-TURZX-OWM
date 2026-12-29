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

// T987 (user decision 2026-12-25, approved sheet3.png): image and video adjust dialogs use the shared DialogFrame look.
// Off-screen, no OS input. System close left Result=null; Win.Close must keep that.
[Collection("Views")]
public class T987AdjustFrameTests
{
    private static BitmapSource Source()
    {
        const int W = 640, H = 160;
        var px = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                px[i] = (byte)(x * 255 / W); px[i + 1] = (byte)(y * 255 / H); px[i + 2] = 120; px[i + 3] = 255;
            }
        var bmp = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgra32, null, px, W * 4);
        bmp.Freeze();
        return bmp;
    }

    private static Window Create(string kind) => kind == "Img"
        ? new ImgAdjustDialog(Source(), 1920, 480)
        : new VideoAdjustDialog(Source(), 1920, 480);

    private static string Prefix(string kind) => kind == "Img" ? "Edt.Dlg.ImgAdjust." : "Edt.Dlg.VideoAdjust.";

    private static bool? ResultOf(Window w) => w is ImgAdjustDialog i ? i.Result : ((VideoAdjustDialog)w).Result;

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
    [InlineData("Img", ThemeMode.Dark)]
    [InlineData("Img", ThemeMode.Light)]
    [InlineData("Video", ThemeMode.Dark)]
    [InlineData("Video", ThemeMode.Light)]
    public void Adjust_UsesSharedFrame_ContentKeepsSize(string kind, ThemeMode mode)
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
                var zoom = (FrameworkElement)FindById(w, Prefix(kind) + "Zoom")!;
                Assert.Equal(200, zoom.ActualWidth, 1);
                var body = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(zoom));
                // 960x240 preview + 1 px border + 18 px margins: nothing clipped, window grows by rail and border only.
                Assert.True(body.ActualWidth >= 962, "content width " + body.ActualWidth);
                Assert.True(w.ActualWidth >= body.ActualWidth + 36 + 60, "window width " + w.ActualWidth);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Img", ThemeMode.Dark)]
    [InlineData("Img", ThemeMode.Light)]
    [InlineData("Video", ThemeMode.Dark)]
    [InlineData("Video", ThemeMode.Light)]
    public void Adjust_ButtonsUseSharedLook(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                var ok = Btn(w, Prefix(kind) + "Apply");
                Assert.Same(ok.FindResource("S20.Btn"), ok.Style);
                Assert.True(ok.IsDefault);
                Assert.False(ok.Focusable);
                Assert.Equal(36, ok.ActualHeight, 1);
                Assert.True(ok.ActualWidth >= 100, "Apply width " + ok.ActualWidth);
                Assert.True(Btn(w, Prefix(kind) + "Cancel").IsCancel);
                foreach (var part in new[] { "Fill", "Stretch", "Cancel", "RotL", "RotR", "ZoomOut", "ZoomIn" })
                {
                    var b = Btn(w, Prefix(kind) + part);
                    Assert.True(ReferenceEquals(b.Background, w.FindResource("S18.Br.BtnOffFill")), part + " fill");
                    Assert.True(ReferenceEquals(b.Foreground, w.FindResource("S18.Br.FF000000")), part + " ink");
                }
                // DlgButton MinWidth=100 wins over Width=32 (pre-existing); the restyle must not change it.
                Assert.Equal(100, Btn(w, Prefix(kind) + "RotL").ActualWidth, 1);
                Assert.Equal(32, Btn(w, Prefix(kind) + "RotL").ActualHeight, 1);
                Assert.Equal(36, Btn(w, Prefix(kind) + "Fill").ActualHeight, 1);
                return 0;
            });
        }
    }

    [Theory]
    [InlineData("Img")]
    [InlineData("Video")]
    public void Adjust_CloseButton_EqualsSystemClose(string kind)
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
        }
    }

    // T1013 (user decision 2026-12-26, approved overview-1/2.png): Video rail icon = E714 in Font.SystemIcons; Img stays E71F in IconFont.
    [Theory]
    [InlineData("Video", ThemeMode.Dark)]
    [InlineData("Video", ThemeMode.Light)]
    public void T1013_VideoAdjust_RailIconIsE714InSystemIcons(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                var rail = RailIcon(w);
                Assert.Equal("\uE714", rail.Text);
                var systemIcons = (FontFamily)w.FindResource("Font.SystemIcons");
                Assert.Equal(systemIcons, rail.FontFamily);
                return 0;
            });
        }
    }

    // T1014 (user decision 2026-12-26, approved overview-1/2.png): Img rail icon = image edit F494 in IconFont.
    [Theory]
    [InlineData("Img", ThemeMode.Dark)]
    [InlineData("Img", ThemeMode.Light)]
    public void T1014_ImgAdjust_RailIconIsF494InIconFont(string kind, ThemeMode mode)
    {
        var (w, ui) = Open(kind, mode);
        using (ui)
        {
            ui.Invoke(() =>
            {
                var rail = RailIcon(w);
                Assert.Equal("\uF494", rail.Text);
                var iconFont = (FontFamily)w.FindResource("IconFont");
                Assert.Equal(iconFont, rail.FontFamily);
                return 0;
            });
        }
    }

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
    [InlineData("Img", ThemeMode.Dark, "img-dark")]
    [InlineData("Img", ThemeMode.Light, "img-light")]
    [InlineData("Video", ThemeMode.Dark, "video-dark")]
    [InlineData("Video", ThemeMode.Light, "video-light")]
    public void Adjust_Renders_FramePng(string kind, ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "lang", "en.json"))) root = root.Parent;
            dir = Path.Combine(root!.FullName, "work", "t987");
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
