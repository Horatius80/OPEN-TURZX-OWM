// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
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

// T533 (S50 E23): preview with sample data through the real EditorWindow: sample panel, sliders, clock,
// sample-data toggle and the preview window. OLD behaviour: ThemeStudio MainWindow.Toolbar.cs OnPreviewClick,
// PreviewWindow.cs, MainViewModel.Sample.cs (SamplePanelCmd, SampleSliderChanged). Sample values are preview-only.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E23PreviewSampleE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private const int Width = 320, Height = 240;

    private static EditorDocument Fixture()
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E23", Canvas = new OpenCanvas { Width = Width, Height = Height }, Background = "#FF101010" }, new FixedClock());
        Add("label", 10, 10, "cpu.clock.ghz");
        Add("label", 10, 90, "cpu.load");
        var time = (OpenDateTimeElement)ElementFactory.Create(doc, "datetime")!;
        time.X = 10; time.Y = 170; time.Visible = true; time.Pattern = "HH:mm:ss"; time.Width = 0;
        doc.Execute(new AddElementCommand(time));
        return doc;

        void Add(string kind, int x, int y, string key)
        {
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
            el.X = x; el.Y = y; el.Visible = true;
            el.Binding = new OpenBinding { Key = key, Sub = string.Empty, Min = 0, Max = 100 };
            doc.Execute(new AddElementCommand(el));
        }
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E23"), name);
    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static T Find<T>(Window w, string id) where T : FrameworkElement =>
        (T)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException($"AutomationId '{id}' not found."));

    private static string Text(UiSession ui, Window w, string id) => ui.Invoke(() => Find<TextBlock>(w, id).Text);

    // Click-wired ToggleButtons: UIA Toggle does not raise Click, so raise it (as E07/E10 do).
    private static void Click(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() =>
        {
            Find<ToggleButton>(w, id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Drain(w);
            return true;
        });

    private static IRangeValueProvider Range(Window w, string key) =>
        (IRangeValueProvider)UIElementAutomationPeer.CreatePeerForElement(Find<Slider>(w, "Edt.Sample.Slider." + key))!
            .GetPattern(PatternInterface.RangeValue)!;

    private static PreviewWindow OpenPreview(UiSession ui, EditorWindow w)
    {
        EditorE2EKit.Invoke(ui, w, "Edt.Tb.Data.Preview");
        return ui.Invoke(() =>
        {
            Drain(w);
            return Assert.Single(w.OwnedWindows.OfType<PreviewWindow>());
        });
    }

    private static uint[] Pixels(BitmapSource src)
    {
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        var px = new uint[bgra.PixelWidth * bgra.PixelHeight];
        bgra.CopyPixels(px, bgra.PixelWidth * 4, 0);
        return px;
    }

    private static void WritePng(BitmapSource src, string name)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var fs = File.Create(Shot(name));
        enc.Save(fs);
    }

    // Native frame of the preview window (not a scaled element render), also written as PNG evidence.
    private static uint[] Frame(UiSession ui, PreviewWindow preview, string name) =>
        ui.Invoke(() =>
        {
            preview.Refresh();
            var src = preview.LastFrame!;
            Assert.Equal((Width, Height), (src.PixelWidth, src.PixelHeight));
            WritePng(src, name);
            return Pixels(src);
        });

    private static uint[] Canvas(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            Drain(w);
            var src = (BitmapSource)Find<Image>(w, "Edt.Canvas").Source;
            WritePng(src, name);
            return Pixels(src);
        });

    // Pixels of one horizontal element band (fixture elements sit at y = 10, 90 and 170).
    private static uint[] Band(uint[] frame, int top) => frame.Skip(top * Width).Take(70 * Width).ToArray();

    private static void AssertDrawn(uint[] band) => Assert.True(band.Distinct().Count() > 1, "Element band is a flat colour.");

    [Fact]
    public void E23_SamplePanel_And_Preview_Show_Theme_Sized_NonBlack_Frame()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            Assert.False(ui.Invoke(() => Find<FrameworkElement>(w, "Edt.Sample.Panel").IsVisible));
            Click(ui, w, "Edt.Tb.Data.SamplePanel");
            Assert.True(ui.Invoke(() => Find<FrameworkElement>(w, "Edt.Sample.Panel").IsVisible));
            Assert.Equal(true, ui.Invoke(() => Find<ToggleButton>(w, "Edt.Tb.Data.SamplePanel").IsChecked));
            Assert.Equal((0d, 6d, 4.2), ui.Invoke(() => { var r = Range(w, "CPUCLOCK_G"); return (r.Minimum, r.Maximum, r.Value); }));
            Assert.Equal((0d, 100d, 37d), ui.Invoke(() => { var r = Range(w, "CPULOAD"); return (r.Minimum, r.Maximum, r.Value); }));
            Assert.Equal("2020-12-31 12:00:00", ui.Invoke(() => Find<TextBox>(w, "Edt.Sample.Clock").Text));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("e23-window-panel.png"));

            var preview = OpenPreview(ui, w);
            var image = ui.Invoke(() => Find<Image>(preview, "Edt.Preview.Image"));
            var frame = Frame(ui, preview, "e23-preview-default.png");
            Assert.Contains(frame, p => (p & 0x00FFFFFF) != 0);
            AssertDrawn(Band(frame, 10));
            AssertDrawn(Band(frame, 90));
            AssertDrawn(Band(frame, 170));
            EditorE2EKit.CapturePng(ui, image, Shot("e23-preview-image-element.png"));
            Assert.True(File.Exists(Shot("e23-window-panel.png")) && File.Exists(Shot("e23-preview-image-element.png")));
        }
        finally { EditorE2EKit.CloseAll(ui, opener); }
    }

    // RED (T550+): SamplePanel overrides by legacy id (CPULOAD), the renderer reads the binding key (cpu.load).
    [Fact]
    public void E23_Slider_Change_Updates_Preview_And_Canvas_Pixels()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            Click(ui, w, "Edt.Tb.Data.SamplePanel");
            var preview = OpenPreview(ui, w);
            var before = Frame(ui, preview, "e23-slider-before.png");
            var canvasBefore = Canvas(ui, w, "e23-canvas-before.png");
            var valueBefore = Text(ui, w, "Edt.Sample.Value.CPULOAD");

            // Single dispatcher call: no timer tick can interleave, so the frame delta is the editor's push.
            var pushed = ui.Invoke(() => { var n = preview.FrameCount; Range(w, "CPULOAD").SetValue(80); return preview.FrameCount - n; });
            Assert.True(pushed >= 1, "A slider change did not re-render the open preview.");
            Assert.Equal("37 %", valueBefore);
            Assert.Equal("80 %", Text(ui, w, "Edt.Sample.Value.CPULOAD"));
            var after = Frame(ui, preview, "e23-slider-after.png");
            Assert.False(Band(before, 90).SequenceEqual(Band(after, 90)), "CPULOAD slider did not change its preview pixels.");
            Assert.Equal(Band(before, 10), Band(after, 10));
            var canvasAfter = Canvas(ui, w, "e23-canvas-after.png");
            Assert.False(canvasBefore.SequenceEqual(canvasAfter), "CPULOAD slider did not change the canvas.");

        }
        finally { EditorE2EKit.CloseAll(ui, opener); }
    }

    [Fact]
    public void E23_Clock_Change_Updates_Preview_Pixels()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            Click(ui, w, "Edt.Tb.Data.SamplePanel");
            var preview = OpenPreview(ui, w);
            var after = Frame(ui, preview, "e23-clock-before.png");
            var clockPushed = ui.Invoke(() =>
            {
                var n = preview.FrameCount;
                Find<TextBox>(w, "Edt.Sample.Clock").Text = "2020-12-31 12:34:56";
                return preview.FrameCount - n;
            });
            Assert.True(clockPushed >= 1, "A sample clock change did not re-render the open preview.");
            Assert.Equal("12:34:56", Text(ui, w, "Edt.Sample.ClockPreview"));
            var clocked = Frame(ui, preview, "e23-clock-after.png");
            Assert.False(Band(after, 170).SequenceEqual(Band(clocked, 170)), "Sample clock did not change the time element.");
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("e23-window-slider.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener); }
    }

    [Fact]
    public void E23_SampleData_Toggle_Hides_And_Restores_Canvas_Data()
    {
        using var ui = new UiSession();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        try
        {
            Assert.True(ui.Invoke(() => EditorE2EKit.Vm(w).SampleData));
            var on = Canvas(ui, w, "e23-sampledata-on.png");
            AssertDrawn(Band(on, 90));

            Click(ui, w, "Edt.Tb.Data.SampleToggle");
            Assert.False(ui.Invoke(() => EditorE2EKit.Vm(w).SampleData));
            Assert.Equal(false, ui.Invoke(() => Find<ToggleButton>(w, "Edt.Tb.Data.SampleToggle").IsChecked));
            var off = Canvas(ui, w, "e23-sampledata-off.png");
            Assert.False(Band(on, 90).SequenceEqual(Band(off, 90)), "Sample data OFF renders the same data as ON.");

            Click(ui, w, "Edt.Tb.Data.SampleToggle");
            Assert.True(ui.Invoke(() => EditorE2EKit.Vm(w).SampleData));
            Assert.Equal(on, Canvas(ui, w, "e23-sampledata-on-again.png"));
        }
        finally { EditorE2EKit.CloseAll(ui, opener); }
    }

    [Fact]
    public void E23_Save_Reopen_Keeps_Theme_And_No_Sample_Overrides()
    {
        using var ui = new UiSession();
        var dir = EditorE2EKit.TempDir();
        var (w, opener) = EditorE2EKit.OpenEditor(ui, Fixture());
        EditorWindow? reopened = null;
        try
        {
            var clean = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "a")).FullName, "e23.otheme");
            var sampled = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "b")).FullName, "e23.otheme");
            var preview = OpenPreview(ui, w);
            var defaults = Frame(ui, preview, "e23-save-default.png");
            EditorE2EKit.SaveTo(ui, w, clean);

            Click(ui, w, "Edt.Tb.Data.SamplePanel");
            ui.Invoke(() => { Range(w, "CPULOAD").SetValue(80); return true; });
            EditorE2EKit.SetValue(ui, w, "Edt.Sample.Clock", "2020-12-31 12:34:56");
            Assert.False(defaults.SequenceEqual(Frame(ui, preview, "e23-save-sampled.png")), "Overrides had no effect before saving.");
            EditorE2EKit.SaveTo(ui, w, sampled);
            Assert.Equal(File.ReadAllBytes(clean), File.ReadAllBytes(sampled));

            (reopened, var doc) = EditorE2EKit.ReopenAndLoad(ui, sampled);
            Assert.Equal(3, doc.Elements.Count);
            Assert.Equal(new[] { "cpu.clock.ghz", "cpu.load" }, doc.Elements.Take(2).Select(e => e.Binding!.Key));
            Click(ui, reopened, "Edt.Tb.Data.SamplePanel");
            Assert.Equal(37d, ui.Invoke(() => Range(reopened, "CPULOAD").Value));
            Assert.Equal("2020-12-31 12:00:00", ui.Invoke(() => Find<TextBox>(reopened, "Edt.Sample.Clock").Text));
            Assert.Equal(defaults, Frame(ui, OpenPreview(ui, reopened), "e23-reopened-preview.png"));
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener, reopened);
            Directory.Delete(dir, true);
        }
    }
}
