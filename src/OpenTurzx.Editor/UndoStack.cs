// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Command history (sec 2.7, ED3). Unbounded except the memory guard.
public sealed class UndoStack(EditorDocument document, IEditorClock clock, long undoMemoryLimitBytes)
{
    public static readonly TimeSpan MergeWindow = TimeSpan.FromMilliseconds(1000); // ED3

    private sealed class Entry
    {
        public List<IEditorCommand> Commands { get; } = new();
        public string? MergeKey { get; init; }
        public string? SessionKey { get; set; }
        public DateTimeOffset LastTime { get; set; }
        public long Bytes { get; set; }
        public string[] SelectionBefore { get; init; } = Array.Empty<string>();
        public string[] SelectionAfter { get; set; } = Array.Empty<string>();
    }

    private readonly List<Entry> _undo = new();
    private readonly List<Entry> _redo = new();
    private long _bytes;
    private object? _savedTop;
    private bool _savedValid = true;

    // Saved-point marker (sec 3.5): clean when the undo position equals the position at the last save.
    public bool IsAtSavedPoint => _savedValid && ReferenceEquals(_undo.Count > 0 ? _undo[^1] : null, _savedTop);

    public void MarkSaved()
    {
        _savedTop = _undo.Count > 0 ? _undo[^1] : null;
        _savedValid = true;
    }

    public void MarkUnsaved() => _savedValid = false;

    public EditorDocument Document => document;
    public IEditorClock Clock => clock;
    public long UndoMemoryLimitBytes => undoMemoryLimitBytes;

    public int UndoDepth => _undo.Count;
    public int RedoDepth => _redo.Count;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    // Set when the memory guard drops the oldest commands (U03).
    public string? StatusNote { get; private set; }

    private string? _pendingSession;

    // S15 P7-P9: the next recorded command belongs to this edit session; it merges into the previous entry of the same session key regardless of time.
    public void BeginEditSession(string key) => _pendingSession = key;

    // Ends the current edit session: later commands start a new undo step.
    public void EndEditSession()
    {
        _pendingSession = null;
        if (_undo.Count > 0)
        {
            _undo[^1].SessionKey = null;
        }
    }

    // Called after command.Do; selectionBefore was captured before Do. Clears redo (sec 2.7).
    internal void Record(IEditorCommand command, string[] selectionBefore)
    {
        DateTimeOffset now = clock.UtcNow;
        _redo.Clear();
        Entry? top = _undo.Count > 0 ? _undo[^1] : null;
        string? session = _pendingSession;
        _pendingSession = null;
        bool sessionMerge = session is not null && top?.SessionKey == session && command.MergeKey is not null && top.MergeKey == command.MergeKey;
        if (top is not null && !ReferenceEquals(top, _savedTop) && command.MergeKey is not null && top.MergeKey == command.MergeKey
            && (sessionMerge || now - top.LastTime < MergeWindow))
        {
            top.Commands.Add(command);
            top.LastTime = now;
            top.Bytes += command.EstimatedBytes;
            top.SelectionAfter = document.Selection.Ids.ToArray();
            _bytes += command.EstimatedBytes;
        }
        else
        {
            var e = new Entry
            {
                MergeKey = command.MergeKey,
                SessionKey = session,
                LastTime = now,
                Bytes = command.EstimatedBytes,
                SelectionBefore = selectionBefore,
                SelectionAfter = document.Selection.Ids.ToArray(),
            };
            e.Commands.Add(command);
            _undo.Add(e);
            _bytes += e.Bytes;
        }
        while (_bytes > undoMemoryLimitBytes && _undo.Count > 1)
        {
            _bytes -= _undo[0].Bytes;
            if (ReferenceEquals(_undo[0], _savedTop) || _savedTop is null)
            {
                _savedValid = false;
            }
            _undo.RemoveAt(0);
            StatusNote = "Oldest undo steps were dropped (undo memory limit reached).";
        }
    }

    public bool Undo()
    {
        if (_undo.Count == 0)
        {
            return false;
        }
        Entry e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _bytes -= e.Bytes;
        for (int i = e.Commands.Count - 1; i >= 0; i--)
        {
            e.Commands[i].Undo(document);
        }
        document.Selection.SetIds(e.SelectionBefore.Where(id => document.Find(id) is not null));
        _redo.Add(e);
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0)
        {
            return false;
        }
        Entry e = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (IEditorCommand c in e.Commands)
        {
            c.Do(document);
        }
        document.Selection.SetIds(e.SelectionAfter.Where(id => document.Find(id) is not null));
        _undo.Add(e);
        _bytes += e.Bytes;
        return true;
    }

    // Undo the top entry and drop it from history (no ghost redo); redo stack stays as before.
    public void Discard()
    {
        if (_undo.Count == 0)
        {
            return;
        }
        Entry e = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _bytes -= e.Bytes;
        for (int i = e.Commands.Count - 1; i >= 0; i--)
        {
            e.Commands[i].Undo(document);
        }
        document.Selection.SetIds(e.SelectionBefore);
    }
}
