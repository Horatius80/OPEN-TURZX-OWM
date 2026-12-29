// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T207 (S41 sec 8.02): canvas scrollbars only while zoom > fit; pan stays inside the edit zone. Off-screen window.
[Collection("Views")]
public class T207EditorScrollTests
{
    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 10, 0, 0, 0, TimeSpan.Zero);
    }

    private static Window Open(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null,
            _ => new EditorDocument(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 800, Height = 480 } }, new FixedClock()),
            () => new EditorDocument(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 800, Height = 480 } }, new FixedClock()),
            new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var w = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        ui.Invoke(() => { w.Width = 1100; w.Height = 700; Idle(w); return true; });
        return w;
    }

    private static void Idle(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static ScrollViewer Scroller(Window w)
    {
        var grid = (DependencyObject)w.FindName("CanvasHostGrid");
        var p = VisualTreeHelper.GetParent(grid);
        while (p is not null && p is not ScrollViewer) p = VisualTreeHelper.GetParent(p);
        return (ScrollViewer)p!;
    }

    [Fact]
    public void FitZoom_HidesScrollbars_ZoomedShowsThem()
    {
        using var ui = new UiSession();
        var w = Open(ui);
        var (fitH, fitV) = ui.Invoke(() =>
        {
            var sv = Scroller(w);
            return (sv.ComputedHorizontalScrollBarVisibility, sv.ComputedVerticalScrollBarVisibility);
        });
        Assert.Equal(Visibility.Collapsed, fitH);
        Assert.Equal(Visibility.Collapsed, fitV);

        var (zH, zV) = ui.Invoke(() =>
        {
            var slider = (Slider)w.FindName("ZoomSlider");
            slider.Value = slider.Maximum;
            Idle(w);
            var sv = Scroller(w);
            return (sv.ComputedHorizontalScrollBarVisibility, sv.ComputedVerticalScrollBarVisibility);
        });
        Assert.True(zH == Visibility.Visible || zV == Visibility.Visible, $"zoom>fit: H={zH} V={zV}");
    }

    [Fact]
    public void Pan_CannotLeaveEditZone()
    {
        using var ui = new UiSession();
        var w = Open(ui);
        var (left, top, imgW, imgH, vw, vh) = ui.Invoke(() =>
        {
            var slider = (Slider)w.FindName("ZoomSlider");
            slider.Value = slider.Maximum;
            Idle(w);
            var input = (CanvasInput)typeof(EditorWindow).GetField("_canvasInput", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
            input.PointerDown(new Point(0, 0), MouseButton.Middle, ModifierKeys.None);
            input.PointerMove(new Point(100000, 100000), ModifierKeys.None);
            typeof(EditorWindow).GetMethod("ApplyView", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            Idle(w);
            var grid = (FrameworkElement)w.FindName("CanvasHostGrid");
            var sv = Scroller(w);
            var vp = (FrameworkElement)w.FindName("Viewport");
            var pos = grid.TransformToAncestor(vp).Transform(new Point(0, 0));
            return (pos.X, pos.Y, grid.ActualWidth, grid.ActualHeight, vp.ActualWidth, vp.ActualHeight);
        });
        // the image never leaves the viewport on the pan side: its top-left stays within [min(0,vw-w), max(0,vw-w)]
        Assert.InRange(left, Math.Min(0, vw - imgW) - 0.5, Math.Max(0, vw - imgW) + 0.5);
        Assert.InRange(top, Math.Min(0, vh - imgH) - 0.5, Math.Max(0, vh - imgH) + 0.5);
    }
}
