// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// S15 Preview: a separate preview window is a thin view over the shared PreviewRenderer
// (S15-editor-themestudio.md lines 12, 23, 44). No such window exists yet, so these are RED.
[Collection("Views")]
public sealed class S15PreviewWindowRedTests
{
    private const string PreviewWindowName = "OpenTurzx.App.Views.PreviewWindow";

    private static Type? FindPreviewWindow() =>
        typeof(OpenTurzx.App.Views.EditorWindow).Assembly.GetType(PreviewWindowName);

    [Fact]
    public void PreviewWindow_type_exists_and_is_a_WPF_window()
    {
        Type? type = FindPreviewWindow();
        Assert.NotNull(type);
        Assert.True(typeof(Window).IsAssignableFrom(type), "PreviewWindow must derive from Window.");
    }

    [Fact]
    public void PreviewWindow_is_constructed_from_the_current_EditorDocument()
    {
        Type? type = FindPreviewWindow();
        Assert.NotNull(type);
        ConstructorInfo? ctor = type!.GetConstructor(new[] { typeof(EditorDocument) });
        Assert.NotNull(ctor);
    }

    // ---- guards: preview render/follow behaviour (must stay green) ----

    private static readonly DateTime FixedNow = new(2026, 11, 15, 3, 17, 0);

