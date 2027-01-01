// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T528 (S50 E18): binding picker (data source) through the real EditorWindow via peers.
// S: pick source -> element binding, preview shows sample value + unit. F: reopen binding equal.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E18BindingPickerE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private const string Lbl = "lbl";
    private const string Cht = "cht";
    private const string Pick = "Edt.Binding.Pick";
    private const string ShowUnit = "Edt.Prop.binding.showUnit";
    private const string MaxField = "Edt.Prop.binding.max";

    private static EditorDocument NewDoc()
    {
        var label = (OpenLabelElement)(OpenThemeLoader.CreateDefault("label", Lbl) ?? throw new InvalidOperationException("no label default"));
        label.X = 20;
        label.Y = 20;
        label.Binding = null;
        var chart = (OpenChartElement)(OpenThemeLoader.CreateDefault("chart", Cht) ?? throw new InvalidOperationException("no chart default"));
        chart.X = 40;
        chart.Y = 100;
        chart.Binding = new OpenBinding { Key = "cpu.usage", Sub = "", Min = 0, Max = 100 };
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E18",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = new OpenElement[] { label, chart },
        }, new FixedClock());
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E18"), name);

    private static void Drain(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static void Do(UiSession ui, EditorWindow w, Action work)
    {
        ui.Invoke(() => { work(); return true; });
        Drain(ui, w);
    }

    private static void WithEditor(Action<UiSession, EditorWindow, EditorDocument> body)
    {
        var doc = NewDoc();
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

    private static void SelectElements(UiSession ui, EditorWindow w, EditorDocument doc, params string[] ids)
    {
        Do(ui, w, () =>
        {
            var list = (ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!;
            list.UnselectAll();
            foreach (var item in list.Items.OfType<ListBoxItem>().Where(i => ids.Contains((string)i.Tag)).ToList())
                item.IsSelected = true;
        });
        Assert.Equal(ids.OrderBy(i => i, StringComparer.Ordinal), ui.Invoke(() => doc.Selection.Ids.OrderBy(i => i, StringComparer.Ordinal).ToArray()));
    }

    private static ComboBox Box(EditorWindow w) => Assert.IsType<ComboBox>(EditorE2EKit.FindById(w, Pick));

    private static bool PickerEnabled(UiSession ui, EditorWindow w) => ui.Invoke(() => ((ComboBox)EditorE2EKit.FindById(w, "Edt.Binding.Category")!).IsEnabled);

    private static string PickText(UiSession ui, EditorWindow w) => ui.Invoke(() => Box(w).SelectedItem?.ToString() ?? string.Empty);

    /// <summary>
    /// Selects a picker entry by its neutral id. A collapsed ComboBox has no item containers, so the SelectionItem peer
    /// is unavailable and opening the popup could show on screen; SelectedItem raises the same SelectionChanged as a user pick.
    /// </summary>
    private static void PickBinding(UiSession ui, EditorWindow w, string key) =>
        Do(ui, w, () =>
        {
            var cat = Assert.IsType<ComboBox>(EditorE2EKit.FindById(w, "Edt.Binding.Category"));
            Assert.True(cat.IsEnabled, "category picker disabled");
            if (key == "none")
            {
                cat.SelectedItem = cat.Items.Cast<object>().Single(i => i.Equals("none"));
                return;
            }
            string grp = key.Contains('.') ? key[..key.IndexOf('.')] : key;
            var catItem = cat.Items.Cast<object>().FirstOrDefault(i => i.Equals(grp));
            if (catItem is not null) cat.SelectedItem = catItem;
            var box = Box(w);
            Assert.True(box.IsEnabled, "picker disabled");
            box.SelectedItem = box.Items.Cast<object>().Single(i => i.Equals(key));
        });

    private static string SelectedKey(UiSession ui, EditorWindow w) => ui.Invoke(() => (string)Box(w).SelectedValue);

    private static void CommitMax(UiSession ui, EditorWindow w, string value)
    {
        EditorE2EKit.SetValue(ui, w, MaxField, value);
        Drain(ui, w);
        Do(ui, w, () =>
        {
            var tb = Assert.IsType<TextBox>(EditorE2EKit.FindById(w, MaxField));
            tb.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(tb) ?? throw new InvalidOperationException("no PresentationSource"), 0, Key.Enter)
            { RoutedEvent = UIElement.KeyDownEvent });
        });
    }

    private static int Depth(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.UndoDepth);

    private static OpenBinding? BindingOf(UiSession ui, EditorDocument doc, string id) => ui.Invoke(() => doc.Find(id)!.Binding);

    private static string TextOfLabel(UiSession ui, EditorDocument doc) =>
        ui.Invoke(() => RenderGeometry.TextOf((OpenLabelElement)doc.Find(Lbl)!,
            new RenderGeometryContext(new WpfTextRasterizer(), new TelemetrySampleSource(TelemetrySourceMode.Fake), DateTime.Now))!);

    private static string CanvasShot(UiSession ui, EditorWindow w, string name) =>
        EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas")!), Shot(name));

    private static byte[] Pixels(string png)
    {
        BitmapSource src;
        using (var fs = File.OpenRead(png))
            src = new FormatConvertedBitmap(BitmapFrame.Create(fs, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        int stride = src.PixelWidth * 4;
        var px = new byte[stride * src.PixelHeight];
        src.CopyPixels(px, stride, 0);
        return px;
    }

    private static void AssertSameBinding(OpenBinding expected, OpenBinding? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(
            (expected.Key, expected.Sub, expected.Min, expected.Max, expected.ShowUnit, expected.Decimals, expected.Unit, expected.Fahrenheit, expected.History),
            (actual.Key, actual.Sub, actual.Min, actual.Max, actual.ShowUnit, actual.Decimals, actual.Unit, actual.Fahrenheit, actual.History));
    }

    [Fact]
    public void E18_Picker_Enabled_Only_For_Exactly_One_Selected_Element() =>
        WithEditor((ui, w, doc) =>
        {
            Assert.False(PickerEnabled(ui, w), "picker enabled with no selection");
            SelectElements(ui, w, doc, Lbl);
            Assert.True(PickerEnabled(ui, w), "picker disabled with one selected element");
            Assert.Equal("none", SelectedKey(ui, w));
            SelectElements(ui, w, doc, Lbl, Cht);
            Assert.False(PickerEnabled(ui, w), "picker enabled with multi selection");
        });

    [Fact]
    public void E18_Pick_Source_Binds_Label_And_Preview_Shows_Sample_Value_And_Unit() =>
        WithEditor((ui, w, doc) =>
        {
            SelectElements(ui, w, doc, Lbl);
            var before = Pixels(CanvasShot(ui, w, "E18-canvas-before.png"));
            int depth = Depth(ui, doc);

            PickBinding(ui, w, "cpu.clock.ghz");

            var b = BindingOf(ui, doc, Lbl);
            Assert.NotNull(b);
            Assert.Equal("cpu.clock.ghz", b.Key);
            Assert.Equal(depth + 1, Depth(ui, doc));
            Assert.Equal("cpu.clock.ghz", SelectedKey(ui, w));
            Assert.NotEqual(string.Empty, PickText(ui, w));
            Assert.Equal("4.80G", TextOfLabel(ui, doc));
            var after = Pixels(CanvasShot(ui, w, "E18-canvas.png"));
            Assert.False(before.SequenceEqual(after), "canvas did not change after picking a data source");
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E18-window.png"));
            // Numeric key: no show-unit box; label: no chart max field.
            Assert.Null(ui.Invoke(() => EditorE2EKit.FindById(w, ShowUnit)));
            Assert.False(ui.Invoke(() => EditorE2EKit.FindById(w, MaxField) is { IsVisible: true }), "label shows the maximum field");
        });

    [Fact]
    public void E18_Pick_None_Clears_Binding_In_One_Undo_Step() =>
        WithEditor((ui, w, doc) =>
        {
            SelectElements(ui, w, doc, Lbl);
            PickBinding(ui, w, "cpu.clock.ghz");
            int depth = Depth(ui, doc);

            PickBinding(ui, w, "none");

            Assert.Null(BindingOf(ui, doc, Lbl));
            Assert.Equal(depth + 1, Depth(ui, doc));
            Assert.Equal("none", SelectedKey(ui, w));
        });

    [Fact]
    public void E18_Text_Source_ShowUnit_Box_And_Chart_Max_Survive_Save_Reopen()
    {
        var dir = EditorE2EKit.TempDir();
        try
        {
            WithEditor((ui, w, doc) =>
            {
                SelectElements(ui, w, doc, Lbl);
                PickBinding(ui, w, "cpu.model");
                Assert.Equal("I9 10900K", TextOfLabel(ui, doc));
                Assert.True(ui.Invoke(() => Assert.IsType<CheckBox>(EditorE2EKit.FindById(w, ShowUnit)).IsChecked == true));
                int depth = Depth(ui, doc);
                EditorE2EKit.Toggle(ui, w, ShowUnit);
                Drain(ui, w);
                Assert.False(BindingOf(ui, doc, Lbl)!.ShowUnit);
                Assert.Equal(depth + 1, Depth(ui, doc));

                SelectElements(ui, w, doc, Cht);
                PickBinding(ui, w, "cpu.clock.ghz");
                Assert.Equal("cpu.clock.ghz", BindingOf(ui, doc, Cht)!.Key);
                Assert.Null(ui.Invoke(() => EditorE2EKit.FindById(w, ShowUnit)));
                depth = Depth(ui, doc);
                CommitMax(ui, w, "250");
                Assert.Equal(250, BindingOf(ui, doc, Cht)!.Max);
                Assert.Equal(depth + 1, Depth(ui, doc));

                var savedLabel = BindingOf(ui, doc, Lbl)!;
                var savedChart = BindingOf(ui, doc, Cht)!;
                var path = Path.Combine(dir, "e18.otheme");
                EditorE2EKit.SaveTo(ui, w, path);

                var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
                try
                {
                    Assert.NotSame(doc, doc2);
                    AssertSameBinding(savedLabel, BindingOf(ui, doc2, Lbl));
                    AssertSameBinding(savedChart, BindingOf(ui, doc2, Cht));
                    Drain(ui, w2);
                    SelectElements(ui, w2, doc2, Lbl);
                    Assert.Equal("cpu.model", SelectedKey(ui, w2));
                    Assert.False(ui.Invoke(() => Assert.IsType<CheckBox>(EditorE2EKit.FindById(w2, ShowUnit)).IsChecked == true));
                    SelectElements(ui, w2, doc2, Cht);
                    Assert.Equal("cpu.clock.ghz", SelectedKey(ui, w2));
                    Assert.Equal("250", ui.Invoke(() => Assert.IsType<TextBox>(EditorE2EKit.FindById(w2, MaxField)).Text));
                    EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E18-window-reopen.png"));
                }
                finally
                {
                    EditorE2EKit.CloseAll(ui, null, w2);
                }
            });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
