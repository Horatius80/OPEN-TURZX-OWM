// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T526 (S50 E16): x/y/size/text/colour/font edits on the real EditorWindow properties pane; Enter commits (one undo step),
// Esc reverts (no undo step), the saved file reopens with equal values.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E16PropertiesEditE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private const string Lbl = "lbl";
    private const string Cht = "cht";

    private static EditorDocument NewDoc()
    {
        var label = (OpenLabelElement)(OpenThemeLoader.CreateDefault("label", Lbl) ?? throw new InvalidOperationException("no label default"));
        label.X = 20;
        label.Y = 20;
        label.Text = "Before";
        var chart = (OpenChartElement)(OpenThemeLoader.CreateDefault("chart", Cht) ?? throw new InvalidOperationException("no chart default"));
        chart.X = 40;
        chart.Y = 100;
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E16",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = new OpenElement[] { label, chart },
        }, new FixedClock());
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E16"), name);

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

    private static void Pick(UiSession ui, EditorWindow w, EditorDocument doc, string id)
    {
        Do(ui, w, () =>
        {
            var list = (ListBox)EditorE2EKit.FindById(w, "Edt.Layers")!;
            list.UnselectAll();
            list.Items.OfType<ListBoxItem>().Single(i => (string)i.Tag == id).IsSelected = true;
        });
        Assert.Equal(new[] { id }, ui.Invoke(() => doc.Selection.Ids.ToArray()));
    }

    private static T Need<T>(EditorWindow w, string id) where T : FrameworkElement =>
        Assert.IsType<T>(EditorE2EKit.FindById(w, id));

    private static string FieldText(UiSession ui, EditorWindow w, string field) =>
        ui.Invoke(() => Need<TextBox>(w, "Edt.Prop." + field).Text);

    private static void Key_(UiSession ui, EditorWindow w, string field, Key key) => Do(ui, w, () =>
    {
        var tb = Need<TextBox>(w, "Edt.Prop." + field);
        tb.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(tb) ?? throw new InvalidOperationException("no PresentationSource"), 0, key)
        { RoutedEvent = UIElement.KeyDownEvent });
    });

    private static void Type(UiSession ui, EditorWindow w, string field, string value)
    {
        EditorE2EKit.SetValue(ui, w, "Edt.Prop." + field, value);
        Drain(ui, w);
    }

    private static int Depth(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.UndoDepth);

    private static void Enter(UiSession ui, EditorWindow w, EditorDocument doc, string field, string value)
    {
        int before = Depth(ui, doc);
        Type(ui, w, field, value);
        Key_(ui, w, field, Key.Enter);
        Assert.Equal(before + 1, Depth(ui, doc));
        Assert.Equal(value, FieldText(ui, w, field));
    }

    private static void Escape(UiSession ui, EditorWindow w, EditorDocument doc, string field, string draft, Func<object> model)
    {
        int depth = Depth(ui, doc);
        string shown = FieldText(ui, w, field);
        var value = ui.Invoke(model);
        Type(ui, w, field, draft);
        Assert.Equal(draft, FieldText(ui, w, field));
        Key_(ui, w, field, Key.Escape);
        Assert.Equal(shown, FieldText(ui, w, field));
        Assert.Equal(value, ui.Invoke(model));
        Assert.Equal(depth, Depth(ui, doc));
        Assert.False(ui.Invoke(() => doc.History.CanRedo), "Esc must not leave a redo entry.");
    }

    private static OpenLabelElement Label(EditorDocument d) => (OpenLabelElement)d.Find(Lbl)!;

    private static OpenChartElement Chart(EditorDocument d) => (OpenChartElement)d.Find(Cht)!;

    private static FontPickerControl Picker(EditorWindow w) =>
        Assert.IsType<FontPickerControl>(Need<Border>(w, "Edt.Prop.font").Child);

    private static void SetFontSize(UiSession ui, EditorWindow w, string size) => Do(ui, w, () =>
    {
        var box = Assert.IsType<TextBox>(Picker(w).FindName("SizeBox"));
        box.Text = size;
        box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, box)); // binding is UpdateSourceTrigger=LostFocus
    });

    private static string SetFontFamily(UiSession ui, EditorWindow w, string current)
    {
        string picked = "";
        Do(ui, w, () =>
        {
            var combo = Assert.IsType<ComboBox>(Picker(w).FindName("Combo"));
            var item = combo.Items.OfType<FontPickerControl.FontItem>()
                .First(f => !string.Equals(f.Name, current, StringComparison.OrdinalIgnoreCase));
            picked = item.Name;
            combo.SelectedItem = item;
        });
        return picked;
    }

    private static void SetFill(UiSession ui, EditorWindow w, Color colour) => Do(ui, w, () =>
    {
        var picker = Need<ColorPickerControl>(w, "Edt.Prop.fillColor");
        Assert.True(picker.IsLoaded, "colour picker not loaded");
        picker.Value = colour;
    });

    // Canvas pixels, painted through a VisualBrush so that the canvas layout offset does not shift it out of the bitmap.
    private static byte[] CanvasPng(UiSession ui, EditorWindow w, string path) => ui.Invoke(() =>
    {
        var canvas = EditorE2EKit.FindById(w, "Edt.Canvas")!;
        int width = (int)Math.Ceiling(canvas.ActualWidth), height = (int)Math.Ceiling(canvas.ActualHeight);
        Assert.True(width > 0 && height > 0, $"zero-size canvas {width}x{height}");
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(canvas), null, new Rect(0, 0, width, height));
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        File.WriteAllBytes(path, ms.ToArray());
        return ms.ToArray();
    });

    [Fact]
    public void E16_XY_Enter_Commits_One_Undo_Step_Each() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Lbl);
        Assert.NotNull(ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Props")));
        var canvasBefore = CanvasPng(ui, w, Shot("E16-canvas-before-xy.png"));
        Enter(ui, w, doc, "x", "150");
        Assert.Equal((150, 20), ui.Invoke(() => (Label(doc).X, Label(doc).Y)));
        Enter(ui, w, doc, "y", "90");
        Assert.Equal((150, 90), ui.Invoke(() => (Label(doc).X, Label(doc).Y)));
        Assert.False(canvasBefore.SequenceEqual(CanvasPng(ui, w, Shot("E16-canvas-after-xy.png"))), "canvas did not move the label");
    });

    [Fact]
    public void E16_Text_Enter_Commits_And_Escape_Reverts() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Lbl);
        Enter(ui, w, doc, "text", "After");
        Assert.Equal("After", ui.Invoke(() => Label(doc).Text));
        Do(ui, w, () => doc.Selection.Clear());
        Pick(ui, w, doc, Lbl);
        Escape(ui, w, doc, "text", "Draft", () => Label(doc).Text);
    });

    [Fact]
    public void E16_Position_And_Size_Escape_Reverts() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Cht);
        Escape(ui, w, doc, "x", "200", () => Chart(doc).X);
        Escape(ui, w, doc, "y", "200", () => Chart(doc).Y);
        Escape(ui, w, doc, "width", "77", () => Chart(doc).Width);
        Escape(ui, w, doc, "height", "33", () => Chart(doc).Height);
    });

    [Fact]
    public void E16_Width_Height_Enter_Commits() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Cht);
        Enter(ui, w, doc, "width", "120");
        Assert.Equal(120, ui.Invoke(() => Chart(doc).Width));
        Enter(ui, w, doc, "height", "60");
        Assert.Equal(60, ui.Invoke(() => Chart(doc).Height));
    });

    [Fact]
    public void E16_Text_LostKeyboardFocus_Commits() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Lbl);
        int before = Depth(ui, doc);
        Type(ui, w, "text", "Blurred");
        Do(ui, w, () =>
        {
            var tb = Need<TextBox>(w, "Edt.Prop.text");
            tb.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, tb, null)
            { RoutedEvent = UIElement.LostKeyboardFocusEvent });
        });
        Assert.Equal("Blurred", ui.Invoke(() => Label(doc).Text));
        Assert.Equal(before + 1, Depth(ui, doc));
    });

    [Fact]
    public void E16_Colour_Sets_Model_One_Undo_Step() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Cht);
        int before = Depth(ui, doc);
        SetFill(ui, w, Color.FromRgb(0x12, 0xAB, 0x34));
        Assert.Equal("#12AB34", ui.Invoke(() => Chart(doc).FillColor));
        Assert.Equal(before + 1, Depth(ui, doc));
    });

    [Fact]
    public void E16_Font_Size_And_Family_Set_Model_One_Undo_Step_Each() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Lbl);
        var canvasBefore = CanvasPng(ui, w, Shot("E16-canvas-before-font.png"));
        int before = Depth(ui, doc);
        SetFontSize(ui, w, "40");
        Assert.Equal(40, ui.Invoke(() => Label(doc).Font.Size));
        Assert.Equal(before + 1, Depth(ui, doc));
        Assert.False(canvasBefore.SequenceEqual(CanvasPng(ui, w, Shot("E16-canvas-after-font.png"))), "canvas did not resize the text");
        string family = SetFontFamily(ui, w, ui.Invoke(() => Label(doc).Font.Family));
        Assert.Equal(family, ui.Invoke(() => Label(doc).Font.Family));
        Assert.Equal(before + 2, Depth(ui, doc));
    });

    [Fact]
    public void E16_Save_Reopen_Keeps_Edited_Values() => WithEditor((ui, w, doc) =>
    {
        var dir = EditorE2EKit.TempDir();
        EditorWindow? reopened = null;
        try
        {
            Pick(ui, w, doc, Lbl);
            Enter(ui, w, doc, "x", "150");
            Enter(ui, w, doc, "y", "90");
            Enter(ui, w, doc, "text", "Saved");
            SetFontSize(ui, w, "32");
            string family = SetFontFamily(ui, w, ui.Invoke(() => Label(doc).Font.Family));
            Pick(ui, w, doc, Cht);
            Enter(ui, w, doc, "width", "120");
            Enter(ui, w, doc, "height", "60");
            SetFill(ui, w, Color.FromRgb(0x12, 0xAB, 0x34));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("E16-edited-window.png"));
            var path = Path.Combine(dir, "e16.otheme");
            EditorE2EKit.SaveTo(ui, w, path);

            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            reopened = w2;
            Drain(ui, w2);
            ui.Invoke(() =>
            {
                var l = Label(doc2);
                Assert.Equal((150, 90, "Saved", 32, family), (l.X, l.Y, l.Text, l.Font.Size, l.Font.Family));
                var c = Chart(doc2);
                Assert.Equal((40, 100, 120, 60, "#12AB34"), (c.X, c.Y, c.Width, c.Height, c.FillColor));
                return true;
            });
            Pick(ui, w2, doc2, Lbl);
            Assert.Equal("150", FieldText(ui, w2, "x"));
            Assert.Equal("90", FieldText(ui, w2, "y"));
            Assert.Equal("Saved", FieldText(ui, w2, "text"));
            EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E16-reopen-window.png"));
            CanvasPng(ui, w2, Shot("E16-reopen-canvas.png"));
        }
        finally
        {
            if (reopened is not null) EditorE2EKit.CloseAll(ui, null, reopened);
            Directory.Delete(dir, true);
        }
    });
}