    private static EditorDocument DocWithClockAndBar()
    {
        // Elements come from ElementFactory so S03 defaults (alpha 255 etc.) match the loader path.
        var model = new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 }, Elements = new List<OpenElement>() };
        var doc = new EditorDocument(model, new FixedEditorClock());

        var clock = (OpenDateTimeElement)ElementFactory.Create(doc, "datetime")!;
        clock.Id = "dt1"; clock.Title = "Clock"; clock.X = 10; clock.Y = 10; clock.Visible = true;
        clock.Pattern = "HH:mm:ss"; clock.Width = 0;
        clock.Font = new OpenFont { Family = "Segoe UI", Fallback = Array.Empty<string>(), Size = 24, Color = "#FFFFFFFF" };
        doc.Execute(new AddElementCommand(clock));

        var bar = (OpenBarElement)ElementFactory.Create(doc, "bar")!;
        bar.Id = "bar1"; bar.Title = "Temp"; bar.X = 10; bar.Y = 80; bar.Visible = true;
        bar.Direction = "h"; bar.Length = 200; bar.Thickness = 16; bar.CornerRadius = 0;
        bar.FillColor = "#FF00FF00"; bar.TrackColor = "#FF202020";
        bar.Binding = new OpenBinding { Key = "cpu.temp", Sub = "", Min = 0, Max = 100 };
        doc.Execute(new AddElementCommand(bar));
        return doc;
    }

    private sealed class FixedEditorClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static byte[] Pixels(BitmapSource s)
    {
        int stride = s.PixelWidth * 4;
        var buf = new byte[stride * s.PixelHeight];
        s.CopyPixels(buf, stride, 0);
        return buf;
    }

    [Fact]
    public void Guard_PreviewRendersNonEmptyFrameAtThemeSize()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var telemetry = new TelemetrySampleSource(TelemetrySourceMode.Override);
        telemetry.SetOverride("cpu.temp", 50);
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, telemetry, () => FixedNow, "guard"));

        var size = ui.Invoke(() => { preview.Refresh(); return (preview.LastFrame!.PixelWidth, preview.LastFrame.PixelHeight); });
        var bytes = ui.Invoke(() => Pixels(preview.LastFrame!));
        Assert.Equal((320, 240), size);
        Assert.True(bytes.Any(b => b != 0), "Preview frame must contain non-black pixels.");
    }

    [Fact]
    public void Guard_EditThenRefreshChangesPixelsAndIncrementsFrameCount()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var telemetry = new TelemetrySampleSource(TelemetrySourceMode.Override);
        telemetry.SetOverride("cpu.temp", 50);
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, telemetry, () => FixedNow, "guard"));

        ui.Invoke(() => { preview.Refresh(); return true; });
        byte[] before = ui.Invoke(() => Pixels(preview.LastFrame!));
        int countBefore = ui.Invoke(() => preview.FrameCount);

        ui.Invoke(() => { doc.Execute(new MoveElementsCommand(new[] { ("dt1", 40, 30) })); preview.Refresh(); return true; });
        byte[] after = ui.Invoke(() => Pixels(preview.LastFrame!));
        int countAfter = ui.Invoke(() => preview.FrameCount);

        Assert.False(before.SequenceEqual(after), "Moving an element and refreshing must change the preview pixels.");
        Assert.Equal(countBefore + 1, countAfter);
    }

    [Fact]
    public void Guard_SampleOverrideChangesPreviewFrame()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var telemetry = new TelemetrySampleSource(TelemetrySourceMode.Override);
        telemetry.SetOverride("cpu.temp", 20);
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, telemetry, () => FixedNow, "guard"));

        ui.Invoke(() => { preview.Refresh(); return true; });
        byte[] low = ui.Invoke(() => Pixels(preview.LastFrame!));

        ui.Invoke(() => { telemetry.SetOverride("cpu.temp", 90); preview.Refresh(); return true; });
        byte[] high = ui.Invoke(() => Pixels(preview.LastFrame!));

        Assert.False(low.SequenceEqual(high), "A cpu.temp sample override must change the rendered frame.");
    }

    // ---- RED: sample clock and Edt.* automation ids ----

    [Fact]
    public void Red_PreviewOpenedFromEditor_UsesEditorSampleClock()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var editor = (EditorWindow)ui.ShowOffscreen(() => new EditorWindow(doc, "Alpha"));

        // Scrub the editor to 03:17 (minute 197 of today); the canvas renders at that sample time.
        DateTime sampleTime = DateTime.Today.AddMinutes(197);
        ui.Invoke(() =>
        {
            var slider = (Slider)typeof(EditorWindow).GetField("ScrubSlider", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
            slider.Value = 197;
            return true;
        });

        UiNavigation.InvokeControl(ui, editor, "Edt.Tb.Data.Preview");
        var preview = ui.Invoke(() => editor.OwnedWindows.OfType<PreviewWindow>().SingleOrDefault());
        Assert.NotNull(preview);

        byte[] actual = ui.Invoke(() => { preview!.Refresh(); return Pixels(preview.LastFrame!); });
        // Same telemetry instance as the editor (SamplePanel sets its Fake T), so only the clock can differ.
        var editorTelemetry = (TelemetrySampleSource)typeof(EditorWindow).GetField("_telemetry", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
        var renderer = new PreviewRenderer(new WicImageDecoder(), new WpfTextRasterizer());
        byte[] expected = System.Runtime.InteropServices.MemoryMarshal.AsBytes(renderer.Render(doc.Model, editorTelemetry, sampleTime).Pixels.AsSpan()).ToArray();
        Assert.Equal(expected, actual);
        // Negative control: a DateTime.Now clock must change the datetime element.
        byte[] realNow = System.Runtime.InteropServices.MemoryMarshal.AsBytes(renderer.Render(doc.Model, editorTelemetry, DateTime.Now).Pixels.AsSpan()).ToArray();
        Assert.False(realNow.SequenceEqual(actual), "A DateTime.Now clock must not match the scrubbed preview frame.");
    }

    [Fact]
    public void Red_PreviewAutomationIds_FollowEdtScheme()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, new TelemetrySampleSource(TelemetrySourceMode.Fake), () => FixedNow, "ids"));

        // user decision 2026-12-25 (T986): DialogFrame wraps content; find image by AutomationId instead of Content cast.
        string windowId = ui.Invoke(() => AutomationProperties.GetAutomationId(preview));
        string imageId = ui.Invoke(() => AutomationProperties.GetAutomationId(FindById(preview, "Edt.Preview.Image")!));
        Assert.Equal("Edt.Preview", windowId);
        Assert.Equal("Edt.Preview.Image", imageId);
    }

    // Guard (RED until the Loaded refresh is restored): the first frame renders on load, not on the first timer tick.
    [Fact]
    public void Guard_FirstFrameRendersOnLoadWithoutWaitingForTimer()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var telemetry = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, telemetry, () => FixedNow, "first-frame"));

        ui.Invoke(() => { preview.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded); return true; });
        int frames = ui.Invoke(() => preview.FrameCount);
        Assert.True(frames >= 1, $"Expected the first frame on load, FrameCount was {frames}.");
    }

    // T986 (user decision 2026-12-25): PreviewWindow uses the shared DialogFrame look.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T986_Preview_UsesSharedFrame_NoSystemTitleBar(ThemeMode mode)
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, new TelemetrySampleSource(TelemetrySourceMode.Fake), () => FixedNow, "frame"));
        ui.Invoke(() => { ThemeManager.Apply(mode, preview.Resources); preview.UpdateLayout(); return 0; });
        var s = ui.Invoke(() =>
        {
            var chrome = WindowChrome.GetWindowChrome(preview);
            return (
                WindowStyle: preview.WindowStyle,
                CaptionHeight: chrome?.CaptionHeight ?? -1,
                HasClose: FindById(preview, "Win.Close") is not null,
                Width: preview.Width,
                Height: preview.Height,
                ImagePresent: FindById(preview, "Edt.Preview.Image") is not null);
        });
        Assert.Equal(WindowStyle.None, s.WindowStyle);
        Assert.Equal(56, s.CaptionHeight);
        Assert.True(s.HasClose);
        // user decision 2026-12-25 (T986): DialogFrame adds 60 width / 60 height
        Assert.Equal(540, s.Width, 1);
        Assert.Equal(380, s.Height, 1);
        Assert.True(s.ImagePresent, "Original content must stay inside the frame.");
        // Old look kept: letterbox around the preview image stays black inside the frame.
        Assert.Same(Brushes.Black, ui.Invoke(() => ((((Viewbox)((Image)FindById(preview, "Edt.Preview.Image")!).Parent).Parent) as Border)?.Background));
        ui.Invoke(() => { preview.Refresh(); SavePng(preview, $"preview-{mode}.png"); return 0; });
    }

    [Fact]
    public void T986_Preview_CloseButton_ClosesWindow_OldSystemCloseSemantics()
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var preview = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, new TelemetrySampleSource(TelemetrySourceMode.Fake), () => FixedNow, "close"));
        var closed = false;
        ui.Invoke(() => { preview.Closed += (_, _) => closed = true; return 0; });
        ui.Invoke(() =>
        {
            var close = (Button)FindById(preview, "Win.Close")!;
            close.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, close));
            return 0;
        });
        Assert.True(ui.Invoke(() => closed));
    }

    // T1012 (user decision 2026-12-26, approved overview-1/2.png): rail icon = E768 in Font.SystemIcons.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T1012_Preview_RailIconIsE768InSystemIcons(ThemeMode mode)
    {
        using var ui = new UiSession();
        EditorDocument doc = DocWithClockAndBar();
        var w = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(doc, new TelemetrySampleSource(TelemetrySourceMode.Fake), () => FixedNow, "icon"));
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        var s = ui.Invoke(() =>
        {
            var rail = RailIcon(w)!;
            return (rail.Text, Same: rail.FontFamily.Equals((FontFamily)w.FindResource("Font.SystemIcons")));
        });
        Assert.Equal("\uE768", s.Text);
        Assert.True(s.Same, "Rail icon must use Font.SystemIcons.");
    }

    private static TextBlock? RailIcon(DependencyObject root)
    {
        if (root is TextBlock { FontSize: 26 } tb && AutomationProperties.GetName(tb) == string.Empty) return tb;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (RailIcon(VisualTreeHelper.GetChild(root, i)) is { } hit) return hit;
        return null;
    }

    // T986 VISUAL: off-screen render of the framed window content (dark + light).
    private static void SavePng(Window w, string fileName)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir))
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src"))) root = root.Parent;
            dir = Path.Combine(root!.FullName, "work", "t986");
        }
        Directory.CreateDirectory(dir);
        w.UpdateLayout();
        var content = (FrameworkElement)w.Content;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var stream = File.Create(Path.Combine(dir, fileName));
        encoder.Save(stream);
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    // S15 error path: a render exception is logged through the app's injected RollingLog (seam ctor),
    // never through a fresh RollingLog in ShellPaths.DefaultSettingsDir(); the window stays usable.
    // The render failure is injected via the Func<DateTime> clock, which Refresh() evaluates inside its try block.
    [Fact]
    public void Red_RenderErrorGoesToInjectedAppLogNotDefaultSettingsDir()
    {
        string marker = "boom-" + Guid.NewGuid().ToString("N");
        string logDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "s15-preview-" + Guid.NewGuid().ToString("N"));
        EditorDocument doc = DocWithClockAndBar();
        var telemetry = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        // Armed only after the window has loaded and rendered its first frame, so load/timer renders never throw.
        bool armed = false;
        int clockCalls = 0;
        Func<DateTime> throwOnceThenFixed = () =>
        {
            if (armed && ++clockCalls == 1) throw new InvalidOperationException(marker);
            return FixedNow;
        };

        // RED: PreviewWindow has no ctor (document, telemetry, clock, title, RollingLog?) yet.
        ConstructorInfo? seam = typeof(PreviewWindow).GetConstructor(new[]
        {
            typeof(EditorDocument), typeof(TelemetrySampleSource), typeof(Func<DateTime>), typeof(string),
            typeof(OpenTurzx.Core.Logging.RollingLog),
        });
        Assert.NotNull(seam);

        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        using var ui = new UiSession();
        var preview = (PreviewWindow)ui.ShowOffscreen(() => (Window)seam!.Invoke(new object?[] { doc, telemetry, throwOnceThenFixed, "errors", log }));

        // Pump once so Loaded runs; the first frame must already exist without waiting for the timer.
        ui.Invoke(() => { preview.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Loaded); return true; });
        int framesBeforeError = ui.Invoke(() => preview.FrameCount);

        // Arm and refresh inside one synchronous dispatcher call so no timer tick can consume the failure or recovery.
        (int afterError, int afterRecovery) = ui.Invoke(() =>
        {
            armed = true;
            preview.Refresh();
            int errorCount = preview.FrameCount;
            preview.Refresh();
            return (errorCount, preview.FrameCount);
        });
        int framesAfterError = afterError - framesBeforeError;
        int framesAfterRecovery = afterRecovery - framesBeforeError;
        log.Dispose();

        string appLog = string.Concat(System.IO.Directory.GetFiles(logDir).Select(System.IO.File.ReadAllText));
        string defaultLogs = System.IO.Path.Combine(OpenTurzx.App.Shell.ShellPaths.DefaultSettingsDir(), "logs");
        string[] leaked = System.IO.Directory.Exists(defaultLogs)
            ? System.IO.Directory.GetFiles(defaultLogs, "*", System.IO.SearchOption.AllDirectories)
                .Where(f => System.IO.File.ReadAllText(f).Contains(marker)).ToArray()
            : Array.Empty<string>();

        Assert.Equal(0, framesAfterError);
        Assert.Equal(1, framesAfterRecovery);
        Assert.Contains("WARN preview", appLog);
        Assert.Contains("render failed", appLog);
        Assert.Contains(marker, appLog);
        Assert.Empty(leaked);
    }
}
