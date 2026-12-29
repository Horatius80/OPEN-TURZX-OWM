// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Editor document over one S03 theme model (ED1). The model is the single source of truth;
// commands mutate it only inside Do/Undo.
public sealed class EditorDocument
{
    public const long DefaultUndoMemoryLimitBytes = 512L * 1024 * 1024; // sec 2.7 memory guard

    public EditorDocument(OpenThemeDocument model, IEditorClock clock,
        long undoMemoryLimitBytes = DefaultUndoMemoryLimitBytes)
    {
        Model = model;
        Clock = clock;
        Selection = new Selection(this);
        History = new UndoStack(this, clock, undoMemoryLimitBytes);
    }

    public OpenThemeDocument Model { get; }
    public IEditorClock Clock { get; }
    public Selection Selection { get; }
    public UndoStack History { get; }

    public const string BackgroundLayerId = "bg";
    public const string DefaultLayerId = "layer-1";
    public const int MaxUserLayers = 3;

    // List order is the S03 z-order (E07).
    public IReadOnlyList<OpenElement> Elements => Model.Elements;
    public IReadOnlyList<OpenLayer> Layers => Model.Layers;

    public OpenLayer? FindLayer(string? layerId)
    {
        if (string.IsNullOrEmpty(layerId)) return null;
        for (int i = 0; i < Model.Layers.Count; i++)
        {
            if (string.Equals(Model.Layers[i].Id, layerId, StringComparison.Ordinal))
            {
                return Model.Layers[i];
            }
        }
        return null;
    }

    public bool IsLayerLocked(string? layerId) => FindLayer(layerId)?.Locked == true;

    public bool IsLayerVisible(string? layerId) => FindLayer(layerId)?.Visible != false;

    public bool IsEffectivelyLocked(string elementId) =>
        Find(elementId) is { } e && (e.Locked || IsLayerLocked(e.LayerId));

    public bool IsEffectivelyVisible(string elementId) =>
        Find(elementId) is { } e && e.Visible && IsLayerVisible(e.LayerId);

    public int UserLayerCount => Model.Layers.Count(l => !l.IsBackground);

    public string NewUniqueLayerId()
    {
        var used = new HashSet<string>(Model.Layers.Select(l => l.Id), StringComparer.Ordinal);
        for (int n = 1; ; n++)
        {
            string id = $"layer-{n}";
            if (!used.Contains(id)) return id;
        }
    }

    // Ensures fixed bottom Background layer + 1..3 user layers and assigns any unassigned elements.
    public void EnsureLayers(string backgroundName = "Background", string defaultLayerName = "Layer 1")
    {
        var layers = new List<OpenLayer>(Model.Layers);
        int bgIdx = layers.FindIndex(l => l.IsBackground || string.Equals(l.Id, BackgroundLayerId, StringComparison.Ordinal));
        if (bgIdx < 0)
        {
            layers.Insert(0, new OpenLayer
            {
                Id = BackgroundLayerId,
                Name = backgroundName,
                Visible = true,
                IsBackground = true,
            });
        }
        else if (bgIdx > 0)
        {
            OpenLayer bg = layers[bgIdx];
            bg.IsBackground = true;
            layers.RemoveAt(bgIdx);
            layers.Insert(0, bg);
        }
        else
        {
            layers[0].IsBackground = true;
        }

        if (!layers.Any(l => !l.IsBackground))
        {
            layers.Add(new OpenLayer
            {
                Id = DefaultLayerId,
                Name = defaultLayerName,
                Visible = true,
            });
        }

        Model.Layers = layers;
        var validIds = new HashSet<string>(layers.Select(l => l.Id), StringComparer.Ordinal);
        string bgId = layers[0].Id;
        string firstUserId = layers.First(l => !l.IsBackground).Id;

        for (int i = 0; i < Model.Elements.Count; i++)
        {
            OpenElement e = Model.Elements[i];
            if (!string.IsNullOrEmpty(e.LayerId) && validIds.Contains(e.LayerId)) continue;
            bool isBgCandidate = i == 0 && (e is OpenVideoElement
                || (e is OpenImageElement im && ((im.Width >= Model.Canvas.Width && im.Height >= Model.Canvas.Height)
                    || (im.X == 0 && im.Y == 0 && im.Width == 0 && im.Height == 0))));
            e.LayerId = isBgCandidate ? bgId : firstUserId;
        }

        SyncElementOrderToLayers();
    }

