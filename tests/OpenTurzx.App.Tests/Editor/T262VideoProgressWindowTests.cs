// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

[Collection("Views")]
public class T262VideoProgressWindowTests
{
    [Fact]
    public void SetPercent_updates_bar_and_text()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var w = new VideoProgressWindow();
            UiSession.PlaceOffscreen(w);
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            w.Show();
            try
            {
                w.SetPercent(42.5);
                Settle(w);
                var bar = (ProgressBar)w.FindName("ProgressBar");
                var text = (TextBlock)w.FindName("PercentText");
                Assert.NotNull(bar);
                Assert.NotNull(text);
                Assert.Equal(42.5, bar.Value, 1);
                Assert.Contains("42", text.Text);
            }
            finally { w.Close(); }
            return true;
        });
    }

    // T609: real en.json "edt.video.progress.text" = "{percent} %" (named placeholder).
    // Passing the value as a string.Format arg makes T() run string.Format -> FormatException.
    // Fix must use a no-args T() lookup + {percent} replacement, never string.Format.
    [Fact]
    public void SetPercent_42_does_not_throw_and_shows_percent()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var w = new VideoProgressWindow();
            UiSession.PlaceOffscreen(w);
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            w.Show();
            try
            {
                w.SetPercent(42);
                Settle(w);
                var text = (TextBlock)w.FindName("PercentText");
                Assert.NotNull(text);
                Assert.Contains("42", text.Text);
                Assert.Contains("%", text.Text);
            }
            finally { w.Close(); }
            return true;
        });
    }

    [Fact]
    public void SetPercent_clamps_to_0_100()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var w = new VideoProgressWindow();
            UiSession.PlaceOffscreen(w);
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            w.Show();
            try
            {
                w.SetPercent(-5);
                var bar = (ProgressBar)w.FindName("ProgressBar");
                Assert.Equal(0, bar.Value);
                w.SetPercent(150);
                Assert.Equal(100, bar.Value);
            }
            finally { w.Close(); }
            return true;
        });
    }

    [Fact]
    public void Cancel_button_raises_CancelRequested()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var w = new VideoProgressWindow();
            UiSession.PlaceOffscreen(w);
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            w.Show();
            try
            {
                bool raised = false;
                w.CancelRequested += (_, _) => raised = true;
                var cancelBtn = (Button)w.FindName("CancelButton");
                Assert.NotNull(cancelBtn);
                // Trigger click via RoutedEventArgs (standard test pattern)
                cancelBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.True(raised, "CancelRequested event was not raised");
            }
            finally { w.Close(); }
            return true;
        });
    }

    [Fact]
    public void Screenshot_dark_and_light()
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            // On-demand screenshot: skip if env var not set (not a failure)
            return;
        }
        Directory.CreateDirectory(dir!);

        using var ui = new UiSession();
        foreach (var (mode, modeName) in new[] { (ThemeMode.Dark, "dark"), (ThemeMode.Light, "light") })
        {
            var file = Path.Combine(dir!, $"t262-video-progress-{modeName}.png");
            ui.Invoke(() =>
            {
                var w = new VideoProgressWindow();
                w.Left = StudioTestHost.OffscreenCoord;
                w.Top = StudioTestHost.OffscreenCoord;
                ThemeManager.Apply(mode, w.Resources);
                w.SetPercent(66.6);
                w.Show();
                try
                {
                    Settle(w);
                    Assert.True(w.ActualWidth > 0 && w.ActualHeight > 0,
                        $"Zero-size window ({w.ActualWidth}x{w.ActualHeight})");
                    var rtb = new RenderTargetBitmap(
                        (int)w.ActualWidth, (int)w.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    rtb.Render(w);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(rtb));
                    using var fs = File.Create(file);
                    encoder.Save(fs);
                }
                finally { w.Close(); }
                return true;
            });
            Assert.True(File.Exists(file) && new FileInfo(file).Length > 0, $"{file} not written");
        }
    }

    // T986 (user decision 2026-12-25): VideoProgressWindow uses the shared DialogFrame look.
    // Off-screen, no OS input. Win.Close must equal the old system close (no Closing handlers -> Close()).
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T986_VideoProgress_UsesSharedFrame_NoSystemTitleBar(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new VideoProgressWindow());
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        var s = ui.Invoke(() =>
        {
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(w);
            return (
                WindowStyle: w.WindowStyle,
                CaptionHeight: chrome?.CaptionHeight ?? -1,
                HasClose: FindById(w, "Win.Close") is not null,
                Width: w.Width,
                CancelPresent: FindById(w, "VidProg.Cancel") is not null);
        });
        Assert.Equal(WindowStyle.None, s.WindowStyle);
        Assert.Equal(56, s.CaptionHeight);
        Assert.True(s.HasClose);
        // user decision 2026-12-25 (T986): DialogFrame adds 60 width / 60 height
        Assert.Equal(480, s.Width, 1);
        Assert.True(s.CancelPresent, "CancelButton must stay inside the frame.");
        ui.Invoke(() => { ((VideoProgressWindow)w).SetPercent(66.6); SavePng(w, $"video-progress-{mode}.png"); return 0; });
    }

    // T1013 (user decision 2026-12-26, approved overview-1/2.png): rail icon = E714 (Video) in Font.SystemIcons.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T1013_VideoProgress_RailIconIsE714InSystemIcons(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new VideoProgressWindow());
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        var s = ui.Invoke(() =>
        {
            var rail = RailIcon(w);
            var systemIcons = (FontFamily)w.FindResource("Font.SystemIcons");
            return (Text: rail.Text, Same: rail.FontFamily.Equals(systemIcons));
        });
        Assert.Equal("\uE714", s.Text);
        Assert.True(s.Same, "Rail icon must use Font.SystemIcons.");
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
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var hit in All<T>(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return hit;
        }
    }

    [Fact]
    public void T986_VideoProgress_CloseButton_ClosesWindow_OldSystemCloseSemantics()
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new VideoProgressWindow());
        var dlg = (VideoProgressWindow)w;
        var closed = false;
        var cancelRaised = false;
        ui.Invoke(() => { dlg.Closed += (_, _) => closed = true; return 0; });
        ui.Invoke(() => { dlg.CancelRequested += (_, _) => cancelRaised = true; return 0; });
        ui.Invoke(() =>
        {
            var close = (Button)FindById(w, "Win.Close")!;
            close.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, close));
            return 0;
        });
        Assert.True(ui.Invoke(() => closed));
        // Old system close did NOT raise CancelRequested (only Cancel_Click does).
        Assert.False(ui.Invoke(() => cancelRaised));
    }

    // T986 VISUAL: off-screen render of the framed window content (dark + light).
    private static void SavePng(Window w, string fileName)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src"))) root = root.Parent;
            dir = Path.Combine(root!.FullName, "work", "t986");
        }
        Directory.CreateDirectory(dir);
        w.UpdateLayout();
        var content = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(dir, fileName));
        encoder.Save(stream);
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindById(System.Windows.Media.VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static void Settle(Window w)
    {
        w.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T958_VideoProgress_AnimatesIncrease_DropsOnDecreaseAnd100(bool on)
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            System.Text.Json.Nodes.JsonNode? flag = System.Text.Json.Nodes.JsonValue.Create(on);
            OpenTurzx.App.Motion.UiMotion.Attach(() => flag);
            var w = new VideoProgressWindow();
            UiSession.PlaceOffscreen(w);
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            w.Show();
            try
            {
                var bar = (ProgressBar)w.FindName("ProgressBar");
                w.SetPercent(40);
                Assert.Equal(on, bar.HasAnimatedProperties);
                if (on)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    while (bar.HasAnimatedProperties && clock.ElapsedMilliseconds < 2000)
                    {
                        var frame = new DispatcherFrame();
                        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
                        timer.Start();
                        Dispatcher.PushFrame(frame);
                    }
                }
                Assert.False(bar.HasAnimatedProperties);
                Assert.Equal(40, bar.Value);

                // Unchanged target starts no new run
                w.SetPercent(40);
                Assert.False(bar.HasAnimatedProperties);

                // Decrease sets at once with no clock
                w.SetPercent(20);
                Assert.False(bar.HasAnimatedProperties);
                Assert.Equal(20, bar.Value);

                // 100 % sets at once and drops any running clock
                w.SetPercent(60);
                w.SetPercent(100);
                Assert.False(bar.HasAnimatedProperties);
                Assert.Equal(100, bar.Value);
            }
            finally
            {
                flag = null;
                OpenTurzx.App.Motion.UiMotion.Attach(() => flag);
                w.Close();
            }
            return true;
        });
    }
}
