// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T519 (S50 E09): Add > Chart through the real EditorWindow via peers.
// OLD behaviour: ThemeStudio MainViewModel.Items.cs:239 AddItem(Chart).
// S: chart bound CPUCLOCK_G, newestSide combo has 2 entries. F: save -> reopen equal.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E09AddChartE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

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
        Name = "E2E09",
        Canvas = new OpenCanvas { Width = 1920, Height = 480 },
        Background = "#FF101010",
    }, new FixedClock());

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E09"), name);
    private static int UndoDepth(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.History.UndoDepth);
    private static int Count(UiSession ui, EditorWindow w) => ui.Invoke(() => w.Document!.Elements.Count);
    private static OpenChartElement TopChart(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => (OpenChartElement)w.Document!.Elements.Last());
    private static string LayerKind(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => ((TextBlock)(EditorE2EKit.FindById(w, "Edt.Layers.0.Kind") ?? throw new InvalidOperationException("Edt.Layers.0.Kind"))).Text);

    private static void AddChart(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Toggle(ui, w, "Edt.Tb.Add");
        ui.Invoke(() =>
        {
            var item = (UIElement)(FindLogical(w, "Edt.Tb.Add.Chart") ?? throw new InvalidOperationException("Edt.Tb.Add.Chart"));
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(item)!.GetPattern(PatternInterface.Invoke)).Invoke();
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static ComboBox SideCombo(EditorWindow w) =>
        (ComboBox)(EditorE2EKit.FindById(w, "Edt.Prop.newestSide") ?? throw new InvalidOperationException("Edt.Prop.newestSide"));

    private static (string[] Entries, string? Selected) Side(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var box = SideCombo(w);
            return (box.Items.Cast<object>().Select(o => o.ToString()!).ToArray(), box.SelectedItem?.ToString());
        });

    // Closed combo has no item containers (item peers are virtualized), so set the selection on the
    // control itself, as E07 SetDirection does (no popup, no focus, no OS input).
    private static void SelectSide(UiSession ui, EditorWindow w, int index) =>
        ui.Invoke(() =>
        {
            SideCombo(w).SelectedIndex = index;
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

    // Native 1:1 canvas bitmap (not the zoomed element render).
    private static string Canvas(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var src = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using var fs = File.Create(Shot(name));
            enc.Save(fs);
            return Shot(name);
        });

    private static uint[] Pixels(string path)
    {
        using var fs = File.OpenRead(path);
        var f = BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        var bgra = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
        var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return px;
    }

    [Fact]
    public void E09_AddChart_Adds_Selected_Bound_Chart_One_Undo_Step()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            int n0 = Count(ui, w), d0 = UndoDepth(ui, w);
            var empty = Canvas(ui, w, "E09-canvas-before.png");
            AddChart(ui, w);
            Assert.Equal(n0 + 1, Count(ui, w));
            var chart = TopChart(ui, w);
            Assert.Equal("chart", chart.Kind);
            Assert.Equal(EditorE2EKit.KindName(ui, w, "chart"), LayerKind(ui, w));
            Assert.Equal(new[] { chart.Id }, ui.Invoke(() => w.Document!.Selection.Ids.ToArray()));
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
            Assert.Equal("CPUCLOCK_G", chart.Binding?.Key);

            var after = Canvas(ui, w, "E09-canvas.png");
            var afterPx = Pixels(after);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E09-after-add.png"));
            Assert.True(Pixels(Shot("E09-after-add.png")).Distinct().Count() > 1, "window render is uniform");
            Assert.True(afterPx.Distinct().Count() > 1, "canvas render is uniform");
            Assert.False(Pixels(empty).SequenceEqual(afterPx), "added chart is not visible on the canvas");
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E09_Default_Properties()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            AddChart(ui, w);
            var c = TopChart(ui, w);
            Assert.Equal((200, 100, 10), (c.Width, c.Height, c.ColumnWidth));
            Assert.Equal("left", c.NewestSide);
            Assert.Equal("#FFFFFF", c.LineColor, ignoreCase: true);
            Assert.Equal("#40FFFFFF", c.FillColor, ignoreCase: true);
            Assert.Equal("#FFFFFF", c.BorderColor, ignoreCase: true);
            Assert.Equal((2, 0), (c.LineWidth, c.BorderWidth));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E09_NewestSide_Combo_Has_Two_Entries_And_Selects()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            AddChart(ui, w);
            var side = Side(ui, w);
            var (left, right) = ui.Invoke(() => (w.Loc!.Get("edt.val.newestside.left"), w.Loc!.Get("edt.val.newestside.right")));
            Assert.Equal(new[] { left, right }, side.Entries);
            Assert.Equal(left, side.Selected);
            int d0 = UndoDepth(ui, w);
            SelectSide(ui, w, 1);
            Assert.Equal("right", TopChart(ui, w).NewestSide);
            Assert.Equal(right, Side(ui, w).Selected);
            Assert.Equal(d0 + 1, UndoDepth(ui, w));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }

    [Fact]
    public void E09_Save_Reopen_Keeps_Chart()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        var dir = EditorE2EKit.TempDir();
        try
        {
            AddChart(ui, w);
            SelectSide(ui, w, 1); // non-default value, so a dropped field cannot pass as the loader default
            var before = TopChart(ui, w);
            Assert.Equal("right", before.NewestSide);
            var path = Path.Combine(dir, "e09.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            using (var zip = ZipFile.OpenRead(path))
            {
                using var sr = new StreamReader(zip.GetEntry("theme.json")!.Open());
                var json = sr.ReadToEnd().Replace(" ", "");
                Assert.Contains("\"chart\"", json);
                Assert.Contains("\"newestSide\":\"right\"", json);
                Assert.Contains("\"CPUCLOCK_G\"", json);
            }
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                var after = (OpenChartElement)ui.Invoke(() => doc2.Elements.Single(e => e.Id == before.Id));
                Assert.Equal("chart", after.Kind);
                Assert.Equal("right", after.NewestSide);
                Assert.Equal((before.X, before.Y), (after.X, after.Y));
                Assert.Equal((before.Width, before.Height, before.ColumnWidth, before.Scale), (after.Width, after.Height, after.ColumnWidth, after.Scale));
                Assert.Equal((before.Binding!.Key, before.Binding.Sub, before.Binding.Max), (after.Binding!.Key, after.Binding.Sub, after.Binding.Max));
                Assert.Equal(before.LineColor, after.LineColor, ignoreCase: true);
                Assert.Equal(before.FillColor, after.FillColor, ignoreCase: true);
                Assert.Equal(before.BorderColor, after.BorderColor, ignoreCase: true);
                Assert.Equal((before.LineWidth, before.BorderWidth), (after.LineWidth, after.BorderWidth));
                Assert.Equal(EditorE2EKit.KindName(ui, w2, "chart"), LayerKind(ui, w2));
            }
            finally { EditorE2EKit.CloseAll(ui, null, w2); }
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    [Fact]
    public void E09_Add_Chart_On_Blank_Doc_Save_Is_Gated()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui);
        try
        {
            AddChart(ui, w);
            Assert.Equal(1, Count(ui, w));
            Assert.Equal("CPUCLOCK_G", TopChart(ui, w).Binding?.Key);
            Assert.Equal("edt.msg.save.firstitem", ui.Invoke(() => EditorE2EKit.Vm(w).ValidateSave()));
        }
        finally { EditorE2EKit.CloseAll(ui, opener, w); }
    }
}
