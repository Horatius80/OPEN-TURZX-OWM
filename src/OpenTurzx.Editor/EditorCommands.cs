// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// E1a commands (ED2). Each command is one undo step and mutates the model only via Do/Undo.

public sealed class AddElementCommand(OpenElement element) : IEditorCommand
{
    public OpenElement Element => element;
    public string? MergeKey => null;
    public long EstimatedBytes => 1024;
    public bool CanExecute(EditorDocument document) => document.IndexOf(element.Id) < 0;
    public void Do(EditorDocument document)
    {
        if (document.Layers.Count > 0 && string.IsNullOrEmpty(element.LayerId))
        {
            OpenLayer? target = document.Layers.LastOrDefault(l => !l.IsBackground && !l.Locked)
                ?? document.Layers.LastOrDefault(l => !l.IsBackground)
                ?? document.Layers[^1];
            element.LayerId = target.Id;
        }
        document.InsertAt(document.Elements.Count, element);
        document.SyncElementOrderToLayers();
    }

    public void Undo(EditorDocument document)
    {
        int i = document.IndexOf(element.Id);
        if (i >= 0)
        {
            document.RemoveAt(i);
        }
    }
}

public sealed class DeleteElementCommand(string elementId) : IEditorCommand
{
    private OpenElement? _element;
    private int _index;

    public string ElementId => elementId;
    public string? MergeKey => null;
    public long EstimatedBytes => 1024;
    public bool CanExecute(EditorDocument document) => document.IndexOf(elementId) >= 0 && !document.IsEffectivelyLocked(elementId);

    public void Do(EditorDocument document)
    {
        _index = document.IndexOf(elementId);
        _element = document.Elements[_index];
        document.RemoveAt(_index);
    }

    public void Undo(EditorDocument document) => document.InsertAt(_index, _element!);
}

// Deep copy directly above the source (list index + 1), offset +10/+10, new unique id (E10).
public sealed class DuplicateElementCommand(string sourceId, string titleSuffix) : IEditorCommand
{
    private OpenElement? _copy;

    public string SourceId => sourceId;
    public string TitleSuffix => titleSuffix;

    // Id of the copy after Do; reused on Redo.
    public string? CopyId => _copy?.Id;
    public string? MergeKey => null;
    public long EstimatedBytes => 1024;
    public bool CanExecute(EditorDocument document) => document.IndexOf(sourceId) >= 0;

    public void Do(EditorDocument document)
    {
        int index = document.IndexOf(sourceId);
        if (_copy is null)
        {
            OpenElement source = document.Elements[index];
            _copy = document.CloneElement(source);
            _copy.Id = document.NewUniqueId(source.Id);
            _copy.Title = CopyPlacement.NextName(document, source);
            _copy.Locked = false;
            _copy.X = source.X + 10;
            _copy.Y = source.Y + 10;
        }
        document.InsertAt(CopyPlacement.InsertIndex(document, _copy), _copy);
    }

    public void Undo(EditorDocument document)
    {
        int i = document.IndexOf(_copy!.Id);
        if (i >= 0)
        {
            document.RemoveAt(i);
        }
    }
}

// Reorder family (E05, E06). List index 0 = first item. Up/Down = neighbour swap, disabled at the ends.
public abstract class ElementOrderCommand(string elementId) : IEditorCommand
{
    private int _from = -1;
    private int _to = -1;

    public string ElementId => elementId;
    public string? MergeKey => null;
    public long EstimatedBytes => 64;

    // Target index for the current list state.
    protected abstract int Target(int index, int count);

    public virtual bool CanExecute(EditorDocument document)
    {
        int i = document.IndexOf(elementId);
        return i >= 0 && !document.IsEffectivelyLocked(elementId) && Target(i, document.Elements.Count) != i;
    }

    public virtual void Do(EditorDocument document)
    {
        _from = document.IndexOf(elementId);
        _to = Target(_from, document.Elements.Count);
        document.Move(_from, _to);
    }

    public virtual void Undo(EditorDocument document) => document.Move(_to, _from);
}

public sealed class ReorderUpCommand(string elementId) : ElementOrderCommand(elementId)
{
    protected override int Target(int index, int count) => Math.Max(index - 1, 0);
}

public sealed class ReorderDownCommand(string elementId) : ElementOrderCommand(elementId)
{
    protected override int Target(int index, int count) => Math.Min(index + 1, count - 1);
}

