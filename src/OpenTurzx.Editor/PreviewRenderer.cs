// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor;

// S11 4.1 / P01-P02: editor canvas render. Delegates to the Core OpenThemeRenderer only (no own drawing).
public sealed class PreviewRenderer
{
    // S29: set by the owner from net.unitMode; read per render.
    public Func<OpenTurzx.Core.Telemetry.NetUnitMode> NetModeSource { get; set; } = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;

    // Read per render; null = CurrentCulture.
    public Func<System.Globalization.CultureInfo>? CultureSource { get; set; }

    // Read per render; null = raw compass code.
    public Func<string, string>? WindNameSource { get; set; }
    public Func<string, string>? MoonPhaseNameSource { get; set; }
    public Func<string>? FeelsWordSource { get; set; }

    // Global units seam (imperial -> Fahrenheit).
    public Func<bool>? FahrenheitSource { get; set; }

    private readonly OpenThemeRenderer _core;

    public PreviewRenderer(IImageDecoder decoder, ITextRasterizer? text = null)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        _core = new OpenThemeRenderer(decoder, text) { NetModeSource = () => NetModeSource(),
            CultureSource = () => CultureSource?.Invoke() ?? System.Globalization.CultureInfo.CurrentCulture,
            WindNameSource = code => WindNameSource?.Invoke(code) ?? code,
            MoonPhaseNameSource = key => MoonPhaseNameSource?.Invoke(key) ?? string.Empty,
            FeelsWordSource = () => FeelsWordSource?.Invoke() ?? string.Empty,
            FahrenheitSource = () => FahrenheitSource?.Invoke() ?? false,
            DrawVideoStill = true,
        };
    }

    public Bgra32Image Render(OpenThemeDocument doc, IRenderData data, DateTime localNow) =>
        _core.Render(doc, data, localNow);
}
