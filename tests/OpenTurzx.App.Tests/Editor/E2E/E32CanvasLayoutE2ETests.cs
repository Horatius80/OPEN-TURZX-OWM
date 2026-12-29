// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Editor;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T542 (S50 E32): canvas layout at 1920x480, zoom fit / 100 % / zoom in-out / scroll through the real EditorWindow.
// OLD behaviour: canvas zoom with a fit-to-window view and a zoom text; T398 keeps the canvas vertically centred.
// Zoom commands are invoked on the real toolbar buttons through their automation peers.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E32CanvasLayoutE2ETests
{
    private const int CanvasW = 1920;
    private const int CanvasH = 480;

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed record Layout(
        int Slider, string Toolbar, string Status, double ImageW, double ImageH, double ViewW, double ViewH,
        ScrollBarVisibility HBar, ScrollBarVisibility VBar, double ScrollableW, double ScrollableH,
        double LeftGap, double TopGap, double BottomGap);

    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void WithEditor(Action<UiSession, EditorWindow> body, int width = CanvasW, int height = CanvasH)
    {
        using var ui = new UiSession();
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "E32", Canvas = new OpenCanvas { Width = width, Height = height } }, new Clock());
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        try
        {
            ui.Invoke(() =>
            {
                // Set before any save/close so that no modal can block the run.
                w.ShowNoticeOverride = _ => { };
                w.SaveChoiceOverride = () => 0;
                w.UnsavedChoiceOverride = () => 2; // discard
                w.Width = 1440;
                w.Height = 900;
                w.UpdateLayout();
                EditorE2EKit.Vm(w).MenuCommands["Background.Transparent"]!.Execute(null);
                EditorE2EKit.Vm(w).MenuCommands["Add.Text"]!.Execute(null);
                Drain(w);
                return true;
            });
            body(ui, w);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
        }
    }

    private static void Click(UiSession ui, EditorWindow w, string command)
    {
        EditorE2EKit.Invoke(ui, w, "Edt.Tb." + command);
        ui.Invoke(() => { Drain(w); w.UpdateLayout(); Drain(w); return true; });
    }

    private static Layout Read(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        Drain(w);
        w.UpdateLayout();
        var scroll = (ScrollViewer)w.FindName("CanvasScroll");
        var host = (Grid)w.FindName("CanvasHostGrid");
        var view = (FrameworkElement)scroll; // canvas area (the Viewport also holds the preview-time strip)
        var image = (Image)EditorE2EKit.FindById(w, "Edt.Canvas")!;
        var at = image.TranslatePoint(new Point(0, 0), view);
        return new Layout(
            (int)((Slider)EditorE2EKit.FindById(w, "Edt.Zoom")!).Value,
            ((TextBlock)w.FindName("ToolbarZoomText")).Text,
            ((TextBlock)EditorE2EKit.FindById(w, "Edt.Status.Zoom")!).Text,
            image.ActualWidth, image.ActualHeight, view.ActualWidth, view.ActualHeight,
            scroll.HorizontalScrollBarVisibility, scroll.VerticalScrollBarVisibility,
            scroll.ScrollableWidth, scroll.ScrollableHeight,
            at.X, at.Y, view.ActualHeight - at.Y - host.ActualHeight);
    });

    private static void AssertZoom(Layout l, int percent)
    {
        Assert.Equal(percent, l.Slider);
        Assert.Equal(percent + "%", l.Toolbar);
        Assert.Equal(percent + " %", l.Status);
        Assert.Equal(CanvasW * percent / 100.0, l.ImageW, 0.6);
        Assert.Equal(CanvasH * percent / 100.0, l.ImageH, 0.6);
    }

    private static void AssertWholeCanvasVisibleAndCentred(Layout l)
    {
        Assert.True(l.ImageW <= l.ViewW, $"Fit clips width: canvas {l.ImageW} > viewport {l.ViewW} at {l.Slider} %");
        Assert.True(l.ImageH <= l.ViewH, $"Fit clips height: canvas {l.ImageH} > viewport {l.ViewH} at {l.Slider} %");
        Assert.Equal(ScrollBarVisibility.Disabled, l.HBar);
        Assert.Equal(ScrollBarVisibility.Disabled, l.VBar);
        Assert.Equal(0, l.ScrollableW);
        Assert.Equal(0, l.ScrollableH);
        Assert.True(l.TopGap > 0, $"canvas is top-aligned (top gap {l.TopGap})");
        Assert.Equal(l.TopGap, l.BottomGap, 1.0); // T398: vertically centred
    }

    private static void Capture(UiSession ui, EditorWindow w, string tag)
    {
        var dir = EditorE2EKit.EvidenceDir("E32");
        var window = EditorE2EKit.CaptureWindowPng(ui, w, Path.Combine(dir, $"e32-{tag}-window.png"));
        var canvas = EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas"))!, Path.Combine(dir, $"e32-{tag}-canvas.png"));
        Assert.True(new FileInfo(window).Length > 0);
        Assert.True(new FileInfo(canvas).Length > 0);
    }

    [Fact]
    public void E32_Open_DefaultsToFit_WholeCanvas_VerticallyCentred() => WithEditor((ui, w) =>
    {
        var l = Read(ui, w);
        AssertZoom(l, l.Slider);
        Assert.InRange(l.Slider, 25, 99);
        AssertWholeCanvasVisibleAndCentred(l);
        Capture(ui, w, "open");
    });

    [Fact]
    public void E32_Actual100_Shows100PercentText_AndScrolls() => WithEditor((ui, w) =>
    {
        Click(ui, w, "View.Actual100");
        var l = Read(ui, w);
        AssertZoom(l, 100);
        Assert.True(l.ImageW > l.ViewW, "1920 px canvas must be wider than the viewport");
        Assert.Equal(ScrollBarVisibility.Auto, l.HBar);
        Assert.Equal(ScrollBarVisibility.Auto, l.VBar);
        Assert.True(l.ScrollableW > 0, "nothing to scroll horizontally at 100 %");
        Capture(ui, w, "actual100");

        // Scroll to the right edge through the ScrollViewer's automation peer.
        var (offset, max, imageRight) = ui.Invoke(() =>
        {
            var scroll = (ScrollViewer)w.FindName("CanvasScroll");
            var provider = (IScrollProvider)UIElementAutomationPeer.CreatePeerForElement(scroll).GetPattern(PatternInterface.Scroll);
            provider.SetScrollPercent(100, ScrollPatternIdentifiersNoScroll);
            Drain(w);
            w.UpdateLayout();
            var image = (Image)EditorE2EKit.FindById(w, "Edt.Canvas")!;
            return (scroll.HorizontalOffset, scroll.ScrollableWidth, image.TranslatePoint(new Point(image.ActualWidth, 0), scroll).X);
        });
        Assert.True(max > 0);
        Assert.Equal(max, offset, 1.0);
        Assert.InRange(imageRight, 0, l.ViewW + 1);
        Capture(ui, w, "actual100-scrolled");
    });

    private const double ScrollPatternIdentifiersNoScroll = -1;

    [Fact]
    public void E32_Fit_After100_ShowsWholeCanvas_VerticallyCentred() => WithEditor((ui, w) =>
    {
        Click(ui, w, "View.Actual100");
        AssertZoom(Read(ui, w), 100);

        Click(ui, w, "View.Fit");
        var l = Read(ui, w);
        Capture(ui, w, "fit");
        AssertZoom(l, l.Slider);
        // Largest whole-percent zoom that still shows the whole canvas, give or take the fit margin.
        var largest = (int)Math.Floor(Math.Min(l.ViewW / CanvasW, l.ViewH / CanvasH) * 100);
        Assert.InRange(l.Slider, largest - 1, largest);
        AssertWholeCanvasVisibleAndCentred(l);
    });

    // Several window widths so that the fit ratio lands on both sides of a whole-percent rounding step.
    [Theory]
    [InlineData(1440)]
    [InlineData(1461)]
    public void E32_FitButton_ShowsWholeCanvas_AtWindowWidth(int windowWidth) => FitAtWidth(windowWidth);

    // RED (T757): View.Fit rounds the fit ratio to the nearest percent, so it can round up and clip.
    [Theory]
    [InlineData(1447)]
    [InlineData(1454)]
    public void E32_FitButton_RoundedUp_MustNotClipCanvas(int windowWidth) => FitAtWidth(windowWidth);

    private static void FitAtWidth(int windowWidth) => WithEditor((ui, w) =>
    {
        ui.Invoke(() => { w.Width = windowWidth; w.UpdateLayout(); Drain(w); return true; });
        Click(ui, w, "View.Actual100");
        Click(ui, w, "View.Fit");
        AssertWholeCanvasVisibleAndCentred(Read(ui, w));
    });

    // Same "Fit shows whole canvas" rule with the 1920x480 panel turned to portrait (height-limited fit).
    // RED (T758): the fit height includes the preview-time strip below the canvas area.
    [Fact]
    public void E32_Portrait_Open_Fit_ShowsWholeCanvas() => WithEditor((ui, w) =>
    {
        var l = Read(ui, w);
        Capture(ui, w, "portrait-open");
        AssertWholeCanvasVisibleAndCentred(l);
    }, CanvasH, CanvasW);

    [Fact]
    public void E32_ZoomIn_Out_StepThroughZoomSteps() => WithEditor((ui, w) =>
    {
        Click(ui, w, "View.Actual100");
        Click(ui, w, "View.ZoomIn");
        AssertZoom(Read(ui, w), 150);
        Click(ui, w, "View.ZoomIn");
        AssertZoom(Read(ui, w), 200);
        Click(ui, w, "View.ZoomOut");
        AssertZoom(Read(ui, w), 150);
        Click(ui, w, "View.ZoomOut");
        AssertZoom(Read(ui, w), 100);
        Click(ui, w, "View.ZoomOut");
        AssertZoom(Read(ui, w), 75);
        Click(ui, w, "View.ZoomOut");
        var half = Read(ui, w);
        AssertZoom(half, 50);
        Capture(ui, w, "zoom50");
    });

    [Fact]
    public void E32_Zooming_DoesNotTouchTheModel() => WithEditor((ui, w) =>
    {
        (int Undo, double X, double Y) State() => ui.Invoke(() =>
            (w.Document!.History.UndoDepth, (double)w.Document.Model.Elements[0].X, (double)w.Document.Model.Elements[0].Y));

        var before = State();
        Assert.True(before.Undo > 0);
        foreach (var command in new[] { "View.Actual100", "View.ZoomIn", "View.ZoomOut", "View.Fit" }) Click(ui, w, command);
        Assert.Equal(before, State());
    });
}
