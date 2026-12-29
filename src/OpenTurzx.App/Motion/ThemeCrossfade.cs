// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace OpenTurzx.App.Motion;

// T959: captures visible non-minimized windows before a Dark<->Light swap and cross-fades the old frame out in 0.2 s.
internal static class ThemeCrossfade
{
    private static readonly TimeSpan FadeDuration = TimeSpan.FromSeconds(0.2);

    internal sealed class Pending
    {
        public required UIElement Target { get; init; }
        public required AdornerLayer Layer { get; init; }
        public required CrossfadeAdorner Adorner { get; init; }
    }

    internal sealed class CrossfadeAdorner : Adorner
    {
        private ImageSource? _image;
        private DispatcherTimer? _timer;

        public CrossfadeAdorner(UIElement adornedElement, ImageSource image) : base(adornedElement)
        {
            _image = image;
            IsHitTestVisible = false;
            Focusable = false;
        }

        public void Start(AdornerLayer layer)
        {
            _timer?.Stop();
            _timer = new DispatcherTimer { Interval = FadeDuration };
            _timer.Tick += (_, _) => DisposeOverlay(layer);
            _timer.Start();
            UiMotion.Animate(this, OpacityProperty, 0, FadeDuration);
        }

        public void DisposeOverlay(AdornerLayer layer)
        {
            _timer?.Stop();
            _timer = null;
            layer.Remove(this);
            _image = null;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_image is not null)
            {
                dc.DrawImage(_image, new Rect(AdornedElement.RenderSize));
            }
        }

        protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters) => null;

        protected override AutomationPeer OnCreateAutomationPeer() => null!;
    }

    public static List<Pending> Capture(IEnumerable<Window> windows)
    {
        var list = new List<Pending>();
        foreach (var w in windows)
        {
            if (!w.IsVisible || w.WindowState == WindowState.Minimized || PresentationSource.FromVisual(w) is null)
            {
                continue;
            }
            if (w.Content is not UIElement content || content.RenderSize.Width <= 0 || content.RenderSize.Height <= 0)
            {
                continue;
            }
            if (AdornerLayer.GetAdornerLayer(content) is not { } layer)
            {
                continue;
            }

            ClearExisting(layer, content);

            var dpi = VisualTreeHelper.GetDpi(content);
            int pxW = Math.Max(1, (int)Math.Ceiling(content.RenderSize.Width * dpi.DpiScaleX));
            int pxH = Math.Max(1, (int)Math.Ceiling(content.RenderSize.Height * dpi.DpiScaleY));
            var rtb = new RenderTargetBitmap(pxW, pxH, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            rtb.Render(content);
            rtb.Freeze();

            list.Add(new Pending
            {
                Target = content,
                Layer = layer,
                Adorner = new CrossfadeAdorner(content, rtb),
            });
        }
        return list;
    }

    public static void Start(List<Pending> captured)
    {
        foreach (var p in captured)
        {
            p.Layer.Add(p.Adorner);
            p.Adorner.Start(p.Layer);
        }
    }

    private static void ClearExisting(AdornerLayer layer, UIElement target)
    {
        if (layer.GetAdorners(target) is not { } adorners) return;
        foreach (var a in adorners)
        {
            if (a is CrossfadeAdorner ca) ca.DisposeOverlay(layer);
        }
    }
}
