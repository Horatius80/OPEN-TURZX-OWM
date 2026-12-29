// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Canvas drag (sec 2.2-2.3, E03, E04). Preview only until Release; one command on Release.
public sealed class DragController(EditorDocument document, ViewTransform view)
{
    private string? _id;
    private double _startX;
    private double _startY;
    private double _dx;
    private double _dy;
    private bool _passed;

    public EditorDocument Document => document;

    public ViewTransform View => view;

    public const double ThresholdScreenPx = 3;

    public bool IsActive => _id is not null;

    // Screen delta since Begin (preview only; the model is untouched until Release).
    public (double X, double Y) ScreenDelta => (_dx, _dy);

    // False when the element is locked, hidden or missing (E23).
    public bool Begin(string elementId, double screenX, double screenY)
    {
        var e = document.Find(elementId);
        if (e is null || !document.IsEffectivelyVisible(elementId) || document.IsEffectivelyLocked(elementId))
        {
            return false;
        }
        _id = elementId;
        (_startX, _startY) = (screenX, screenY);
        (_dx, _dy) = (0, 0);
        _passed = false;
        return true;
    }

    // Accumulates screen delta; logical conversion keeps sub-pixel remainders.
    public void Move(double screenX, double screenY)
    {
        if (_id is null)
        {
            return;
        }
        _dx = screenX - _startX;
        _dy = screenY - _startY;
        if (Math.Max(Math.Abs(_dx), Math.Abs(_dy)) >= ThresholdScreenPx)
        {
            _passed = true;
        }
    }

    // Executes exactly one move command when the drag passed the threshold. True when executed.
    public bool Release()
    {
        if (_id is null)
        {
            return false;
        }
        string id = _id;
        bool passed = _passed;
        _id = null;
        _passed = false;
        if (!passed)
        {
            return false;
        }
        int dx = (int)Math.Round(view.ToLogical(_dx), MidpointRounding.AwayFromZero);
        int dy = (int)Math.Round(view.ToLogical(_dy), MidpointRounding.AwayFromZero);
        if (dx == 0 && dy == 0)
        {
            return false;
        }
        IEnumerable<string> ids = document.Selection.Ids.Contains(id) ? document.Selection.Ids : new[] { id };
        var moves = ids.Where(i => document.Find(i) is not null && !document.IsEffectivelyLocked(i))
            .Select(i => (i, dx, dy)).ToArray();
        if (moves.Length == 0)
        {
            return false;
        }
        document.Execute(new MoveElementsCommand(moves));
        return true;
    }

    // Esc: model unchanged, no command.
    public void Cancel()
    {
        _id = null;
        _passed = false;
    }
}
