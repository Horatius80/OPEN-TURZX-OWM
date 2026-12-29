// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public enum AlignMode { Left, HorizontalCentre, Right, Top, VerticalCentre, Bottom }

public enum DistributeAxis { Horizontal, Vertical }

// S15 2.1 AlignRef: Selection = union bounds (single: canvas); Key = primary item, never moves; Canvas = canvas rect.
public enum AlignRef { Selection, Key, Canvas }

// Align (sec 2.5, E14).
public static class AlignTool
{
    // Multi: aligns to the union of axis-aligned bounds. Single id: aligns to the canvas.
    // Returns one command for the whole operation.
    public static IEditorCommand? Align(EditorDocument document, IReadOnlyList<string> ids, AlignMode mode)
    {
        var items = ids.Distinct().Select(document.Find).OfType<OpenElement>().Where(e => e is not OpenVideoElement && !document.IsEffectivelyLocked(e.Id)).ToList();
        if (items.Count == 0)
        {
            return null;
        }
        double l, t, r, b;
        if (items.Count == 1)
        {
            (l, t, r, b) = (0, 0, document.Model.Canvas.Width, document.Model.Canvas.Height);
        }
        else
        {
            var bs = items.Select(it => ElementGeometry.Bounds(it)).ToList();
            (l, t, r, b) = (bs.Min(x => x.Left), bs.Min(x => x.Top), bs.Max(x => x.Right), bs.Max(x => x.Bottom));
        }
        var moves = new List<(string, int, int)>();
        foreach (OpenElement e in items)
        {
            var bb = ElementGeometry.Bounds(e);
            double dx = 0, dy = 0;
            switch (mode)
            {
                case AlignMode.Left: dx = l - bb.Left; break;
                case AlignMode.Right: dx = r - bb.Right; break;
                case AlignMode.HorizontalCentre: dx = (l + r) / 2 - (bb.Left + bb.Right) / 2; break;
                case AlignMode.Top: dy = t - bb.Top; break;
                case AlignMode.Bottom: dy = b - bb.Bottom; break;
                case AlignMode.VerticalCentre: dy = (t + b) / 2 - (bb.Top + bb.Bottom) / 2; break;
            }
            moves.Add((e.Id, (int)Math.Round(dx), (int)Math.Round(dy)));
        }
        var cmd = new MoveElementsCommand(moves);
        return cmd.CanExecute(document) ? cmd : null;
    }

    // S15 2.1 AlignRef overload. RED stub: compile-only.
    public static IEditorCommand? Align(EditorDocument document, IReadOnlyList<string> ids, AlignMode mode, AlignRef reference, string? keyId)
    {
        if (reference == AlignRef.Selection)
        {
            return Align(document, ids, mode);
        }
        var items = ids.Distinct().Select(document.Find).OfType<OpenElement>().Where(e => e is not OpenVideoElement && !document.IsEffectivelyLocked(e.Id)).ToList();
        if (items.Count == 0)
        {
            return null;
        }
        double l, t, r, b;
        if (reference == AlignRef.Canvas)
        {
            (l, t, r, b) = (0, 0, document.Model.Canvas.Width, document.Model.Canvas.Height);
        }
        else
        {
            OpenElement? key = keyId is null ? null : document.Find(keyId);
            if (key is null)
            {
                return null;
            }
            var kb = ElementGeometry.Bounds(key);
            (l, t, r, b) = (kb.Left, kb.Top, kb.Right, kb.Bottom);
            items = items.Where(e => e.Id != key.Id).ToList();
        }
        var moves = new List<(string, int, int)>();
        foreach (OpenElement e in items)
        {
            var bb = ElementGeometry.Bounds(e);
            double dx = 0, dy = 0;
            switch (mode)
            {
                case AlignMode.Left: dx = l - bb.Left; break;
                case AlignMode.Right: dx = r - bb.Right; break;
                case AlignMode.HorizontalCentre: dx = (l + r) / 2 - (bb.Left + bb.Right) / 2; break;
                case AlignMode.Top: dy = t - bb.Top; break;
                case AlignMode.Bottom: dy = b - bb.Bottom; break;
                case AlignMode.VerticalCentre: dy = (t + b) / 2 - (bb.Top + bb.Bottom) / 2; break;
            }
            moves.Add((e.Id, (int)Math.Round(dx), (int)Math.Round(dy)));
        }
        var cmd = new MoveElementsCommand(moves);
        return cmd.CanExecute(document) ? cmd : null;
    }
}

// Distribute (sec 2.5, E15).
public static class DistributeTool
{
    // Enabled only for n >= 3.
    public static bool IsEnabled(EditorDocument document, IReadOnlyList<string> ids, DistributeAxis axis) =>
        ids.Distinct().Count(i => document.Find(i) is not null && !document.IsEffectivelyLocked(i)) >= 3;

    // Orders by centre along the axis; first and last stay; interior placed for equal gaps (+-1 px).
    public static IEditorCommand? Distribute(EditorDocument document, IReadOnlyList<string> ids, DistributeAxis axis)
    {
        if (!IsEnabled(document, ids, axis))
        {
            return null;
        }
        bool h = axis == DistributeAxis.Horizontal;
        var items = ids.Distinct().Select(document.Find).OfType<OpenElement>()
            .Where(e => !document.IsEffectivelyLocked(e.Id))
            .Select(e =>
            {
                var bb = ElementGeometry.Bounds(e);
                double s = h ? bb.Left : bb.Top, en = h ? bb.Right : bb.Bottom;
                return (E: e, Start: s, Size: en - s);
            })
            .OrderBy(x => x.Start + x.Size / 2)
            .ToList();
        double gap = (items[^1].Start + items[^1].Size - items[0].Start - items.Sum(x => x.Size)) / (items.Count - 1);
        var moves = new List<(string, int, int)>();
        double pos = items[0].Start + items[0].Size + gap;
        for (int i = 1; i < items.Count - 1; i++)
        {
            int d = (int)Math.Round(pos - items[i].Start);
            moves.Add((items[i].E.Id, h ? d : 0, h ? 0 : d));
            pos += items[i].Size + gap;
        }
        var cmd = new MoveElementsCommand(moves);
        return cmd.CanExecute(document) ? cmd : null;
    }
}
