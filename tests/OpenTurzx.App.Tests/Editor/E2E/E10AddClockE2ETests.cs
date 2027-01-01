// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T520 (S50 E10): Add > Clock through the real EditorWindow via peers.
// OLD behaviour: ThemeStudio MainViewModel.Items.cs:239 AddItem(Clock) -> one visible analog clock.
// Ours: three hand elements. S: elements + sample clock preview. F: save -> reopen equal.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E10AddClockE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static readonly string[] Parts = { "hour", "minute", "second" };

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    // Fixture with a background so that File.SaveAs is not gated.
    private static EditorDocument Fixture() => new(new OpenThemeDocument
    {
        Name = "E2E10",
        Canvas = new OpenCanvas { Width = 1920, Height = 480 },
        Background = "#FF101010",
    }, new FixedClock());

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E10"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static OpenHandElement[] Hands(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => w.Document!.Elements.OfType<OpenHandElement>().ToArray());

    private static string Text(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return ((TextBlock)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException(id))).Text;
        });

    private static void AddClock(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var item = (UIElement)(FindLogical(w, "Edt.Tb.Add.Clock") ?? throw new InvalidOperationException("Edt.Tb.Add.Clock"));
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(item)!.GetPattern(PatternInterface.Invoke)).Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static void Menu(UiSession ui, EditorWindow w, string command) =>
        ui.Invoke(() => { EditorE2EKit.Vm(w).MenuCommands[command]!.Execute(null); return true; });

    // Click-wired ToggleButton: UIA Toggle does not raise Click, so raise it (as E07/E08 do).
    private static void OpenSamplePanel(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            ((ButtonBase)EditorE2EKit.FindById(w, "Edt.Tb.Data.SamplePanel")!).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

    // Native 1:1 canvas bitmap pixels (not the zoomed element render); also written as PNG evidence.
    private static uint[] Canvas(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using (var fs = File.Create(Shot(name))) enc.Save(fs);
            var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
            bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
            return px;
        });

    [Fact]
    public void E10_AddClock_Adds_Three_Hand_Elements_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            AddClock(ui, w);
            Assert.Equal(n0 + 3, Count(ui, w));
            var hands = Hands(ui, w);
            Assert.Equal(Parts, hands.Select(h => h.Part).ToArray());
            Assert.Equal(new[] { "hour hand", "minute hand", "second hand" }, hands.Select(h => h.Title).ToArray());
            Assert.Equal(hands.Select(h => h.Id).OrderBy(x => x), ui.Invoke(() => w.Document!.Selection.Ids.ToArray()).OrderBy(x => x));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E10-after-add.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E10_Default_Hand_Properties()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            AddClock(ui, w);
            var hands = Hands(ui, w);
            Assert.Equal(3, hands.Length);
            foreach (var h in hands)
            {
                Assert.NotEqual("", h.Source);
                Assert.True(ui.Invoke(() => w.Document!.Model.Assets.ContainsKey(h.Source)), "missing asset " + h.Source);
                Assert.Equal((960, 240), (h.PivotX, h.PivotY));
                Assert.Equal((0d, 360d), ((double)h.StartAngle, (double)h.Sweep));
                Assert.False(h.Smooth);
            }
            for (int i = 0; i < 3; i++) Assert.Equal(EditorE2EKit.KindName(ui, w, "hand"), Text(ui, w, $"Edt.Layers.{i}.Kind"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E10_Sample_Clock_Preview_Shows_Typed_Time()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            AddClock(ui, w);
            OpenSamplePanel(ui, w);
            EditorE2EKit.SetValue(ui, w, "Edt.Sample.Clock", "2020-12-31 12:00:00");
            Assert.Equal("12:00:00", Text(ui, w, "Edt.Sample.ClockPreview"));
            Assert.Equal("EU 24 h", Text(ui, w, "Edt.Sample.TimeMode"));
            EditorE2EKit.Toggle(ui, w, "Edt.Sample.Us12h");
            Assert.Equal("12:00:00 PM", Text(ui, w, "Edt.Sample.ClockPreview"));
            Assert.Equal("US 12 h AM/PM", Text(ui, w, "Edt.Sample.TimeMode"));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E10-sample-panel.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    // S: "preview shows sample clock". OLD: the added clock is visible and follows the sample time.
    [Fact]
    public void E10_Added_Clock_Is_Visible_And_Follows_Sample_Time()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            var empty = Canvas(ui, w, "E10-canvas-before.png");
            AddClock(ui, w);
            OpenSamplePanel(ui, w);
            EditorE2EKit.SetValue(ui, w, "Edt.Sample.Clock", "2020-12-31 03:00:00");
            var at3 = Canvas(ui, w, "E10-canvas.png");
            Assert.False(empty.SequenceEqual(at3), "added clock is not visible on the canvas");
            EditorE2EKit.SetValue(ui, w, "Edt.Sample.Clock", "2020-12-31 09:30:30");
            Assert.False(at3.SequenceEqual(Canvas(ui, w, "E10-canvas-0930.png")), "clock does not follow the sample time");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E10_Undo_Redo()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            int n0 = Count(ui, w);
            AddClock(ui, w);
            var ids = Hands(ui, w).Select(h => h.Id).ToArray();
            Menu(ui, w, "History.Undo");
            Assert.Equal(n0, Count(ui, w));
            Menu(ui, w, "History.Redo");
            Assert.Equal(n0 + 3, Count(ui, w));
            Assert.Equal(ids, Hands(ui, w).Select(h => h.Id).ToArray());
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E10_Save_Reopen_Keeps_Hands()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddClock(ui, w);
            var before = Hands(ui, w);
            var path = Path.Combine(dir, "e10.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = ui.Invoke(() => doc2.Elements.OfType<OpenHandElement>().ToArray());
                Assert.Equal(before.Select(Snapshot), after.Select(Snapshot));
            }
            finally { EditorE2EKit.CloseAll(ui, null, w2); }
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    private static (string, string, int, int, int, int, double, double, bool, string) Snapshot(OpenHandElement h) =>
        (h.Id, h.Part, h.X, h.Y, h.PivotX, h.PivotY, h.StartAngle, h.Sweep, h.Smooth, h.Source);

    [Fact]
    public void E10_Add_Clock_On_Blank_Doc_Save_Is_Gated()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        try
        {
            AddClock(ui, w);
            Assert.Equal(3, Count(ui, w));
            Assert.Equal("edt.msg.save.firstitem", ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }
}
