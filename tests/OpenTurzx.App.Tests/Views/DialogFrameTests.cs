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
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T981: shared dialog frame (no system title bar, rail, header, close). Off-screen, no OS input.
[Collection("Views")]
public class DialogFrameTests
{
    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (Directory.GetFiles(d.FullName, "*.sln").Length > 0) return d.FullName;
        }

        throw new FileNotFoundException("solution file (.sln) not found");
    }

    private static LocalizationService Loc() => new(new LocalizationOptions
    {
        ShippedDir = Path.Combine(RepoRoot(), "lang"),
        UserDir = Path.Combine(Path.GetTempPath(), "t981-" + Guid.NewGuid().ToString("N")),
        Setting = "en",
    });

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var hit in All<T>(VisualTreeHelper.GetChild(root, i))) yield return hit;
        }
    }

    private static Button Btn(Window w, string id) => All<Button>(w).Single(b => AutomationProperties.GetAutomationId(b) == id);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

    [Theory]
    [InlineData(ResizeMode.CanResize, 6)]
    [InlineData(ResizeMode.NoResize, 0)]
    public void Apply_SetsChrome_EdgeResizeFollowsResizeMode(ResizeMode mode, double border)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() =>
        {
            var win = new Window { ResizeMode = mode, Width = 300, Height = 200 };
            DialogFrame.Apply(win, "\uF86A");
            return win;
        });
        var s = ui.Invoke(() => (w.WindowStyle, Chrome: WindowChrome.GetWindowChrome(w)));
        Assert.Equal(WindowStyle.None, s.WindowStyle);
        Assert.Equal(new Thickness(border), ui.Invoke(() => s.Chrome.ResizeBorderThickness));
        Assert.Equal(56, ui.Invoke(() => s.Chrome.CaptionHeight));
    }

    [Fact]
    public void Apply_GrowsOnlySetSizes_AndTitleIsLive()
    {
        using var ui = new UiSession();
        var content = ui.Invoke(() => new Border());
        var w = ui.ShowOffscreen(() =>
        {
            var win = new Window { Title = "First", Width = 300, Height = 200, MinWidth = 100, MinHeight = 50, Content = content };
            DialogFrame.Apply(win, "\uF86A");
            return win;
        });
        Assert.Equal((360d, 260d, 160d, 110d), ui.Invoke(() => (w.Width, w.Height, w.MinWidth, w.MinHeight)));
        ui.Invoke(() => { w.Title = "Second title"; w.UpdateLayout(); return true; });
        Assert.True(ui.Invoke(() => All<TextBlock>(w).Any(t => t.Text == "Second title")));
        Assert.Equal((300d, 200d), ui.Invoke(() => (content.ActualWidth, content.ActualHeight)));
        var unset = ui.Invoke(() =>
        {
            var win = new Window { SizeToContent = SizeToContent.WidthAndHeight };
            DialogFrame.Apply(win, "\uF86A");
            return (win.Width, win.Height, win.MinWidth, win.MinHeight);
        });
        Assert.Equal((double.NaN, double.NaN, 0d, 0d), unset);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Close_UsesOnClose_OtherwiseClosesWindow(bool withCallback)
    {
        using var ui = new UiSession();
        var called = 0;
        var closed = false;
        var w = ui.ShowOffscreen(() =>
        {
            var win = new Window();
            DialogFrame.Apply(win, "\uF86A", withCallback ? () => called++ : null);
            win.Closed += (_, _) => closed = true;
            return win;
        });
        ui.Invoke(() => { Click(Btn(w, "Win.Close")); return true; });
        Assert.Equal(withCallback ? 1 : 0, called);
        Assert.Equal(!withCallback, closed);
    }

    [Theory]
    [InlineData("Dlg.Confirm", DialogButton.Cancel)]
    [InlineData("Dlg.Error", DialogButton.Ok)]
    public void DialogWindow_CloseGivesCancelResult(string id, DialogButton expected)
    {
        using var ui = new UiSession();
        var w = (DialogWindow)ui.ShowOffscreen(() => DialogWindow.Create(new ConfirmRequest(id, "common.close.btn", "dlg.btn.ok", DialogButton.Ok), Loc()));
        var s = ui.Invoke(() =>
        {
            var close = Btn(w, "Win.Close");
            var state = (Name: AutomationProperties.GetName(close), close.Focusable, w.MinWidth, w.MaxWidth, w.MaxHeight);
            Click(close);
            return state;
        });
        Assert.Equal((Loc().Get("common.close.btn"), false, 440d, 600d, 480d), s);
        Assert.Equal(expected, ui.Invoke(() => w.Result));
    }

    // UIA Invoke is posted at Input priority: wait for idle before reading the result.
    [Fact]
    public void Notice_PeerInvoke_AfterIdle_ResultOk()
    {
        using var ui = new UiSession();
        var w = (DialogWindow)ui.ShowOffscreen(() => DialogWindow.CreateNotice("t", "m", Loc(), ThemeMode.Light));
        ui.Invoke(() =>
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(Btn(w, "Dlg.Notice.Ok"));
            ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
            return true;
        });
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); return true; });
        Assert.Equal(DialogButton.Ok, ui.Invoke(() => w.Result));
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void CrashPath_NoAppResources_OpensWithFrameAndSecondaryButtonLook(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => DialogWindow.CreateError("OpenTURZX", "boom", Loc(), mode));
        var s = ui.Invoke(() =>
        {
            var copy = Btn(w, "Dlg.Error.Copy");
            return (w.WindowStyle, Close: Btn(w, "Win.Close") is not null,
                Fill: ReferenceEquals(copy.Background, w.FindResource("S18.Br.BtnOffFill")),
                Ink: ReferenceEquals(copy.Foreground, w.FindResource("S18.Br.FF000000")));
        });
        Assert.Equal((WindowStyle.None, true, true, true), s);
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void Renders_ConfirmAndError_Png(ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(RepoRoot(), "work", "t981");
        Directory.CreateDirectory(dir);
        foreach (var kind in new[] { "confirm", "error" })
        {
            using var ui = new UiSession();
            var w = ui.ShowOffscreen(() => kind == "confirm"
                ? DialogWindow.CreateConfirm("Delete theme", "Do you really want to delete this theme? This cannot be undone.", Loc(), mode)
                : DialogWindow.CreateError("OpenTURZX", "An unexpected error occurred. Details were written to the log file.", Loc(), mode));
            var file = Path.Combine(dir, $"dialog-{kind}-{name}.png");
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
                return true;
            });
            Assert.True(new FileInfo(file).Length > 1000, file);
        }
    }
}
