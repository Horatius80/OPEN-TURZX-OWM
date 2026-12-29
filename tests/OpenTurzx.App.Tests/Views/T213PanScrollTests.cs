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

// T213: at zoom > fit with CanvasScroll scrolled to an end, drag-pan stays in the edit zone and a reverse drag moves the image immediately.
[Collection("Views")]
public class T213PanScrollTests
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

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ScrolledToEnd_DragPastEdge_StaysInZone_ReverseMovesImmediately(int dir)
    {
        using var ui = new UiSession();
        var w = Open(ui);
        var r = ui.Invoke(() =>
        {
            ((Slider)w.FindName("ZoomSlider")).Value = 200;
            Idle(w);
            ApplyView(w);
            var sv = (ScrollViewer)w.FindName("CanvasScroll");
            var vp = (FrameworkElement)w.FindName("Viewport");
            var img = (FrameworkElement)w.FindName("CanvasImage");
            if (dir > 0) { sv.ScrollToRightEnd(); sv.ScrollToBottom(); } else { sv.ScrollToLeftEnd(); sv.ScrollToTop(); }
            Idle(w);
            ApplyView(w);
            var input = Input(w);
            input.PointerDown(new Point(0, 0), MouseButton.Middle, ModifierKeys.None);
            input.PointerMove(new Point(10000 * dir, 10000 * dir), ModifierKeys.None);
            ApplyView(w); Idle(w);
            var p1 = img.TranslatePoint(new Point(0, 0), vp);
            input.PointerMove(new Point((10000 - 50) * dir, (10000 - 50) * dir), ModifierKeys.None);
            ApplyView(w); Idle(w);
            var p2 = img.TranslatePoint(new Point(0, 0), vp);
            var g = (FrameworkElement)w.FindName("CanvasHostGrid");
            return (p1, p2, input.Zoom, vp.ActualWidth - g.ActualWidth, vp.ActualHeight - g.ActualHeight, sv.HorizontalOffset, sv.VerticalOffset);
        });
        Assert.InRange(r.p1.X, Math.Min(0, r.Item4) - 0.5, Math.Max(0, r.Item4) + 0.5);
        Assert.InRange(r.p1.Y, Math.Min(0, r.Item5) - 0.5, Math.Max(0, r.Item5) + 0.5);
        Assert.Equal(-50 * dir * r.Item3, r.p2.X - r.p1.X, 1);
        Assert.Equal(-50 * dir * r.Item3, r.p2.Y - r.p1.Y, 1);
    }
}
