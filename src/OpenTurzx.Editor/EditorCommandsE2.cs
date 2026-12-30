// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Editor;

// E1c/E2 commands: one undo step each (ED2).

// Several commands applied as one step (multi-select edits, remove unused).
// All-or-nothing, except a pure z-order batch: there a layer already at its limit is skipped and the others still move.
public sealed class CompositeCommand(IReadOnlyList<IEditorCommand> commands, string? mergeKey) : IEditorCommand
{
    private readonly bool _partial = commands.All(c => c is ElementOrderCommand);
    private readonly List<IEditorCommand> _done = [];

    public string? MergeKey => mergeKey;
    public long EstimatedBytes => commands.Sum(c => c.EstimatedBytes);
    public bool CanExecute(EditorDocument document) => commands.Count > 0 &&
        (_partial ? commands.Any(c => c.CanExecute(document)) : commands.All(c => c.CanExecute(document)));

    public void Do(EditorDocument document)
    {
        _done.Clear();
        foreach (IEditorCommand c in commands)
        {
            // Re-checked per child: earlier moves change the indexes.
            if (!_partial || c.CanExecute(document))
            {
                c.Do(document);
                _done.Add(c);
            }
        }
    }

    public void Undo(EditorDocument document)
    {
        for (int i = _done.Count - 1; i >= 0; i--)
        {
            _done[i].Undo(document);
        }
    }
}

// Paste: inserts all elements at the front of the z-order (end of the list) and selects them.
public sealed class PasteElementsCommand(IReadOnlyList<OpenElement> elements) : IEditorCommand
{
    public string? MergeKey => null;
    public long EstimatedBytes => 1024L * Math.Max(1, elements.Count);
    public bool CanExecute(EditorDocument document) => elements.Count > 0 && elements.All(e => document.IndexOf(e.Id) < 0);

    public void Do(EditorDocument document)
    {
        foreach (OpenElement e in elements)
        {
            e.Title = CopyPlacement.NextName(document, e);
            document.InsertAt(CopyPlacement.InsertIndex(document, e), e);
        }
        document.Selection.SetIds(elements.Select(e => e.Id));
    }

    public void Undo(EditorDocument document)
    {
        foreach (OpenElement e in elements)
        {
            int i = document.IndexOf(e.Id);
            if (i >= 0)
            {
                document.RemoveAt(i);
            }
        }
    }
}

public sealed class SetBindingCommand(string elementId, string key) : IEditorCommand
{
    private OpenBinding? _old;

    public string? MergeKey => null;
    public long EstimatedBytes => 256;
    public bool CanExecute(EditorDocument document) => document.Find(elementId) is { } e && e is not OpenUnknownElement && !document.IsEffectivelyLocked(elementId);

    public void Do(EditorDocument document)
    {
        OpenElement e = document.Find(elementId)!;
        _old = e.Binding;
        bool sameKey = _old is not null && SameKey(_old.Key, key);
        double defaultMax = TelemetryCatalogue.GetLegacyScaleMax(key, "", _old?.Fahrenheit ?? false);
        if (defaultMax <= 0 || !double.IsFinite(defaultMax)) defaultMax = 100;
        e.Binding = _old is null
            ? new OpenBinding { Key = key, Sub = "", Min = 0, Max = defaultMax, ShowUnit = true, History = 10 }
            : new OpenBinding
            {
                Key = key, Sub = sameKey ? _old.Sub : "", Min = sameKey ? _old.Min : 0,
                Max = sameKey ? _old.Max : (e.Kind is "needle" or "ring" or "bar" or "chart" ? defaultMax : _old.Max),
                Invert = _old.Invert, Decimals = _old.Decimals,
                Unit = _old.Unit, ShowUnit = _old.ShowUnit, Fahrenheit = _old.Fahrenheit, History = _old.History,
            };
    }

    public void Undo(EditorDocument document) => document.Find(elementId)!.Binding = _old;

    private static bool SameKey(string a, string b)
        => string.Equals(TelemetryCatalogue.Resolve(a)?.NeutralId ?? a, TelemetryCatalogue.Resolve(b)?.NeutralId ?? b, StringComparison.Ordinal);
}

// Replaces only the Sub of the element binding (disk sub picker); undo restores the previous binding.
public sealed class SetBindingSubCommand(string elementId, string sub) : IEditorCommand
{
    private OpenBinding? _old;

