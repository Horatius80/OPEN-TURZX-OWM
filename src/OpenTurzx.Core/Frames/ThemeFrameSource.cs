// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Frames;

// S02 render seam over an S03 theme (RED stub).
// RenderNext renders at the injected clock; on renderer failure returns the last good frame,
// or a black frame of theme canvas size if none exists. Never throws.
public sealed class ThemeFrameSource : IFrameSource
{
    private readonly OpenThemeDocument _doc;
    private readonly OpenThemeRenderer _renderer;
    private readonly IRenderData _data;
    private readonly Func<DateTime> _localNow;

    public ThemeFrameSource(OpenThemeDocument doc, OpenThemeRenderer renderer, IRenderData data, Func<DateTime> localNow)
    {
        _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _localNow = localNow ?? throw new ArgumentNullException(nameof(localNow));
    }

    // T099: true => frames from RenderOverlay (transparent bg); null/false/throwing => opaque Render.
    public Func<bool>? OverlayMode { get; set; }

    // Told about each render failure; the last good frame is still returned.
    public Action<Exception>? RenderFailed { get; set; }

    private Bgra32Image? _last;

    public Bgra32Image RenderNext()
    {
        bool overlay = ResolveOverlay();
        try
        {
            DateTime now = _localNow();
            _last = overlay ? _renderer.RenderOverlay(_doc, _data, now) : _renderer.Render(_doc, _data, now);
            return _last;
        }
        catch (Exception ex)
        {
            try { RenderFailed?.Invoke(ex); } catch (Exception) { }
            return _last ?? new Bgra32Image(_doc.Canvas.Width, _doc.Canvas.Height,
                Enumerable.Repeat(overlay ? 0x00000000u : 0xFF000000u, _doc.Canvas.Width * _doc.Canvas.Height).ToArray());
        }
    }

    // A throwing OverlayMode func counts as false (opaque Render, pre-T099 behaviour).
    private bool ResolveOverlay()
    {
        try { return OverlayMode?.Invoke() ?? false; }
        catch (Exception) { return false; }
    }
}
