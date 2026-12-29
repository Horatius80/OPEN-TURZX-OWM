// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
namespace OpenTurzx.Editor;

// Snapping (sec 2.4, E17).
public sealed class Snapper(EditorDocument document)
{
    public EditorDocument Document => document;

    public const double ThresholdScreenPx = 6;

    // 0 = grid off; otherwise 1..256.
    public int GridStep { get; set; }

    // Candidates: canvas edges/centre, unselected elements' edges/centres, grid. Uses the moving element's
    // axis-aligned size. altDisables = Alt held (no snapping). Threshold is ThresholdScreenPx / zoom logical px.
    public (int X, int Y) Snap(string movingId, int x, int y, double zoom, bool altDisables)
    {
        var mover = document.Find(movingId);
        if (altDisables || mover is null || zoom <= 0)
        {
            return (x, y);
        }
        double thr = ThresholdScreenPx / zoom;
        var mb = ElementGeometry.Bounds(mover);
        double ox = mb.Left - mover.X, oy = mb.Top - mover.Y, w = mb.Right - mb.Left, h = mb.Bottom - mb.Top;

        var xs = new List<double> { 0, document.Model.Canvas.Width / 2.0, document.Model.Canvas.Width };
        var ys = new List<double> { 0, document.Model.Canvas.Height / 2.0, document.Model.Canvas.Height };
        foreach (var e in document.Elements)
        {
            if (e.Id == movingId || document.Selection.Ids.Contains(e.Id) || !e.Visible)
            {
                continue;
            }
            var b = ElementGeometry.Bounds(e);
            xs.AddRange(new[] { b.Left, (b.Left + b.Right) / 2, b.Right });
            ys.AddRange(new[] { b.Top, (b.Top + b.Bottom) / 2, b.Bottom });
        }
        return ((int)Math.Round(x + Best(x + ox, w, xs, thr)), (int)Math.Round(y + Best(y + oy, h, ys, thr)));
    }

    private double Best(double start, double size, List<double> targets, double thr)
    {
        double best = 0, bestAbs = double.MaxValue;
        void Consider(double d)
        {
            if (Math.Abs(d) <= thr && Math.Abs(d) < bestAbs)
            {
                (best, bestAbs) = (d, Math.Abs(d));
            }
        }
        if (GridStep > 0)
        {
            Consider(Math.Round(start / GridStep) * GridStep - start);
        }
        foreach (double off in new[] { 0, size / 2, size })
        {
            foreach (double t in targets)
            {
                Consider(t - (start + off));
            }
        }
        return best;
    }

    // Snap lines (canvas edges/centre + unselected visible elements edges/centres) for the gesture layer.
    public (List<double> Xs, List<double> Ys) Targets(Func<OpenElement, (double L, double T, double R, double B)> bounds)
    {
        var xs = new List<double> { 0, document.Model.Canvas.Width / 2.0, document.Model.Canvas.Width };
        var ys = new List<double> { 0, document.Model.Canvas.Height / 2.0, document.Model.Canvas.Height };
        foreach (var e in document.Elements)
        {
            if (document.Selection.Ids.Contains(e.Id) || !e.Visible)
            {
                continue;
            }
            var b = bounds(e);
            xs.AddRange(new[] { b.L, (b.L + b.R) / 2, b.R });
            ys.AddRange(new[] { b.T, (b.T + b.B) / 2, b.B });
        }
        return (xs, ys);
    }

    // Smallest correction (|d| <= thr, inclusive) moving any line onto a target; Guide = the target hit.
    public static (double D, double? Guide) SnapAxis(IEnumerable<double> lines, List<double> targets, double thr)
    {
        double best = 0, bestAbs = double.MaxValue;
        double? guide = null;
        foreach (double l in lines)
        {
            foreach (double t in targets)
            {
                double d = t - l;
                if (Math.Abs(d) <= thr + 1e-9 && Math.Abs(d) < bestAbs)
                {
                    (best, bestAbs, guide) = (d, Math.Abs(d), t);
                }
            }
        }
        return (best, guide);
    }
}
