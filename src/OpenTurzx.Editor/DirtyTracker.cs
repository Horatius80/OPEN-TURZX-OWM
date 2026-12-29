// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Editor;

public enum CloseChoice
{
    Save,
    DontSave,
    Cancel,
    Close,
}

public sealed record CloseQuestion(CloseChoice DefaultChoice, IReadOnlyList<CloseChoice> Choices);

// Dirty = model differs from the saved point, tracked by undo position (sec 3.5).
public sealed class DirtyTracker(EditorDocument document)
{
    public EditorDocument Document { get; } = document;

    public bool IsDirty => !Document.History.IsAtSavedPoint;

    public void MarkSaved() => Document.History.MarkSaved();

    // Clean: closes without asking. Dirty: asks with default Cancel (sec 3.5).
    public CloseChoice ResolveClose(Func<CloseQuestion, CloseChoice> ask)
    {
        if (!IsDirty)
        {
            return CloseChoice.Close;
        }
        return ask(new CloseQuestion(CloseChoice.Cancel,
            new[] { CloseChoice.Save, CloseChoice.DontSave, CloseChoice.Cancel }));
    }
}