    public string? MergeKey => null;
    public long EstimatedBytes => 128;
    public bool CanExecute(EditorDocument document)
        => document.Find(elementId) is { } e && e is not OpenUnknownElement && e.Binding is not null && !document.IsEffectivelyLocked(elementId);

    public void Do(EditorDocument document)
    {
        OpenElement e = document.Find(elementId)!;
        _old = e.Binding;
        e.Binding = new OpenBinding
        {
            Key = _old!.Key, Sub = sub, Min = _old.Min, Max = _old.Max, Invert = _old.Invert, Decimals = _old.Decimals,
            Unit = _old.Unit, ShowUnit = _old.ShowUnit, Fahrenheit = _old.Fahrenheit, History = _old.History,
        };
    }

    public void Undo(EditorDocument document) => document.Find(elementId)!.Binding = _old;
}

// Unbinds an element (binding picker "none"); undo restores the old binding.
public sealed class ClearBindingCommand(string elementId) : IEditorCommand
{
    private OpenBinding? _old;

    public string? MergeKey => null;
    public long EstimatedBytes => 128;
    public bool CanExecute(EditorDocument document) => document.Find(elementId) is { } e && e is not OpenUnknownElement;

    public void Do(EditorDocument document)
    {
        OpenElement e = document.Find(elementId)!;
        _old = e.Binding;
        e.Binding = null;
    }

    public void Undo(EditorDocument document) => document.Find(elementId)!.Binding = _old;
}

// Theme property edit by path ("name", "refreshMs", "canvas.width").
public sealed class SetThemePropertyCommand(string path, object? value) : IEditorCommand
{
    private object? _old;

    public string? MergeKey => "theme:" + path;
    public long EstimatedBytes => 128;
    public bool CanExecute(EditorDocument document) => Resolve(document, out _, out _);

    public void Do(EditorDocument document)
    {
        Resolve(document, out object target, out PropertyInfo prop);
        _old = prop.GetValue(target);
        prop.SetValue(target, value);
    }

    public void Undo(EditorDocument document)
    {
        Resolve(document, out object target, out PropertyInfo prop);
        prop.SetValue(target, _old);
    }

    private bool Resolve(EditorDocument document, out object target, out PropertyInfo prop)
    {
        target = document.Model;
        prop = null!;
        string[] parts = path.Split('.');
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

// Asset add/remove (session store = Model.Assets; the saved zip follows the model, U04).
public sealed class AddAssetCommand(string name, byte[] bytes) : IEditorCommand
{
    public string Name => name;
    public string? MergeKey => null;
    public long EstimatedBytes => 256 + bytes.Length;
    public bool CanExecute(EditorDocument document) => !document.Model.Assets.ContainsKey(name);

    public void Do(EditorDocument document)
    {
        var copy = new Dictionary<string, byte[]>(document.Model.Assets, StringComparer.Ordinal) { [name] = bytes };
        document.Model.Assets = copy;
    }

    public void Undo(EditorDocument document)
    {
        var copy = new Dictionary<string, byte[]>(document.Model.Assets, StringComparer.Ordinal);
        copy.Remove(name);
        document.Model.Assets = copy;
    }
}

public sealed class RemoveAssetsCommand(IReadOnlyList<string> names) : IEditorCommand
{
    private Dictionary<string, byte[]>? _removed;

    public string? MergeKey => null;
    public long EstimatedBytes => 256 + (_removed?.Values.Sum(b => (long)b.Length) ?? 0);
    public bool CanExecute(EditorDocument document) => names.Count > 0 && names.All(document.Model.Assets.ContainsKey);

    public void Do(EditorDocument document)
    {
        var copy = new Dictionary<string, byte[]>(document.Model.Assets, StringComparer.Ordinal);
        _removed = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string n in names)
        {
            _removed[n] = copy[n];
            copy.Remove(n);
        }
        document.Model.Assets = copy;
    }

    public void Undo(EditorDocument document)
    {
        var copy = new Dictionary<string, byte[]>(document.Model.Assets, StringComparer.Ordinal);
        foreach (KeyValuePair<string, byte[]> kv in _removed!)
        {
            copy[kv.Key] = kv.Value;
        }
        document.Model.Assets = copy;
    }
}