    // Keeps Model.Elements ordered from bottom layer (index 0 = Background) to top layer,
    // preserving relative element order within each layer.
    public void SyncElementOrderToLayers()
    {
        if (Model.Layers.Count == 0 || Model.Elements.Count <= 1) return;
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < Model.Layers.Count; i++) order[Model.Layers[i].Id] = i;
        int fallback = Model.Layers.Count > 1 ? 1 : 0;
        var sorted = Model.Elements
            .Select((el, idx) => (el, layerIdx: !string.IsNullOrEmpty(el.LayerId) && order.TryGetValue(el.LayerId, out int li) ? li : fallback, idx))
            .OrderBy(t => t.layerIdx)
            .ThenBy(t => t.idx)
            .Select(t => t.el)
            .ToList();
        Model.Elements = sorted;
    }

    internal void SetLayers(IReadOnlyList<OpenLayer> layers) => Model.Layers = layers;
    internal void SetElements(IReadOnlyList<OpenElement> elements) => Model.Elements = elements;

    // Applies one undoable edit (E12).
    public void Execute(IEditorCommand command)
    {
        if (!command.CanExecute(this))
        {
            return;
        }
        string[] before = Selection.Ids.ToArray();
        command.Do(this);
        History.Record(command, before);
    }

    public int IndexOf(string elementId)
    {
        for (int i = 0; i < Model.Elements.Count; i++)
        {
            if (Model.Elements[i].Id == elementId)
            {
                return i;
            }
        }
        return -1;
    }

    public OpenElement? Find(string elementId)
    {
        int i = IndexOf(elementId);
        return i < 0 ? null : Model.Elements[i];
    }

    // Unique id derived from a base id.
    private readonly HashSet<string> _issuedIds = new();

    public string NewUniqueId(string baseId)
    {
        for (int n = 1; ; n++)
        {
            string candidate = $"{baseId}-{n}";
            if (IndexOf(candidate) < 0 && _issuedIds.Add(candidate))
            {
                return candidate;
            }
        }
    }

    // Deep copy through the model writer/loader.
    public OpenElement CloneElement(OpenElement element)
    {
        var tmp = new OpenThemeDocument
        {
            SchemaVersion = Model.SchemaVersion,
            Name = Model.Name,
            Author = Model.Author,
            Canvas = Model.Canvas,
            Background = Model.Background,
            RefreshMs = Model.RefreshMs,
            VideoFrameRate = Model.VideoFrameRate,
            Preview = Model.Preview,
            Elements = new[] { element },
            Meta = Model.Meta,
            Raw = Model.Raw,
            Assets = Model.Assets,
        };
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(tmp, ms);
        ms.Position = 0;
        return OpenThemeLoader.Load(ms).Elements[0];
    }

    internal void InsertAt(int index, OpenElement element)
    {
        var list = new List<OpenElement>(Model.Elements);
        list.Insert(index, element);
        Model.Elements = list;
    }

    internal void RemoveAt(int index)
    {
        var list = new List<OpenElement>(Model.Elements);
        list.RemoveAt(index);
        Model.Elements = list;
    }

    internal void Move(int from, int to)
    {
        var list = new List<OpenElement>(Model.Elements);
        OpenElement e = list[from];
        list.RemoveAt(from);
        list.Insert(to, e);
        Model.Elements = list;
    }
}
