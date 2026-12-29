// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Moves elements by per-id integer deltas as one undo step (drag, nudge, align, distribute).
public sealed class MoveElementsCommand(IReadOnlyList<(string Id, int Dx, int Dy)> moves, string? mergeKey = null)
    : IEditorCommand
{
    public IReadOnlyList<(string Id, int Dx, int Dy)> Moves => moves;
    public string? MergeKey => mergeKey;
    public long EstimatedBytes => 64 + 16L * moves.Count;
    public bool CanExecute(EditorDocument document) =>
        moves.Any(m => (m.Dx != 0 || m.Dy != 0) && document.IndexOf(m.Id) >= 0 && !document.IsEffectivelyLocked(m.Id));

    public void Do(EditorDocument document) => Apply(document, 1);

    public void Undo(EditorDocument document) => Apply(document, -1);

    private void Apply(EditorDocument document, int sign)
    {
        foreach ((string id, int dx, int dy) in moves)
        {
            if (document.Find(id) is { } e)
            {
                e.X += sign * dx;
                e.Y += sign * dy;
            }
        }
    }
}

public sealed class ResizeBoxCommand(string elementId, int width, int height) : IEditorCommand
{
    private int _ow;
    private int _oh;

    public string? MergeKey => $"{elementId}:size";
    public long EstimatedBytes => 96;
    public bool CanExecute(EditorDocument document) => !document.IsEffectivelyLocked(elementId) && document.Find(elementId) is OpenImageElement or OpenChartElement;

    public void Do(EditorDocument document)
    {
        switch (document.Find(elementId))
        {
            case OpenImageElement i:
                (_ow, _oh) = (i.Width, i.Height);
                (i.Width, i.Height) = (width, height);
                break;
            case OpenChartElement c:
                (_ow, _oh) = (c.Width, c.Height);
                (c.Width, c.Height) = (width, height);
                break;
        }
    }

    public void Undo(EditorDocument document)
    {
        switch (document.Find(elementId))
        {
            case OpenImageElement i:
                (i.Width, i.Height) = (_ow, _oh);
                break;
            case OpenChartElement c:
                (c.Width, c.Height) = (_ow, _oh);
                break;
        }
    }
}

public sealed class SetCanvasCommand(int width, int height) : IEditorCommand
{
    private int _ow;
    private int _oh;

    public string? MergeKey => null;
    public long EstimatedBytes => 64;
    public bool CanExecute(EditorDocument document) => true;

    public void Do(EditorDocument document)
    {
        (_ow, _oh) = (document.Model.Canvas.Width, document.Model.Canvas.Height);
        (document.Model.Canvas.Width, document.Model.Canvas.Height) = (width, height);
    }

    public void Undo(EditorDocument document) =>
        (document.Model.Canvas.Width, document.Model.Canvas.Height) = (_ow, _oh);
}
