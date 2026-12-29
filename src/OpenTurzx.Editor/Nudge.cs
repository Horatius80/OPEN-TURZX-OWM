// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Arrow nudge of the selection (sec 2.3, E35). Bursts merge through the command MergeKey (ED3).
public sealed class NudgeController(EditorDocument document)
{
    public EditorDocument Document => document;

    public const int Step = 1;
    public const int ShiftStep = 10;

    // dirX, dirY in {-1, 0, 1}. Each press is one command; presses within the merge window share one undo step.
    public bool Nudge(int dirX, int dirY, bool shift)
    {
        int step = shift ? ShiftStep : Step;
        string[] ids = document.Selection.Ids.Where(id => document.Find(id) is not null && !document.IsEffectivelyLocked(id))
            .ToArray();
        int dx = Math.Sign(dirX) * step, dy = Math.Sign(dirY) * step;
        if (ids.Length == 0 || (dx == 0 && dy == 0))
        {
            return false;
        }
        document.Execute(new MoveElementsCommand(ids.Select(id => (id, dx, dy)).ToArray(),
            "nudge:" + string.Join(",", ids)));
        return true;
    }
}
