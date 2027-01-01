// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Imaging;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Views;

// S15 Preview: owned, non-modal live preview (port of the owner's Theme Studio PreviewWindow, B1).
// Thin view over the shared PreviewRenderer; never touches the document, undo or dirty state.
public sealed class PreviewWindow : Window
{
    private const int Fps = 4; // owner: re-render at least every 250 ms (live clock) plus on every edit
    private readonly EditorDocument _doc;
    private readonly PreviewRenderer _renderer;
    internal WpfTextRasterizer Text { get; } = new();
    private readonly TelemetrySampleSource _telemetry;
    private readonly Func<DateTime> _clock;
    private readonly Image _img = new() { Stretch = Stretch.Fill };
    private readonly Viewbox _vb = new() { Stretch = Stretch.Uniform };
    private readonly DispatcherTimer _timer;
    private WriteableBitmap? _bitmap;
    private bool _closed;

    public PreviewWindow(EditorDocument document)
        : this(document, new TelemetrySampleSource(TelemetrySourceMode.Fake), null, null) { }

    private readonly OpenTurzx.Core.Logging.RollingLog? _log;
    public Func<OpenTurzx.Core.Telemetry.NetUnitMode> NetUnitSource { get; set; } = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
    public Func<System.Globalization.CultureInfo?> CultureSource { get; set; } = () => null;
    public Func<string, string> WindNameSource { get; set; } = code => code;

    public PreviewWindow(EditorDocument document, TelemetrySampleSource telemetry, Func<DateTime>? clock, string? title)
        : this(document, telemetry, clock, title, null) { }

    public PreviewWindow(EditorDocument document, TelemetrySampleSource telemetry, Func<DateTime>? clock, string? title,
        OpenTurzx.Core.Logging.RollingLog? log)
    {
        _log = log;
        _doc = document ?? throw new ArgumentNullException(nameof(document));
        _telemetry = telemetry ?? throw new ArgumentNullException(nameof(telemetry));
        _clock = clock ?? (() => DateTime.Now);
        _renderer = new PreviewRenderer(new WicImageDecoder(), Text) { NetModeSource = () => NetUnitSource(), CultureSource = () => CultureSource() ?? System.Globalization.CultureInfo.CurrentCulture, WindNameSource = code => WindNameSource(code) };
        Title = title ?? "Preview";
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.Black;
        UseLayoutRounding = true;
        AutomationProperties.SetAutomationId(this, "Edt.Preview");
        AutomationProperties.SetAutomationId(_img, "Edt.Preview.Image");
        RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
        _vb.Child = _img;
        Content = _vb;
        Width = 480; Height = 320;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1000.0 / Fps) };
        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => { _closed = true; _timer.Stop(); _img.Source = null; Text.Dispose(); };
        // T986 (user decision 2026-12-25): shared dialog frame; onClose=null keeps old system-close semantics.
        Content = null;
        Content = new Border { Background = Brushes.Black, Child = _vb }; // letterbox stays black, as before the frame
        DialogFrame.Apply(this, "\uE768", null, "Font.SystemIcons");
    }

    // Test seam: last rendered frame (null before the first render) and number of frames rendered.
    public BitmapSource? LastFrame { get; private set; }

    public int FrameCount { get; private set; }

    // Re-render now (editor calls this on document edits and sample changes).
    public void Refresh()
    {
        if (_closed) return;
        try
        {
            var img = _renderer.Render(_doc.Model, _telemetry, _clock());
            if (_bitmap is null || _bitmap.PixelWidth != img.Width || _bitmap.PixelHeight != img.Height)
            {
                _bitmap = new WriteableBitmap(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null);
                _img.Source = _bitmap;
                _img.Width = img.Width; _img.Height = img.Height;
            }
            _bitmap.WritePixels(new Int32Rect(0, 0, img.Width, img.Height), img.Pixels, img.Width * 4, 0);
            LastFrame = _bitmap;
            FrameCount++;
        }
        catch (Exception ex)
        {
            try { _log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "preview", "render failed: " + ex.GetType().Name + " " + ex.Message); } catch (Exception) { }
        }
    }
}
