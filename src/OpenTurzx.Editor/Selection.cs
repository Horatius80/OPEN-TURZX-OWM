// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// Ordered set of element ids (sec 2.2). Changes are not commands.
public sealed class Selection(EditorDocument document)
{
    private List<string> _ids = new();

    public EditorDocument Document => document;

    public IReadOnlyList<string> Ids => _ids;

    public void SetIds(IEnumerable<string> ids) => _ids = ids.Distinct().ToList();

    // Plain click (E01): replaces the selection with one id.
    public void SelectOnly(string elementId) => _ids = new List<string> { elementId };

    // Ctrl+click (E13): adds the id when absent, removes it when present.
    public void Toggle(string elementId)
    {
        if (!_ids.Remove(elementId))
        {
            _ids.Add(elementId);
        }
    }

    // Shift+click in the list (E13): inclusive range in list order.
    public void SelectRange(string fromId, string toId)
    {
        int a = document.IndexOf(fromId);
        int b = document.IndexOf(toId);
        if (a < 0 || b < 0)
        {
            return;
        }
        (int lo, int hi) = a <= b ? (a, b) : (b, a);
        _ids = document.Elements.Skip(lo).Take(hi - lo + 1).Select(e => e.Id).ToList();
    }

    // Ctrl+A (E13): all ids in list order.
    public void SelectAll() => _ids = document.Elements.Where(e => !document.IsEffectivelyLocked(e.Id)).Select(e => e.Id).ToList();

    public void Clear() => _ids = new List<string>();
}
