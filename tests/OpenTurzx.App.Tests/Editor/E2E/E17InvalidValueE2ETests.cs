// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T527 (S50 E17): out-of-range and unparsable values on the real EditorWindow properties pane (position, bar, chart).
// Clamp / no-extra-undo / save+reopen facts are green; the S50 "message text with min/max" facts are E2E-RED.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E17InvalidValueE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private const string Lbl = "lbl";
    private const string Cht = "cht";
    private const string Bar = "bar";

    private static EditorDocument NewDoc()
    {
        var label = (OpenLabelElement)(OpenThemeLoader.CreateDefault("label", Lbl) ?? throw new InvalidOperationException("no label default"));
        label.X = 20;
        label.Y = 20;
        label.Text = "Before";
        var chart = (OpenChartElement)(OpenThemeLoader.CreateDefault("chart", Cht) ?? throw new InvalidOperationException("no chart default"));
        chart.X = 40;
        chart.Y = 100;
        chart.Binding = new OpenBinding { Key = "CPUCLOCK_G", Sub = "", Min = 0, Max = 100 };
        var bar = (OpenBarElement)(OpenThemeLoader.CreateDefault("bar", Bar) ?? throw new InvalidOperationException("no bar default"));
        bar.X = 40;
        bar.Y = 60;
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "E2E17",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = new OpenElement[] { label, chart, bar },
        }, new FixedClock());
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E17"), name);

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

    private static string StatusMessage(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => Need<TextBlock>(w, "Edt.Status.Message").Text);

    /// <summary>Types into a property box through the Value pattern and commits with a routed Enter.</summary>
    private static void Commit(UiSession ui, EditorWindow w, string field, string value)
    {
        EditorE2EKit.SetValue(ui, w, "Edt.Prop." + field, value);
        Drain(ui, w);
        Do(ui, w, () =>
        {
            var tb = Need<TextBox>(w, "Edt.Prop." + field);
            tb.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(tb) ?? throw new InvalidOperationException("no PresentationSource"), 0, Key.Enter)
            { RoutedEvent = UIElement.KeyDownEvent });
        });
    }

    private static int Depth(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.UndoDepth);

    private static OpenLabelElement Label(EditorDocument d) => (OpenLabelElement)d.Find(Lbl)!;

    private static OpenChartElement Chart(EditorDocument d) => (OpenChartElement)d.Find(Cht)!;

    private static OpenBarElement BarEl(EditorDocument d) => (OpenBarElement)d.Find(Bar)!;

    private static double X(EditorDocument d) => Label(d).X;

    private static double Y(EditorDocument d) => Label(d).Y;

    private static double Radius(EditorDocument d) => BarEl(d).CornerRadius;

    private static double Max(EditorDocument d) => Convert.ToDouble(Chart(d).Binding!.Max, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>One out-of-range commit: model and box show the clamped value, exactly one undo step restores the old one.</summary>
    private static void AssertClampsInOneStep(string element, string field, string typed, int clamped, Func<EditorDocument, double> model) =>
        WithEditor((ui, w, doc) =>
        {
            Pick(ui, w, doc, element);
            double before = ui.Invoke(() => model(doc));
            string shownBefore = FieldText(ui, w, field);
            Assert.Equal(0, Depth(ui, doc));
            Assert.NotEqual(clamped, before);

            Commit(ui, w, field, typed);

            Assert.Equal(clamped, ui.Invoke(() => model(doc)));
            Assert.Equal(clamped.ToString(System.Globalization.CultureInfo.InvariantCulture), FieldText(ui, w, field));
            Assert.Equal(1, Depth(ui, doc));

            // The same out-of-range input again clamps to the current value: no extra undo step.
            Commit(ui, w, field, typed);
            Assert.Equal(clamped.ToString(System.Globalization.CultureInfo.InvariantCulture), FieldText(ui, w, field));
            Assert.Equal(1, Depth(ui, doc));

            Do(ui, w, () => doc.History.Undo());
            Assert.Equal(before, ui.Invoke(() => model(doc)));
            Assert.False(ui.Invoke(() => doc.History.CanUndo), "A clamp must leave exactly one undo step.");
            Assert.False(string.IsNullOrEmpty(shownBefore));
        });

    [Fact]
    public void E17_X_OverRange_Clamps_To_32767_One_Undo_Step() => AssertClampsInOneStep(Lbl, "x", "70000", 32767, X);

    [Fact]
    public void E17_X_UnderRange_Clamps_To_Min() => AssertClampsInOneStep(Lbl, "x", "-50000", -32768, X);

    [Fact]
    public void E17_Y_Negative_Clamps_To_Min() => AssertClampsInOneStep(Lbl, "y", "-99999", -32768, Y);

    [Fact]
    public void E17_Y_OverRange_Clamps_To_Max() => AssertClampsInOneStep(Lbl, "y", "99999", 32767, Y);

    [Fact]
    public void E17_Bar_CornerRadius_OverHalfThickness_Clamps_To_Half() => AssertClampsInOneStep(Bar, "cornerRadius", "500", 15, Radius);

    [Fact]
    public void E17_Chart_BindingMax_Zero_Clamps_To_One() => AssertClampsInOneStep(Cht, "binding.max", "0", 1, Max);

    [Fact]
    public void E17_NonNumeric_X_Keeps_Value_No_Command_Status_Message() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Lbl);
        Assert.NotEqual("Invalid value.", StatusMessage(ui, w));

        Commit(ui, w, "x", "12a");

        Assert.Equal(20, ui.Invoke(() => X(doc)));
        Assert.Equal("20", FieldText(ui, w, "x"));
        Assert.Equal(0, Depth(ui, doc));
        Assert.Equal("Invalid value.", StatusMessage(ui, w));
        EditorE2EKit.CaptureWindowPng(ui, w, Shot("E17-nonnumeric-window.png"));
    });

    /// <summary>S50 E17 S: an out-of-range value is clamped AND reported with the safe range (old app: val.range min, max).</summary>
    private static void AssertRangeMessage(string element, string field, string typed, int min, int max, string shot) =>
        WithEditor((ui, w, doc) =>
        {
            Pick(ui, w, doc, element);
            Commit(ui, w, field, typed);
            EditorE2EKit.CaptureWindowPng(ui, w, Shot(shot));

            string message = StatusMessage(ui, w);
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Contains(min.ToString(culture), message, StringComparison.Ordinal);
            Assert.Contains(max.ToString(culture), message, StringComparison.Ordinal);
        });

    [Fact]
    public void E17_Position_OverRange_Message_Names_Safe_Range() =>
        AssertRangeMessage(Lbl, "x", "70000", -32768, 32767, "E17-clamped-window.png");

    [Fact]
    public void E17_Bar_OverRange_Message_Names_Safe_Range() =>
        AssertRangeMessage(Bar, "cornerRadius", "500", 0, 15, "E17-bar-clamped-window.png");

    [Fact]
    public void E17_Chart_OverRange_Message_Names_Safe_Range() =>
        AssertRangeMessage(Cht, "binding.max", "0", 1, int.MaxValue, "E17-chart-clamped-window.png");

    [Fact]
    public void E17_Save_Reopen_Keeps_Clamped_Values() => WithEditor((ui, w, doc) =>
    {
        Pick(ui, w, doc, Lbl);
        Commit(ui, w, "x", "70000");
        Commit(ui, w, "y", "-99999");
        Pick(ui, w, doc, Bar);
        Commit(ui, w, "cornerRadius", "500");
        Pick(ui, w, doc, Cht);
        Commit(ui, w, "binding.max", "0");

        var dir = EditorE2EKit.TempDir();
        try
        {
            string path = Path.Combine(dir, "e17.otheme");
            EditorE2EKit.SaveTo(ui, w, path);
            Assert.True(File.Exists(path), "Save As must write the file.");

            var (w2, reopened) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                Drain(ui, w2);
                Assert.NotSame(doc, reopened);
                Assert.Equal(32767, ui.Invoke(() => X(reopened)));
                Assert.Equal(-32768, ui.Invoke(() => Y(reopened)));
                Assert.Equal(15, ui.Invoke(() => Radius(reopened)));
                Assert.Equal(1, ui.Invoke(() => Max(reopened)));
                EditorE2EKit.CaptureWindowPng(ui, w2, Shot("E17-reopen-window.png"));
            }
            finally
            {
                ui.Invoke(() => { w2.Close(); return true; });
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });
}
