// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// One undoable model edit (sec 2.7). Do and Undo must be exact inverses on the model.
public interface IEditorCommand
{
    // Same non-null key within 1000 ms merges into one undo step (ED3). Null = never merges.
    string? MergeKey { get; }

    // Undo memory accounting for the memory guard (sec 2.7).
    long EstimatedBytes { get; }

    bool CanExecute(EditorDocument document);
    void Do(EditorDocument document);
    void Undo(EditorDocument document);
}
