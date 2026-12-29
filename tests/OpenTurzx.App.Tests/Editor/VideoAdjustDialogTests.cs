// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.Video;
using Xunit;
using Brushes = System.Windows.Media.Brushes;
using Image = System.Windows.Controls.Image;

namespace OpenTurzx.App.Tests.Editor;

// T616 (A-134 slice b). Runtime lookup only, so the file compiles before the product code exists.
// UIA Invoke only, off-screen, no ShowDialog, no input emulation.
[Collection("Views")]
public class VideoAdjustDialogTests
{
    private const string DialogType = "OpenTurzx.App.Editor.Dialogs.VideoAdjustDialog";
    private const string Id = "Edt.Dlg.VideoAdjust";

    private static BitmapSource Solid(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i + 2] = 255; px[i + 3] = 255; }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        bmp.Freeze();
        return bmp;
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(child, id) is { } hit) return hit;
        return null;
    }

    private static T Get<T>(Window w, string part) where T : FrameworkElement
        => Assert.IsAssignableFrom<T>(Find(w, Id + "." + part));

    private static void Click(Window w, string part)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(Get<Button>(w, part));
        Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke)).Invoke();
    }

    private static void MoveTo(Window w, int x, int y)
        => w.GetType().GetMethod("MoveTo", new[] { typeof(int), typeof(int) })!.Invoke(w, new object[] { x, y });

    private static bool? ResultOf(Window w) => (bool?)w.GetType().GetProperty("Result")!.GetValue(w);
    private static VideoTransform? TransformOf(Window w) => (VideoTransform?)w.GetType().GetProperty("Transform")!.GetValue(w);
    private static bool BlankShown(Window w) => Get<TextBlock>(w, "Blank").Visibility == Visibility.Visible;

    private static void With(int srcW, int srcH, int tw, int th, Action<Window> body)
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var t = typeof(BgColorDialog).Assembly.GetType(DialogType);
            Assert.True(t is not null, "VideoAdjustDialog type missing");
            var w = (Window)Activator.CreateInstance(t!, Solid(srcW, srcH), tw, th)!;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.ShowActivated = false;
            w.Left = StudioTestHost.OffscreenCoord;
            w.Top = StudioTestHost.OffscreenCoord;
            w.Show();
            try
            {
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                body(w);
                return true;
            }
            finally { w.Close(); }
        });
    }

    private static void Applied(Window w, int quarters, Rectangle? placement)
    {
        Click(w, "Apply");
        Assert.True(ResultOf(w));
        Assert.Equal(new VideoTransform(quarters, placement), TransformOf(w));
    }

    private static void Refused(Window w)
    {
        Click(w, "Apply");
        Assert.Null(ResultOf(w));
        Assert.Null(TransformOf(w));
        Assert.True(BlankShown(w));
        Assert.True(w.IsVisible);
    }

    [Theory]
    [InlineData(40, 40, 100, 50, 0, 100, 100)]
    [InlineData(80, 40, 100, 50, 0, 0, 0)]
    [InlineData(40, 80, 100, 50, 3, 0, 0)]
    [InlineData(1920, 1080, 480, 1920, 3, 1080, 1920)]
    [InlineData(1, 1, 100, 50, 0, 100, 100)]
    [InlineData(4000, 3000, 100, 50, 0, 100, 75)]
    [InlineData(40, 80, 100, 100, 0, 100, 200)]
    public void Apply_without_edits_returns_cover_fit(int sw, int sh, int tw, int th, int q, int w, int h)
        => With(sw, sh, tw, th, d => Applied(d, q, w == 0 ? null : new Rectangle(0, 0, w, h)));

    [Fact]
    public void Fill_centres_the_cover_rect()
    {
        With(40, 40, 100, 50, d => { MoveTo(d, 0, -10); Click(d, "Fill"); Applied(d, 0, new Rectangle(0, -25, 100, 100)); });
        With(1920, 1080, 480, 1920, d => { Click(d, "Fill"); Applied(d, 3, new Rectangle(-300, 0, 1080, 1920)); });
    }

    [Fact]
    public void Stretch_returns_null_placement()
        => With(40, 40, 100, 50, d => { Click(d, "Stretch"); Applied(d, 0, null); });

    [Fact]
    public void Zoom_in_grows_and_zoom_out_below_cover_is_refused()
    {
        With(40, 40, 100, 50, d => { Click(d, "ZoomIn"); Applied(d, 0, new Rectangle(0, 0, 102, 102)); });
        With(40, 40, 100, 50, d =>
        {
            Assert.False(BlankShown(d));
            Click(d, "ZoomOut"); Refused(d);
            Click(d, "ZoomIn"); Assert.False(BlankShown(d));
            Applied(d, 0, new Rectangle(0, 0, 100, 100));
        });
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4000, 3000)]
    public void Zoom_slider_limits_do_not_throw(int sw, int sh)
        => With(sw, sh, 100, 50, d =>
        {
            var zoom = Get<Slider>(d, "Zoom");
            Assert.Equal((0d, 112d, 56d), (zoom.Minimum, zoom.Maximum, zoom.Value));
            zoom.Value = 0; Refused(d);
            zoom.Value = 56;
            zoom.Value = 112;   // over the 3x limit: ignored, last valid size stays
            Click(d, "Apply");
            Assert.True(ResultOf(d));
            Assert.True(TransformOf(d)!.Covers(100, 50));
        });

    [Fact]
    public void Move_leaving_a_gap_is_refused_until_moved_back()
        => With(40, 40, 100, 50, d =>
        {
            MoveTo(d, -10, 0); Refused(d);
            MoveTo(d, 0, -10); Assert.False(BlankShown(d));
            Applied(d, 0, new Rectangle(0, -10, 100, 100));
        });

    [Fact]
    public void Preview_background_is_white()
        => With(40, 40, 100, 50, d =>
        {
            MoveTo(d, -10, 0);
            var img = Get<Image>(d, "Preview");
            var px = new byte[4];
            ((BitmapSource)img.Source).CopyPixels(new Int32Rect(95, 2, 1, 1), px, 4, 0);
            Assert.Equal(new byte[] { 255, 255, 255, 255 }, px);
            Assert.Same(Brushes.White, Assert.IsType<Border>(img.Parent).Background);
        });

    [Fact]
    public void Rotate_recomputes_fit_and_four_turns_are_identity()
    {
        With(80, 40, 100, 50, d => { Click(d, "RotR"); Applied(d, 1, new Rectangle(0, 0, 100, 200)); });
        With(80, 40, 100, 50, d => { MoveTo(d, -5, -5); Click(d, "RotL"); Applied(d, 3, new Rectangle(0, 0, 100, 200)); });
        With(40, 40, 100, 50, d =>
        {
            MoveTo(d, 0, -10);
            for (int i = 0; i < 4; i++) Click(d, "RotR");
            Applied(d, 0, new Rectangle(0, 0, 100, 100));
        });
    }

    [Fact]
    public void Cancel_returns_no_transform()
        => With(40, 40, 100, 50, d =>
        {
            Click(d, "Cancel");
            Assert.False(ResultOf(d));
            Assert.Null(TransformOf(d));
        });

    [Fact]
    public void Close_without_choice_returns_null()
        => With(40, 40, 100, 50, d =>
        {
            d.Close();
            Assert.Null(ResultOf(d));
            Assert.Null(TransformOf(d));
        });

    [Fact]
    public void Ids_and_buttons_are_present()
        => With(40, 40, 100, 50, d =>
        {
            Assert.Equal(Id, AutomationProperties.GetAutomationId(d));
            foreach (var part in new[] { "RotL", "RotR", "ZoomOut", "ZoomIn", "Fill", "Stretch", "Apply", "Cancel" })
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(Get<Button>(d, part))));
            Get<Slider>(d, "Zoom");
            Get<Image>(d, "Preview");
            Assert.False(string.IsNullOrEmpty(Get<TextBlock>(d, "Blank").Text));
        });
}
