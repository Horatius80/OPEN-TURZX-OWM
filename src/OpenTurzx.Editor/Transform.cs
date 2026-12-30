// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Resize / rotate commands (sec 2.3, E16).
public static class TransformController
{
    // Box kinds: width/height clamped to 1..8192. keepRatio (Shift) keeps the original aspect ratio.
    public static IEditorCommand? ResizeBox(EditorDocument document, string elementId, int width, int height,
        bool keepRatio)
    {
        if (document.IsEffectivelyLocked(elementId)) return null;
        (int ow, int oh) = document.Find(elementId) switch
        {
            OpenImageElement i => (i.Width, i.Height),
            OpenChartElement c => (c.Width, c.Height),
            _ => (0, 0),
        };
        if (ow <= 0 || oh <= 0)
        {
            return null;
        }
        if (keepRatio)
        {
            double s = Math.Max((double)width / ow, (double)height / oh);
            s = Math.Clamp(s, Math.Max(1.0 / ow, 1.0 / oh), Math.Min(8192.0 / ow, 8192.0 / oh));
            width = (int)Math.Round(ow * s);
            height = (int)Math.Round(oh * s);
        }
        return new ResizeBoxCommand(elementId, Math.Clamp(width, 1, 8192), Math.Clamp(height, 1, 8192));
    }

    // Ring: diameter clamped to 4..4096.
    public static IEditorCommand? ResizeRing(EditorDocument document, string elementId, int diameter) =>
        !document.IsEffectivelyLocked(elementId) && document.Find(elementId) is OpenRingElement
            ? new SetPropertyCommand(elementId, "Diameter", Math.Clamp(diameter, 4, 4096))
            : null;

    // Needle: diameter clamped to 24..4096.
    public static IEditorCommand? ResizeNeedle(EditorDocument document, string elementId, int diameter) =>
        !document.IsEffectivelyLocked(elementId) && document.Find(elementId) is OpenNeedleElement
            ? new SetPropertyCommand(elementId, "Diameter", Math.Clamp(diameter, 24, 4096))
            : null;

    // Bar: width/height map to length/thickness by direction (vertical swaps), clamped 1..8192; cornerRadius <= thickness/2.
    public static IEditorCommand? ResizeBar(EditorDocument document, string elementId, int width, int height)
    {
        if (document.IsEffectivelyLocked(elementId) || document.Find(elementId) is not OpenBarElement bar)
        {
            return null;
        }
        bool horizontal = bar.Direction is "ltr" or "rtl";
        int length = Math.Clamp(horizontal ? width : height, 1, 8192);
        int thickness = Math.Clamp(horizontal ? height : width, 1, 8192);
        return new CompositeCommand(new IEditorCommand[]
        {
            new SetPropertyCommand(elementId, "Length", length),
            new SetPropertyCommand(elementId, "Thickness", thickness),
            new SetPropertyCommand(elementId, "CornerRadius", Math.Min(bar.CornerRadius, thickness / 2)),
        }, null);
    }

    // Label/datetime/weather: font size whose measured height is closest to height (guess +-4, tie -> nearest guess), clamped 4..512.
    public static IEditorCommand? ResizeTextToHeight(EditorDocument document, string elementId, int height,
        Func<OpenElement, double> measuredHeight)
    {
        if (document.IsEffectivelyLocked(elementId)) return null;
        OpenElement? el = document.Find(elementId);
        OpenFont? font = el switch
        {
            OpenLabelElement l => l.Font,
            OpenDateTimeElement d => d.Font,
            OpenWeatherElement w => w.Font,
            _ => null,
        };
        if (el is null || font is null)
        {
            return null;
        }
        int original = font.Size;
        double cur = measuredHeight(el);
        if (cur <= 0)
        {
            return null;
        }
        int guess = (int)Math.Round(original * height / cur);
        int best = Math.Clamp(guess, 4, 512);
        double bestDiff = double.MaxValue;
        try
        {
            for (int s = Math.Clamp(guess - 4, 4, 512); s <= Math.Clamp(guess + 4, 4, 512); s++)
            {
                font.Size = s;
                double diff = Math.Abs(measuredHeight(el) - height);
                if (diff < bestDiff || (diff == bestDiff && Math.Abs(s - guess) < Math.Abs(best - guess)))
                {
                    (best, bestDiff) = (s, diff);
                }
            }
        }
        finally
        {
            font.Size = original;
        }
        return new SetPropertyCommand(elementId, "Font.Size", best);
    }

    // Target absolute angle; snap15 (Shift) rounds to 15 degrees; result clamped to -360..360.
    public static IEditorCommand? Rotate(EditorDocument document, string elementId, double degrees, bool snap15)
    {
        if (document.Find(elementId) is null || document.IsEffectivelyLocked(elementId))
        {
            return null;
        }
        if (snap15)
        {
            degrees = Math.Round(degrees / 15.0, MidpointRounding.AwayFromZero) * 15.0;
        }
        return new SetPropertyCommand(elementId, "Rotation", Math.Clamp(degrees, -360.0, 360.0));
    }
}
