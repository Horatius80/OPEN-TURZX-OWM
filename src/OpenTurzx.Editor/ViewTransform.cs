// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Canvas zoom mapping (sec 2.1, E33). Zoom never touches the model (P04).
public sealed class ViewTransform
{
    public const int MinPercent = 25;
    public const int MaxPercent = 800;

    public double Zoom { get; private set; } = 1.0;

    public void SetZoomPercent(int percent) => Zoom = Math.Clamp(percent, MinPercent, MaxPercent) / 100.0;

    // Fit: largest zoom that shows the whole canvas inside the viewport.
    public void FitToViewport(int canvasWidth, int canvasHeight, int viewportWidth, int viewportHeight)
    {
        if (canvasWidth <= 0 || canvasHeight <= 0)
        {
            return;
        }
        Zoom = Math.Clamp(Math.Min((double)viewportWidth / canvasWidth, (double)viewportHeight / canvasHeight),
            MinPercent / 100.0, MaxPercent / 100.0);
    }

    // 100 %.
    public void ActualSize() => Zoom = 1.0;

    public double ToLogical(double screenPx) => screenPx / Zoom;

    public double ToScreen(double logicalPx) => logicalPx * Zoom;
}
