// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// P12 CEO screenshot review RED (work\shots\p12): (1) sample-panel value text clipped at 300 px,
// (2) preview frame shown at the wrong aspect with non-background letterbox. Measured values go into the assert messages.
[Collection("Views")]
public sealed class P12LayoutRedTests
{
    private const string PanelId = "Edt.Sample.Panel";
    private const string ToggleId = "Edt.Tb.Data.SamplePanel"; // T52: panel button split from the data toggle
    private const string ValuePrefix = "Edt.Sample.Value.";

    private static readonly string[] NumericKeys =
    {
        "CPUTEMP", "CPUCLOCK", "CPUCLOCK_G", "CPULOAD", "CPUPWR", "CPUFAN", "CPUVOLTAGE", "WATERPUMP", "CASEFAN1", "CASEFAN2",
        "GPUTEMP", "GPUCLOCK", "GPUCLOCK_G", "GPULOAD", "GPUPWR", "GPUFAN", "GPUVOLTAGE", "GPURAM", "GPURAMLOAD", "GPURAMTOTAL",
        "FPS", "RAMLOAD", "RAM", "RAMVALID", "RAMTOTAL", "RAM_GB", "RAMVALID_GB", "RAMTOTAL_GB", "DRVLOAD", "HDDTEMP",
        "HDDUSED", "UPSPEED", "DOWNDSPEED", "Volume",
    };

    [Fact]
    public void SampleValues_NotClipped_AndInsidePanel_DefaultLanguage()
    {
        AssertSampleValuesFit(null);
    }

    [Fact]
    public void SampleValues_NotClipped_AndInsidePanel_German()
    {
        AssertSampleValuesFit("de");
    }

    [Fact]
    public void Preview_1920x480_FrameAspectAndLetterboxMatchWindowBackground()
    {
        AssertPreviewAspect(1920, 480);
    }

    [Fact]
    public void Preview_480x1920_FrameAspectAndLetterboxMatchWindowBackground()
    {
        AssertPreviewAspect(480, 1920);
    }

    private static void AssertSampleValuesFit(string? tag)
    {
        using var ui = UiSession.OnApplicationThread();
        EditorWindow window = OpenWindow(ui, 1920, 480, tag);
        ui.Invoke(() => { ClickButton(window, ToggleId); return true; });

        var failures = new List<string>();
        int checkedRows = ui.Invoke(() =>
        {
            FrameworkElement panel = Find(window, PanelId) ?? throw new InvalidOperationException("Edt.Sample.Panel not found.");
            panel.UpdateLayout();
            ScrollViewer sv = panel as ScrollViewer
                ?? Descendants(panel).OfType<ScrollViewer>().FirstOrDefault()
                ?? Ancestors(panel).OfType<ScrollViewer>().FirstOrDefault()
                ?? throw new InvalidOperationException("No ScrollViewer for sample panel.");
            sv.UpdateLayout();
            if (sv.ExtentWidth > sv.ViewportWidth + 0.5)
            {
                failures.Add($"ScrollViewer horizontal overflow: extent={sv.ExtentWidth:F1} viewport={sv.ViewportWidth:F1} vsb={sv.ComputedVerticalScrollBarVisibility}");
            }
            ScrollBar? vbar = sv.Template.FindName("PART_VerticalScrollBar", sv) as ScrollBar;
            bool vsbShown = sv.ComputedVerticalScrollBarVisibility == Visibility.Visible && vbar is { ActualWidth: > 0 };
            double limit = sv.ViewportWidth - (vsbShown ? vbar!.ActualWidth : 0);
            double panelRight = panel.ActualWidth - ((panel as Control)?.Padding.Right ?? 0)
                                - ((panel as ContentControl)?.Content is Border b ? b.Padding.Right : 0);
            int n = 0;
            foreach (string key in NumericKeys)
            {
                FrameworkElement? value = Find(window, ValuePrefix + key);
                if (value is null)
                {
                    failures.Add($"{key}: value element missing");
                    continue;
                }
                n++;
                value.UpdateLayout();
                double desired = value.DesiredSize.Width;
                double actual = value.ActualWidth;
                Point origin = value.TransformToAncestor(panel).Transform(new Point(0, 0));
                double right = origin.X + actual;
                double natural = 0;
                if (value is TextBlock ntb)
                {
                    ntb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    natural = ntb.DesiredSize.Width;
                    value.InvalidateMeasure();
                    value.UpdateLayout();
                }
                double svRight = value.TransformToAncestor(sv).TransformBounds(new Rect(0, 0, actual, value.ActualHeight)).Right;
                if (desired > actual + 0.5 || right > panelRight + 0.5 || svRight > limit + 0.5 || natural > actual + 0.5)
                {
                    failures.Add($"{key}: desired={desired:F1} actual={actual:F1} right={right:F1} contentRight={panelRight:F1} svRight={svRight:F1} natural={natural:F1} limit={limit:F1} viewport={sv.ViewportWidth:F1} vbarW={vbar?.ActualWidth:F1} vsb={sv.ComputedVerticalScrollBarVisibility} text='{TextOf(value)}'");
                }
            }
            return n;
        });

        Assert.Equal(NumericKeys.Length, checkedRows);
        Assert.True(failures.Count == 0, "SampleValues clipped (" + (tag ?? "default") + "): " + string.Join(" || ", failures));
    }

