// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Frames;

// S08 4.5: per-session render data; delegates to the shared data and carries that session's options
// (hide/degF rendering is consumed by the renderer in a later task).
public sealed class OptionsRenderData : IRenderData
{
    private readonly IRenderData _inner;
    public OptionsRenderData(IRenderData inner, FrameRenderOptions options) { _inner = inner; Options = options; }
    public FrameRenderOptions Options { get; }
    public double? GetValue(string key) => _inner.GetValue(key);
    public string? GetText(string key) => _inner.GetText(key);
    public IReadOnlyList<double> GetHistory(string key) => _inner.GetHistory(key);
    public IWeatherRenderData? Weather => _inner.Weather;
}
