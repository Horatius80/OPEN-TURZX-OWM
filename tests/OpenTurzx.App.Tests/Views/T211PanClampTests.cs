// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T211: CanvasInput.ViewOffset is clamped to the edit zone (no sticky overshoot); below-fit zoom keeps scrollbars Disabled.
[Collection("Views")]
public class T211PanClampTests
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

    private static CanvasInput Input(Window w) =>
        (CanvasInput)typeof(EditorWindow).GetField("_canvasInput", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;

    private static void ApplyView(Window w) =>
        typeof(EditorWindow).GetMethod("ApplyView", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);

    [Fact]
    public void OvershootDrag_ThenReverse_MovesImmediately()
    {
        using var ui = new UiSession();
        var w = Open(ui);
        var (after, back, zoom, dx, dy) = ui.Invoke(() =>
        {
            ((Slider)w.FindName("ZoomSlider")).Value = ((Slider)w.FindName("ZoomSlider")).Maximum;
            Idle(w);
            ApplyView(w);
            var input = Input(w);
            input.PointerDown(new Point(0, 0), MouseButton.Middle, ModifierKeys.None);
            input.PointerMove(new Point(10000, 10000), ModifierKeys.None);
            var a = input.ViewOffset;
            input.PointerMove(new Point(10000 - 50, 10000 - 50), ModifierKeys.None);
            var vp = (FrameworkElement)w.FindName("Viewport");
            var g = (FrameworkElement)w.FindName("CanvasHostGrid");
            return (a, input.ViewOffset, input.Zoom, vp.ActualWidth - g.ActualWidth, vp.ActualHeight - g.ActualHeight);
        });
        Assert.InRange(after.X, Math.Min(0, dx) - 0.5, Math.Max(0, dx) + 0.5);
        Assert.InRange(after.Y, Math.Min(0, dy) - 0.5, Math.Max(0, dy) + 0.5);
        Assert.Equal(50 * zoom, after.X - back.X, 3);
        Assert.Equal(50 * zoom, after.Y - back.Y, 3);
    }

    [Fact]
    public void ZoomBelowFit_ScrollbarsDisabled()
    {
        using var ui = new UiSession();
        var w = Open(ui);
        var (h, v) = ui.Invoke(() =>
        {
            var slider = (Slider)w.FindName("ZoomSlider");
            slider.Value = slider.Minimum;
            Idle(w);
            var sv = (ScrollViewer)w.FindName("CanvasScroll");
            return (sv.HorizontalScrollBarVisibility, sv.VerticalScrollBarVisibility);
        });
        Assert.Equal(ScrollBarVisibility.Disabled, h);
        Assert.Equal(ScrollBarVisibility.Disabled, v);
    }
}