public sealed class ReorderToFrontCommand(string elementId) : ElementOrderCommand(elementId)
{
    protected override int Target(int index, int count) => count - 1;
}

public sealed class ReorderToBackCommand(string elementId) : ElementOrderCommand(elementId)
{
    protected override int Target(int index, int count) => 0;
}

public sealed class BringForwardCommand(string elementId) : ElementOrderCommand(elementId)
{
    protected override int Target(int index, int count) => Math.Min(index + 1, count - 1);
}

public sealed class SendBackwardCommand(string elementId) : ElementOrderCommand(elementId)
{
    protected override int Target(int index, int count) => Math.Max(index - 1, 0);
}

// Property edit by dotted S03 path, e.g. "x", "y", "font.color" (E08, E09). Same MergeKey = coalescing (ED3).
public sealed class SetPropertyCommand(string elementId, string propertyPath, object? value) : IEditorCommand
{
    private object? _old;

    public string ElementId => elementId;
    public string PropertyPath => propertyPath;
    public object? Value => value;
    public string? MergeKey => $"{elementId}:{propertyPath}";
    public long EstimatedBytes => 128;

    public bool CanExecute(EditorDocument document) =>
        document.Find(elementId) is { } e && !document.IsEffectivelyLocked(elementId) && Resolve(e, out _, out _);

    public void Do(EditorDocument document)
    {
        Resolve(document.Find(elementId)!, out object target, out PropertyInfo prop);
        _old = prop.GetValue(target);
        prop.SetValue(target, ConvertValue(prop.PropertyType));
    }

    public void Undo(EditorDocument document)
    {
        Resolve(document.Find(elementId)!, out object target, out PropertyInfo prop);
        prop.SetValue(target, _old);
    }

    private object? ConvertValue(Type type)
    {
        if (value is null)
        {
            return null;
        }
        Type t = Nullable.GetUnderlyingType(type) ?? type;
        return t.IsInstanceOfType(value)
            ? value
            : Convert.ChangeType(value, t, System.Globalization.CultureInfo.InvariantCulture);
    }

    private bool Resolve(object root, out object target, out PropertyInfo prop)
    {
        target = root;
        prop = null!;
        string[] parts = propertyPath.Split('.');
        for (int i = 0; i < parts.Length; i++)
        {
            PropertyInfo? p = target.GetType().GetProperty(parts[i],
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (p is null || !p.CanRead || (i == parts.Length - 1 && !p.CanWrite))
            {
                return false;
            }
            if (i == parts.Length - 1)
            {
                prop = p;
                return true;
            }
            object? next = p.GetValue(target);
            if (next is null)
            {
                return false;
            }
            target = next;
        }
        return false;
    }
}

public sealed class SetVisibleCommand(string elementId, bool visible) : IEditorCommand
{
    private bool _old;

    public string ElementId => elementId;
    public bool Visible => visible;
    public string? MergeKey => null;
    public long EstimatedBytes => 64;
    public bool CanExecute(EditorDocument document) => document.IndexOf(elementId) >= 0;

    public void Do(EditorDocument document)
    {
        OpenElement e = document.Find(elementId)!;
        _old = e.Visible;
        e.Visible = visible;
    }

    public void Undo(EditorDocument document) => document.Find(elementId)!.Visible = _old;
}

// Sort layers by type: video first, then bar/ring/image, then chart, then the rest; stable inside a band.
public sealed class SortByTypeCommand : IEditorCommand
{
    private string[] _before = [];
    private string[] _after = [];

    public string? MergeKey => null;
    public long EstimatedBytes => 64;

    private static int Band(OpenElement e) => e.Kind switch
    {
        "video" => 0,
        "bar" or "ring" or "needle" or "image" => 1,
        "chart" => 2,
        _ => 3,
    };

    private static string[] Sorted(EditorDocument document) =>
        document.Elements.OrderBy(Band).Select(e => e.Id).ToArray();

    public bool CanExecute(EditorDocument document) =>
        !Sorted(document).SequenceEqual(document.Elements.Select(e => e.Id));

    public void Do(EditorDocument document)
    {
        _before = document.Elements.Select(e => e.Id).ToArray();
        _after = Sorted(document);
        Apply(document, _after);
    }

    public void Undo(EditorDocument document) => Apply(document, _before);

    private static void Apply(EditorDocument document, string[] order)
    {
        for (int i = 0; i < order.Length; i++)
        {
            document.Move(document.IndexOf(order[i]), i);
        }
    }
}
