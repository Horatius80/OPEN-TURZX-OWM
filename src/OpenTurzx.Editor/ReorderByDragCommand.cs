// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// List drag (ED4, E06): moves one element to a target list index.
public sealed class ReorderByDragCommand(string elementId, int targetIndex) : IEditorCommand
{
    private int _from = -1;
    private int _to = -1;

    public string ElementId => elementId;

    public int TargetIndex => targetIndex;

    public string? MergeKey => null;
    public long EstimatedBytes => 128;

    public bool CanExecute(EditorDocument document)
    {
        int i = document.IndexOf(elementId);
        return i >= 0 && !document.IsEffectivelyLocked(elementId) && Math.Clamp(targetIndex, 0, document.Elements.Count - 1) != i;
    }

    public void Do(EditorDocument document)
    {
        _from = document.IndexOf(elementId);
        _to = Math.Clamp(targetIndex, 0, document.Elements.Count - 1);
        document.Move(_from, _to);
    }

    public void Undo(EditorDocument document) => document.Move(_to, _from);
}
