// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public sealed class SetElementLockedCommand(string elementId, bool locked) : IEditorCommand
{
    private bool _old;
    public string ElementId => elementId;
    public bool Locked => locked;
    public string? MergeKey => null;
    public long EstimatedBytes => 64;

    public bool CanExecute(EditorDocument document) =>
        document.Find(elementId) is { } e && e.Locked != locked;

    public void Do(EditorDocument document)
    {
        OpenElement e = document.Find(elementId)!;
        _old = e.Locked;
        e.Locked = locked;
    }

    public void Undo(EditorDocument document)
    {
        if (document.Find(elementId) is { } e) e.Locked = _old;
    }
}

public sealed class SetLayerLockedCommand(string layerId, bool locked) : IEditorCommand
{
    private bool _old;
    public string LayerId => layerId;
    public bool Locked => locked;
    public string? MergeKey => null;
    public long EstimatedBytes => 64;

    public bool CanExecute(EditorDocument document) =>
        document.FindLayer(layerId) is { } l && l.Locked != locked;

    public void Do(EditorDocument document)
    {
        OpenLayer l = document.FindLayer(layerId)!;
        _old = l.Locked;
        l.Locked = locked;
    }

    public void Undo(EditorDocument document)
    {
        if (document.FindLayer(layerId) is { } l) l.Locked = _old;
    }
}

public sealed class SetLayerVisibleCommand(string layerId, bool visible) : IEditorCommand
{
    private bool _old;
    public string LayerId => layerId;
    public bool Visible => visible;
    public string? MergeKey => null;
    public long EstimatedBytes => 64;

    public bool CanExecute(EditorDocument document) =>
        document.FindLayer(layerId) is { } l && l.Visible != visible;

    public void Do(EditorDocument document)
    {
        OpenLayer l = document.FindLayer(layerId)!;
        _old = l.Visible;
        l.Visible = visible;
    }

    public void Undo(EditorDocument document)
    {
        if (document.FindLayer(layerId) is { } l) l.Visible = _old;
    }
}

public sealed class AddLayerCommand(string name) : IEditorCommand
{
    private OpenLayer? _layer;
    public string? LayerId => _layer?.Id;
    public string? MergeKey => null;
    public long EstimatedBytes => 128;

    public bool CanExecute(EditorDocument document) =>
        document.UserLayerCount < EditorDocument.MaxUserLayers;

    public void Do(EditorDocument document)
    {
        _layer ??= new OpenLayer
        {
            Id = document.NewUniqueLayerId(),
            Name = string.IsNullOrWhiteSpace(name) ? $"Layer {document.UserLayerCount + 1}" : name.Trim(),
            Visible = true,
        };
        var list = new List<OpenLayer>(document.Layers) { _layer };
        document.SetLayers(list);
    }

    public void Undo(EditorDocument document)
    {
        if (_layer is null) return;
        var list = document.Layers.Where(l => l.Id != _layer.Id).ToList();
        document.SetLayers(list);
    }
}

public sealed class RemoveLayerCommand(string layerId) : IEditorCommand
{
    private OpenLayer? _removed;
    private int _removedIndex;
    private List<(string ElementId, string? OldLayerId)> _moved = [];
    private List<OpenElement>? _prevOrder;

    public string LayerId => layerId;
    public string? MergeKey => null;
    public long EstimatedBytes => 256;

    public bool CanExecute(EditorDocument document) =>
        document.FindLayer(layerId) is { IsBackground: false } && document.UserLayerCount > 1;

    public void Do(EditorDocument document)
    {
        var layers = new List<OpenLayer>(document.Layers);
        _removedIndex = layers.FindIndex(l => l.Id == layerId);
        if (_removedIndex < 0) return;
        _removed = layers[_removedIndex];
        _prevOrder = new List<OpenElement>(document.Elements);

        layers.RemoveAt(_removedIndex);
        document.SetLayers(layers);

        string fallbackId = layers.Last(l => !l.IsBackground).Id;
        _moved = [];
        foreach (OpenElement e in document.Elements)
        {
            if (string.Equals(e.LayerId, layerId, StringComparison.Ordinal))
            {
                _moved.Add((e.Id, e.LayerId));
                e.LayerId = fallbackId;
            }
        }
        document.SyncElementOrderToLayers();
    }

