// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor;

public sealed record PreviewStartResult(bool Started, string? DisabledReason);

// Seam to the device side (S11 4.2). Frames are S02-encoded by the session before ShowPreview.
public interface IPreviewDeviceSink
{
    bool IsConnected { get; }
    string? ActiveThemeName { get; }
    void ShowPreview(FrameDecision frame);
    void RestoreActiveTheme();
}

// S11 4.2 / A25 / P03. Encodes with the Core S02 DeltaEncoder (full frame per start).
public sealed class DevicePreviewSession
{
    private readonly PreviewRenderer _renderer;
    private readonly IPreviewDeviceSink? _sink;

    public DevicePreviewSession(PreviewRenderer renderer, IPreviewDeviceSink? sink)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        _renderer = renderer;
        _sink = sink;
    }

    public bool IsActive { get; private set; }

    // Last editor render sent to the device, before S02 encoding (P03).
    public Bgra32Image? LastRendered { get; private set; }

    public PreviewStartResult Start(OpenThemeDocument doc, IRenderData data, DateTime localNow)
    {
        if (_sink is null) return new(false, "No device connected.");
        if (!_sink.IsConnected) return new(false, "Device is not connected.");
        Bgra32Image image = _renderer.Render(doc, data, localNow);
        FrameDecision frame = new DeltaEncoder().Encode(null, image);
        LastRendered = image;
        _sink.ShowPreview(frame);
        IsActive = true;
        return new(true, null);
    }

    public void Stop()
    {
        if (!IsActive) return;
        IsActive = false;
        _sink?.RestoreActiveTheme();
    }
}
