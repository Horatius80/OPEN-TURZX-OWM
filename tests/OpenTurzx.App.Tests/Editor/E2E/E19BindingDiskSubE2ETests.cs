// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T529 (S50 E19): disk sub-choice of the binding picker through the real EditorWindow.
// S: sub combo lists disks, choice updates the binding. F: reopen sub equal.
[Collection("Views")]
public class E19BindingDiskSubE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private const string Bar = "bar";
    private const string Lbl = "lbl";
    private const string Pick = "Edt.Binding.Pick";
    private const string SubId = "Edt.Binding.Sub";

    private static OpenBinding Bind(string key, string sub) => new() { Key = key, Sub = sub, Min = 0, Max = 100 };

    private static EditorDocument NewDoc(OpenBinding? barBinding)
    {
        var bar = (OpenBarElement)(OpenThemeLoader.CreateDefault("bar", Bar) ?? throw new InvalidOperationException("no bar default"));
        bar.X = 20;
        bar.Y = 100;
        bar.Binding = barBinding;
        var label = (OpenLabelElement)(OpenThemeLoader.CreateDefault("label", Lbl) ?? throw new InvalidOperationException("no label default"));
        label.X = 20;
        label.Y = 20;
        label.Binding = null;
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E19",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = new OpenElement[] { bar, label },
        }, new FixedClock());
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E19"), name);

    private static void Drain(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static void Do(UiSession ui, EditorWindow w, Action work)
    {
        ui.Invoke(() => { work(); return true; });
        Drain(ui, w);
    }

    private static void WithEditor(OpenBinding? barBinding, Action<UiSession, EditorWindow, EditorDocument> body)
    {
        var doc = NewDoc(barBinding);
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, doc);
        try
        {
            Do(ui, w, () => doc.Selection.Clear());
            body(ui, w, doc);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
        }
    }

    private static void Select(UiSession ui, EditorWindow w, params string[] ids) =>
        Do(ui, w, () =>
        {
            var list = (ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!;
            list.UnselectAll();
            foreach (var item in list.Items.OfType<ListBoxItem>().Where(i => ids.Contains((string)i.Tag)).ToList())
                item.IsSelected = true;
        });

    private static ComboBox Combo(EditorWindow w, string id) => Assert.IsType<ComboBox>(EditorE2EKit.FindById(w, id));

    // Collapsed combos have no item containers, so SelectedItem is set; it raises the same SelectionChanged as a user pick.
    private static void PickSource(UiSession ui, EditorWindow w, string key) =>
        Do(ui, w, () =>
        {
            // The source list follows the category (the group is the first part of the key).
            var cat = Combo(w, "Edt.Binding.Category");
            Assert.True(cat.IsEnabled, "category picker disabled");
            cat.SelectedItem = cat.Items.Cast<object>().Single(i => i.Equals(key[..key.IndexOf('.')]));
            var box = Combo(w, Pick);
            Assert.True(box.IsEnabled, "picker disabled");
            var item = box.Items.Cast<object>().SingleOrDefault(i => i.Equals(key));
            Assert.True(item is not null, "picker lacks " + key);
            box.SelectedItem = item;
        });

    private static void PickSub(UiSession ui, EditorWindow w, string value) =>
        Do(ui, w, () =>
        {
            var box = Combo(w, SubId);
            Assert.True(box.IsVisible || box.Visibility == Visibility.Visible, "sub combo hidden");
            Assert.True(box.IsEnabled, "sub combo disabled");
            box.SelectedItem = box.Items.Cast<object>().Single(i => EditorWindow.SubItemValue(i) == value);
        });

    // The sub combo lives in the visual tree even when collapsed; FindName covers the not-yet-realised case.
    private static ComboBox SubBox(EditorWindow w) => Assert.IsType<ComboBox>(w.FindName("SubBox"));

    private static (bool Shown, bool Enabled, string[] Values, string? Selected) SubState(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            return (box.Visibility == Visibility.Visible, box.IsEnabled,
                box.Items.Cast<object>().Select(EditorWindow.SubItemValue).ToArray(),
                box.SelectedItem is { } s ? EditorWindow.SubItemValue(s) : null);
        });

    private static int Depth(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.UndoDepth);

    private static string? SubOf(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.Find(Bar)!.Binding?.Sub);

    private static void Menu(UiSession ui, EditorWindow w, string id) => Do(ui, w, () => EditorE2EKit.Vm(w).MenuCommands[id]!.Execute(null));

    private static readonly string[] Letters = Enumerable.Range('C', 14).Select(c => ((char)c).ToString()).ToArray();
    private static readonly string[] Numbers = Enumerable.Range(1, 10).Select(n => n.ToString()).ToArray();

    // Paints through a VisualBrush so the element's layout offset cannot shift it out of the bitmap.
    private static void Paint(UiSession ui, Func<FrameworkElement> element, string path) =>
        ui.Invoke(() =>
        {
            var el = element();
            el.BringIntoView();
            el.UpdateLayout();
            int width = (int)Math.Ceiling(el.ActualWidth), height = (int)Math.Ceiling(el.ActualHeight);
            Assert.True(width > 0 && height > 0, $"zero-size render {width}x{height}");
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, width, height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            Assert.True(pixels.Where((_, i) => i % 4 == 0).Distinct().Count() > 1, "blank render " + path);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var fs = File.Create(path);
            encoder.Save(fs);
            return true;
        });

    private static void SaveReopen(UiSession ui, EditorWindow w, EditorDocument doc, string expectedSub, string shot)
    {
        var dir = EditorE2EKit.TempDir();
        try
        {
            var saved = ui.Invoke(() => doc.Find(Bar)!.Binding!);
            var path = Path.Combine(dir, "e19.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                Assert.NotSame(doc, doc2);
                Drain(ui, w2);
                var loaded = ui.Invoke(() => doc2.Find(Bar)!.Binding);
                Assert.NotNull(loaded);
                Assert.Equal(saved.Key, loaded.Key);
                Assert.Equal(expectedSub, loaded.Sub);
                Assert.Equal(saved.Key + "|" + expectedSub, RenderDataKey.For(loaded));
                Select(ui, w2, Bar);
                var state = SubState(ui, w2);
                Assert.True(state.Shown, "sub combo hidden after reopen");
                Assert.Equal(expectedSub, state.Selected);
                EditorE2EKit.CaptureWindowPng(ui, w2, Shot(shot));
            }
            finally
            {
                EditorE2EKit.CloseAll(ui, null, w2);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E19_Sub_Combo_Lists_Disks_Only_For_A_Single_Disk_Binding() =>
        WithEditor(null, (ui, w, doc) =>
        {
            Assert.False(SubState(ui, w).Shown);
            Select(ui, w, Bar);
            Assert.False(SubState(ui, w).Shown);

            foreach (var (key, values) in new[] { ("disk.temp", Numbers), ("disk.activity", Numbers), ("disk.volume.used", Letters) })
            {
                int depth = Depth(ui, doc);
                PickSource(ui, w, key);
                var state = SubState(ui, w);
                Assert.True(state.Shown, "sub combo hidden for " + key);
                Assert.True(state.Enabled);
                Assert.Equal(values, state.Values);
                Assert.Equal(values[0], state.Selected);
                // Empty Sub: entry 0 is only shown, never written - the source pick is the single undo step.
                Assert.Equal(string.Empty, SubOf(ui, doc));
                Assert.Equal(depth + 1, Depth(ui, doc));
            }

            PickSource(ui, w, "cpu.clock.ghz");
            Assert.False(SubState(ui, w).Shown);

            PickSource(ui, w, "disk.temp");
            Select(ui, w, Bar, Lbl);
            var multi = SubState(ui, w);
            Assert.False(multi.Shown);
            Assert.False(multi.Enabled);
        });

    [Fact]
    [Trait("Category", "E2E")]
    public void E19_Change_Sub_Is_One_Undo_Step_And_Survives_Reopen() =>
        WithEditor(Bind("disk.volume.used", "C"), (ui, w, doc) =>
        {
            Select(ui, w, Bar);
            int depth = Depth(ui, doc);

            PickSub(ui, w, "E");

            Assert.Equal("E", SubOf(ui, doc));
            Assert.Equal(depth + 1, Depth(ui, doc));
            Menu(ui, w, "History.Undo");
            Assert.Equal("C", SubOf(ui, doc));
            Assert.Equal("C", SubState(ui, w).Selected);
            Menu(ui, w, "History.Redo");
            Assert.Equal("E", SubOf(ui, doc));
            Assert.Equal("E", SubState(ui, w).Selected);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E19-window.png"));
            Do(ui, w, () => SubBox(w).BringIntoView());
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E19-sub-combo.png"));
            Paint(ui, () => EditorE2EKit.FindById(w, "Edt.Canvas")!, Shot("E19-canvas.png"));
            SaveReopen(ui, w, doc, "E", "E19-reopen.png");
        });

    [Fact]
    [Trait("Category", "E2E")]
    public void E19_Stored_Sub_Outside_List_And_Lowercase_Letter_Are_Kept() 
    {
        WithEditor(Bind("disk.volume.used", "Z"), (ui, w, doc) =>
        {
            Select(ui, w, Bar);
            var state = SubState(ui, w);
            Assert.Equal(Letters.Append("Z"), state.Values);
            Assert.Equal("Z", state.Selected);
            SaveReopen(ui, w, doc, "Z", "E19-reopen-unknown.png");
        });
        WithEditor(Bind("disk.volume.used", "d:"), (ui, w, doc) =>
        {
            int depth = Depth(ui, doc);
            Select(ui, w, Bar);
            Assert.Equal("D", SubState(ui, w).Selected);
            Assert.Equal("d:", SubOf(ui, doc));
            Assert.Equal(depth, Depth(ui, doc));
        });
    }

    [Fact]
    [Trait("Category", "E2E")]
    public void E19_Sub_With_Pipe_Or_Over_64_Chars_Is_Rejected() =>
        WithEditor(Bind("disk.temp", "1"), (ui, w, doc) =>
        {
            var picker = new BindingPicker(k => k, new HashSet<string>());
            Assert.Null(ui.Invoke(() => picker.ChooseSub(doc, Bar, "a|b")));
            Assert.Null(ui.Invoke(() => picker.ChooseSub(doc, Bar, new string('x', 65))));
            Assert.NotNull(ui.Invoke(() => picker.ChooseSub(doc, Bar, new string('x', 64))));
            Assert.Equal("1", SubOf(ui, doc));
        });

    [Fact]
    [Trait("Category", "E2E")]
    public void E19_Choose_Sub_After_Picking_Disk_Source_Writes_It() =>
        WithEditor(null, (ui, w, doc) =>
        {
            Select(ui, w, Bar);
            PickSource(ui, w, "disk.volume.used");
            int depth = Depth(ui, doc);

            PickSub(ui, w, "E");
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E19-window-new-binding.png"));

            Assert.Equal("E", SubOf(ui, doc));
            Assert.Equal(depth + 1, Depth(ui, doc));
            SaveReopen(ui, w, doc, "E", "E19-reopen-new-binding.png");
        });

    [Fact]
    [Trait("Category", "E2E")]
    public void E19_Disk_Sub_Items_Show_Disk_Names() =>
        WithEditor(Bind("disk.temp", "1"), (ui, w, doc) =>
        {
            Do(ui, w, () => w.DiskNamesSource = () => new[] { "FakeDisk" });
            Select(ui, w, Bar);
            var first = ui.Invoke(() => SubBox(w).Items[0]!.ToString()!);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E19-window-disk-names.png"));
            // Old app: "<number> <disk name>"; the name is injected so the host disks do not matter.
            Assert.StartsWith("1 ", first, StringComparison.Ordinal);
            Assert.Equal("1 FakeDisk", first);
            Assert.Equal("1", SubOf(ui, doc));
        });

    [Theory]
    [Trait("Category", "E2E")]
    [InlineData(true, "1 FakeDisk")]
    [InlineData(false, "1")]
    public void E19_Disk_Sub_Items_Show_Disk_Names_Through_EditorWindowOpener(bool hasSource, string expectedFirst)
    {
        var doc = NewDoc(Bind("disk.temp", "1"));
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        if (hasSource) opener.DiskNamesSource = () => new[] { "FakeDisk" };
        ui.Invoke(() => { opener.OpenTheme("E2E"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Last();
        try
        {
            Do(ui, w, () => doc.Selection.Clear());
            Select(ui, w, Bar);
            var items = ui.Invoke(() => SubBox(w).Items.Cast<object>().Select(i => i.ToString()!).ToArray());
            Assert.Equal(10, items.Length);
            Assert.Equal(expectedFirst, items[0]);
            Assert.Equal("2", items[1]);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, w);
        }
    }
}