    public void Undo(EditorDocument document)
    {
        if (_removed is null) return;
        var layers = new List<OpenLayer>(document.Layers);
        layers.Insert(Math.Clamp(_removedIndex, 0, layers.Count), _removed);
        document.SetLayers(layers);
        foreach ((string eid, string? oldLid) in _moved)
        {
            if (document.Find(eid) is { } e) e.LayerId = oldLid;
        }
        if (_prevOrder is not null) document.SetElements(_prevOrder);
    }
}

public sealed class RenameLayerCommand(string layerId, string newName) : IEditorCommand
{
    private string _oldName = "";
    public string LayerId => layerId;
    public string? MergeKey => null;
    public long EstimatedBytes => 96;

    public bool CanExecute(EditorDocument document) =>
        !string.IsNullOrWhiteSpace(newName)
        && document.FindLayer(layerId) is { IsBackground: false } l
        && !string.Equals(l.Name, newName.Trim(), StringComparison.Ordinal);

    public void Do(EditorDocument document)
    {
        OpenLayer l = document.FindLayer(layerId)!;
        _oldName = l.Name;
        l.Name = newName.Trim();
    }

    public void Undo(EditorDocument document)
    {
        if (document.FindLayer(layerId) is { } l) l.Name = _oldName;
    }
}

public sealed class ReorderLayerCommand(string layerId, int targetIndex) : IEditorCommand
{
    private int _from = -1;
    private int _to = -1;
    private List<OpenElement>? _prevOrder;

    public string LayerId => layerId;
    public string? MergeKey => null;
    public long EstimatedBytes => 192;

    public bool CanExecute(EditorDocument document)
    {
        if (document.FindLayer(layerId) is not { IsBackground: false }) return false;
        int from = FindIndex(document, layerId);
        int to = Math.Clamp(targetIndex, 1, document.Layers.Count - 1);
        return from >= 1 && to != from;
    }

    public void Do(EditorDocument document)
    {
        var layers = new List<OpenLayer>(document.Layers);
        _from = FindIndex(document, layerId);
        _to = Math.Clamp(targetIndex, 1, layers.Count - 1);
        _prevOrder = new List<OpenElement>(document.Elements);
        OpenLayer item = layers[_from];
        layers.RemoveAt(_from);
        layers.Insert(_to, item);
        document.SetLayers(layers);
        document.SyncElementOrderToLayers();
    }

    public void Undo(EditorDocument document)
    {
        var layers = new List<OpenLayer>(document.Layers);
        OpenLayer item = layers[_to];
        layers.RemoveAt(_to);
        layers.Insert(_from, item);
        document.SetLayers(layers);
        if (_prevOrder is not null) document.SetElements(_prevOrder);
    }

    private static int FindIndex(EditorDocument doc, string id)
    {
        for (int i = 0; i < doc.Layers.Count; i++)
            if (string.Equals(doc.Layers[i].Id, id, StringComparison.Ordinal)) return i;
        return -1;
    }
}

public sealed class MoveElementToLayerCommand(string elementId, string targetLayerId) : IEditorCommand
{
    private string? _oldLayerId;
    private List<OpenElement>? _prevOrder;

    public string ElementId => elementId;
    public string TargetLayerId => targetLayerId;
    public string? MergeKey => null;
    public long EstimatedBytes => 192;

    public bool CanExecute(EditorDocument document) =>
        document.Find(elementId) is { } e
        && !document.IsEffectivelyLocked(elementId)
        && document.FindLayer(targetLayerId) is { Locked: false }
        && !string.Equals(e.LayerId, targetLayerId, StringComparison.Ordinal);

    public void Do(EditorDocument document)
    {
        OpenElement e = document.Find(elementId)!;
        _oldLayerId = e.LayerId;
        _prevOrder = new List<OpenElement>(document.Elements);
        e.LayerId = targetLayerId;
        document.SyncElementOrderToLayers();
    }

    public void Undo(EditorDocument document)
    {
        if (document.Find(elementId) is { } e) e.LayerId = _oldLayerId;
        if (_prevOrder is not null) document.SetElements(_prevOrder);
    }
}