    private static void AssertPreviewAspect(int canvasW, int canvasH)
    {
        using var ui = UiSession.OnApplicationThread();
        EditorWindow editor = OpenWindow(ui, canvasW, canvasH, null);
        UiNavigation.InvokeControl(ui, editor, "Edt.Tb.Data.Preview");
        var preview = (PreviewWindow)ui.Invoke(() => editor.OwnedWindows.OfType<Window>().First(x => x is PreviewWindow));
        try
        {
            ui.Invoke(() =>
            {
                preview.Left = -32000;
                preview.Top = -32000;
                preview.Refresh();
                preview.UpdateLayout();
                preview.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                preview.UpdateLayout();
                return true;
            });

            (bool hasFrame, int fw, int fh) = ui.Invoke(() => preview.LastFrame is { } f ? (true, f.PixelWidth, f.PixelHeight) : (false, 0, 0));
            Assert.True(hasFrame, "PreviewWindow.LastFrame is null after Refresh.");
            Assert.Equal((canvasW, canvasH), (fw, fh));

            var snap = ui.Invoke(() =>
            {
                Image img = (Image)(Find(preview, "Edt.Preview.Image") ?? throw new InvalidOperationException("Edt.Preview.Image not found."));
                preview.UpdateLayout();
                preview.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                preview.UpdateLayout();
                int w = (int)Math.Round(preview.ActualWidth);
                int h = (int)Math.Round(preview.ActualHeight);
                Rect shown = img.TransformToAncestor(preview).TransformBounds(new Rect(img.RenderSize));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(preview);
                var buf = new byte[w * h * 4];
                rtb.CopyPixels(buf, w * 4, 0);
                return (W: w, H: h, Buf: buf, Shown: shown);
            });

            var ic = System.Globalization.CultureInfo.InvariantCulture;
            double expectedRatio = (double)canvasW / canvasH;
            double shownRatio = snap.Shown.Width / snap.Shown.Height;
            string info = string.Create(ic, $"frame {fw}x{fh}; image rendered {snap.Shown.Width:F1}x{snap.Shown.Height:F1} at ({snap.Shown.Left:F1},{snap.Shown.Top:F1}) in window {snap.W}x{snap.H}; ratio {shownRatio:F4} expected {expectedRatio:F4}.");
            Assert.True(Math.Abs(shownRatio / expectedRatio - 1) <= 0.01, "Preview image aspect mismatch: " + info);

            var bad = new List<string>();
            foreach (var (name, x, y) in new[] { ("TL", 1, 1), ("TR", snap.W - 2, 1), ("BL", 1, snap.H - 2), ("BR", snap.W - 2, snap.H - 2) })
            {
                int o = (y * snap.W + x) * 4;
                byte bl = snap.Buf[o], gr = snap.Buf[o + 1], rd = snap.Buf[o + 2];
                if (rd != 0 || gr != 0 || bl != 0) bad.Add(string.Create(ic, $"{name}({x},{y}) rgb=({rd},{gr},{bl})"));
            }
            Assert.True(bad.Count == 0, "Window area outside image is not black: " + string.Join("; ", bad) + " | " + info);
        }
        finally
        {
            ui.Invoke(() => { preview.Close(); editor.Close(); return true; });
        }
    }

    private static EditorWindow OpenWindow(UiSession ui, int width, int height, string? tag)
    {
        var opener = new EditorWindowOpener(() => null, _ => NewDocument(width, height), () => NewDocument(width, height), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        EditorWindow window = Assert.Single(ui.Invoke(() => opener.Windows.ToList()));
        if (tag is not null)
        {
            ui.Invoke(() =>
            {
                window.Loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = tag });
                window.UpdateLayout();
                return true;
            });
            Assert.Equal(tag, ui.Invoke(() => window.Loc!.ResolvedTag));
        }
        return window;
    }

    private static string LangDir()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "lang"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        return Path.Combine(dir!, "lang");
    }

    private static void ClickButton(DependencyObject root, string id)
    {
        var b = Find(root, id) as ButtonBase ?? throw new InvalidOperationException(id + " is not a ButtonBase.");
        b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static string? TextOf(FrameworkElement el) => el switch
    {
        TextBlock tb => tb.Text,
        TextBox tx => tx.Text,
        _ => null,
    };

    private static FrameworkElement? Find(DependencyObject root, string id) =>
        Descendants(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject el)
    {
        for (DependencyObject? p = VisualTreeHelper.GetParent(el); p is not null; p = VisualTreeHelper.GetParent(p)) yield return p;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (DependencyObject d in Descendants(child)) yield return d;
        }
    }

    private static EditorDocument NewDocument(int width, int height) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new P12Clock());

    private sealed class P12Clock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }
}
