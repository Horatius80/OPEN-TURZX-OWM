// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Video;

namespace OpenTurzx.App.Editor.Dialogs;

/// <summary>Video adjust (fill / stretch / zoom / drag / rotate) on a video still; returns a <see cref="VideoTransform"/>. Look mirrors ImgAdjustDialog.</summary>
public sealed class VideoAdjustDialog : Window
{
    private const double Step = 0.02;
    private readonly BitmapSource _orig;
    private BitmapSource _src;
    private int _rot;                       // quarter turns clockwise
    private readonly int _tw, _th, _ration;
    private int _posX, _posY, _newW, _newH;
    private int _baseW, _baseH;
    private readonly int _minW, _minH, _maxW, _maxH;
    private readonly Slider _zoom;
    private readonly Image _preview;
    private readonly TextBlock _blank;
    private bool _drag, _busy;
    private Point _down, _origPos;

    /// <summary>true = Apply, false = Cancel, null = closed without choice.</summary>
    public bool? Result { get; private set; }
    /// <summary>Set on Apply only.</summary>
    public VideoTransform? Transform { get; private set; }

    public VideoAdjustDialog(BitmapSource source, int themeW, int themeH)
    {
        _orig = source; _src = source; _tw = themeW; _th = themeH;
        _ration = themeH > 1000 || themeW > 1000 ? 2 : 1;
        _maxW = 3 * _tw; _maxH = 3 * _th; _minW = (int)(0.3 * _tw); _minH = (int)(0.3 * _th);
        Title = DialogHelper.T("edt.dlg.videoadjust.title"); SizeToContent = SizeToContent.WidthAndHeight;
        StudioUi.Prepare(this);
        AutomationProperties.SetAutomationId(this, "Edt.Dlg.VideoAdjust");
        var sp = new StackPanel { Margin = new Thickness(18) };
        _preview = new Image { Width = _tw / _ration, Height = _th / _ration, Stretch = Stretch.Fill, Cursor = Cursors.SizeAll };
        AutomationProperties.SetAutomationId(_preview, "Edt.Dlg.VideoAdjust.Preview");
        RenderOptions.SetBitmapScalingMode(_preview, BitmapScalingMode.HighQuality);
        var frame = new Border { BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Child = _preview, Background = Brushes.White };
        frame.SetResourceReference(Border.BorderBrushProperty, "Studio.Border");
        sp.Children.Add(frame);
        _preview.MouseLeftButtonDown += (s, e) => { _drag = true; _down = e.GetPosition(_preview); _origPos = new Point(_posX, _posY); _preview.CaptureMouse(); };
        _preview.MouseLeftButtonUp += (s, e) => { _drag = false; _preview.ReleaseMouseCapture(); };
        _preview.MouseMove += (s, e) =>
        {
            if (!_drag) return;
            var p = e.GetPosition(_preview);
            MoveTo((int)(_origPos.X + (p.X - _down.X) * _ration), (int)(_origPos.Y + (p.Y - _down.Y) * _ration));
        };
        PreviewMouseWheel += (s, e) => { _zoom!.Value += e.Delta > 0 ? 1 : -1; e.Handled = true; };

        _blank = new TextBlock
        {
            Text = DialogHelper.T("edt.dlg.videoadjust.blank"), TextWrapping = TextWrapping.Wrap, MaxWidth = _preview.Width,
            Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        AutomationProperties.SetAutomationId(_blank, "Edt.Dlg.VideoAdjust.Blank");

        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        bar.Children.Add(Tool("\uE7AD", DialogHelper.T("edt.dlg.imgadjust.rotl"), "Edt.Dlg.VideoAdjust.RotL", () => Rotate(3), true));
        bar.Children.Add(Tool("\uE7AD", DialogHelper.T("edt.dlg.imgadjust.rotr"), "Edt.Dlg.VideoAdjust.RotR", () => Rotate(1), false));
        bar.Children.Add(Tool("\uE71F", DialogHelper.T("edt.dlg.imgadjust.zoomout"), "Edt.Dlg.VideoAdjust.ZoomOut", () => _zoom!.Value--, false));
        _zoom = new Slider { Minimum = 0, Maximum = 112, Value = 56, Width = 200, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        AutomationProperties.SetAutomationId(_zoom, "Edt.Dlg.VideoAdjust.Zoom");
        AutomationProperties.SetName(_zoom, DialogHelper.T("edt.dlg.imgadjust.zoom"));
        _zoom.ValueChanged += (s, e) => OnZoom();
        bar.Children.Add(_zoom);
        bar.Children.Add(Tool("\uE8A3", DialogHelper.T("edt.dlg.imgadjust.zoomin"), "Edt.Dlg.VideoAdjust.ZoomIn", () => _zoom.Value++, false));
        sp.Children.Add(bar);
        sp.Children.Add(_blank);

        var row = StudioUi.Row();
        var fill = DlgBtn(DialogHelper.T("edt.dlg.imgadjust.fill"), false, false, "Edt.Dlg.VideoAdjust.Fill");
        var stretch = DlgBtn(DialogHelper.T("edt.dlg.imgadjust.stretch"), false, false, "Edt.Dlg.VideoAdjust.Stretch");
        var ok = DlgBtn(DialogHelper.T("edt.dlg.imgadjust.apply"), true, false, "Edt.Dlg.VideoAdjust.Apply");
        var cancel = DlgBtn(DialogHelper.T("edt.dlg.imgadjust.cancel"), false, true, "Edt.Dlg.VideoAdjust.Cancel");
        fill.Click += (s, e) => Fill();
        stretch.Click += (s, e) => StretchFit();
        ok.Click += (s, e) => Apply();
        cancel.Click += (s, e) => { Result = false; Close(); };
        row.Children.Add(fill); row.Children.Add(stretch); row.Children.Add(ok); row.Children.Add(cancel);
        row.Margin = new Thickness(0, 14, 0, 0);
        sp.Children.Add(row);
        Content = sp;

        // Theme / video orientation mismatch: start turned (square on either side: no turn).
        int sw = _orig.PixelWidth, sh = _orig.PixelHeight;
        Rotate((sw > sh && _tw < _th) || (sw < sh && _tw > _th) ? 3 : 0);

        // T987 (user decision 2026-12-25): shared dialog frame; the close button is Close(), same as the old system close (Result stays null).
        ok.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var okWidth = ok.DesiredSize.Width - ok.Margin.Left - ok.Margin.Right;
        var okMargin = ok.Margin;
        // T1013 (user decision 2026-12-26, approved overview-1/2.png): rail icon = E714 (Video) in Font.SystemIcons.
        DialogFrame.Apply(this, "\uE714", null, "Font.SystemIcons");
        ok.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
        // S20.Btn has no size, focus or cursor setters: keep what the button had before the restyle.
        ok.Height = 36; ok.FontSize = 16; ok.Margin = okMargin; ok.MinWidth = okWidth;
        ok.Focusable = false; ok.Cursor = Cursors.Hand;
        foreach (var b in bar.Children.OfType<Button>().Concat(row.Children.OfType<Button>()))
        {
            if (b == ok) continue;
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.BorderBrushProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
        }
    }

    /// <summary>Position of the frame in theme pixels (also driven by mouse drag).</summary>
    public void MoveTo(int x, int y)
    {
        _posX = x; _posY = y; Render();
    }

    // Same look as StudioUi.Btn, but UIA Invoke clicks synchronously (SyncButton).
    private static Button DlgBtn(string text, bool def, bool cancel, string id)
    {
        var b = new SyncButton { Content = text, IsDefault = def, IsCancel = cancel };
        var st = StudioUi.Style(def ? "DlgButtonAccent" : "DlgButton");
        if (st != null) b.Style = st; else b.MinWidth = 84;
        AutomationProperties.SetName(b, text);
        AutomationProperties.SetAutomationId(b, id);
        return b;
    }

    private static Button Tool(string glyph, string tip, string id, Action click, bool mirror)
    {
        var b = new SyncButton { Width = 32, Height = 32, Margin = new Thickness(2, 0, 2, 0), ToolTip = tip, Padding = new Thickness(0) };
        var st = StudioUi.Style("DlgButton");
        if (st != null) b.Style = st;
        var t = new TextBlock { Text = glyph, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "Studio.IconFont");
        if (mirror) { t.RenderTransformOrigin = new Point(0.5, 0.5); t.RenderTransform = new ScaleTransform(-1, 1); }
        b.Content = t;
        AutomationProperties.SetName(b, tip);
        AutomationProperties.SetAutomationId(b, id);
        b.Click += (s, e) => click();
        return b;
    }

    // Smallest integer size of the (rotated) source that covers the theme.
    private (int W, int H) Cover()
    {
        long sw = _src.PixelWidth, sh = _src.PixelHeight;
        return _tw * sh >= _th * sw
            ? (_tw, (int)((_tw * sh + sw - 1) / sw))
            : ((int)((_th * sw + sh - 1) / sh), _th);
    }

    // Initial cover-fit at origin.
    private void Fit()
    {
        (_baseW, _baseH) = Cover();
        _posX = 0; _posY = 0; _newW = _baseW; _newH = _baseH;
        SetZoom56(); Render();
    }

    // Cover-fill, centred.
    private void Fill()
    {
        (_newW, _newH) = Cover();
        _posX = -(_newW - _tw) / 2; _posY = -(_newH - _th) / 2;
        SetZoom56(); Render();
    }

    private void StretchFit()
    {
        SetZoom56(); _posX = 0; _posY = 0; _newW = _tw; _newH = _th; Render();
    }

    private void SetZoom56() { _busy = true; _zoom.Value = 56; _busy = false; }

    // 56 neutral, step 2 %, limits 0.3x..3x of the theme; the base stays the Fit() size.
    private void OnZoom()
    {
        if (_busy || _baseH == 0) return;
        int v = (int)_zoom.Value;
        double f = v < 56 ? Math.Pow(1.0 - Step, 56 - v) : Math.Pow(1.0 + Step, v - 56);
        int w = (int)(_baseW * f), h = (int)(_baseH * f);
        if ((h > _maxH && w > _maxW) || (w < _minW && h < _minH) || w < 1 || h < 1) return;
        _newW = w; _newH = h; Render();
    }

    private void Rotate(int quarters)
    {
        _rot = (_rot + quarters) % 4;
        _src = _rot == 0 ? _orig : new TransformedBitmap(_orig, new RotateTransform(90 * _rot));
        Fit();
    }

    private void Apply()
    {
        bool full = _posX == 0 && _posY == 0 && _newW == _tw && _newH == _th;
        var t = new VideoTransform(_rot, full ? null : new System.Drawing.Rectangle(_posX, _posY, _newW, _newH));
        if (!t.Covers(_tw, _th)) { _blank.Visibility = Visibility.Visible; return; }
        Transform = t; Result = true; Close();
    }

    private void Render()
    {
        _blank.Visibility = Visibility.Collapsed;
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, _tw, _th));
            dc.DrawImage(_src, new Rect(_posX, _posY, _newW, _newH));
        }
        var rtb = new RenderTargetBitmap(_tw, _th, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        _preview.Source = rtb;
    }
}
