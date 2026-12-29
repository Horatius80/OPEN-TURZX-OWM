// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// E11 clipboard.
public interface IClipboardStore
{
    void SetText(string text);
    string? GetText();
}

// Private text payload = element JSON + asset path->SHA-256 map (no absolute paths, no asset bytes); paste re-links assets by content hash.
public sealed class ClipboardService(IClipboardStore store)
{
    private const string Format = "open-turzx-elements";

    public IClipboardStore Store => store;

    public void Copy(EditorDocument document, IReadOnlyList<string> ids)
    {
        var elements = new JsonArray();
        var assets = new JsonObject();
        foreach (string id in ids)
        {
            OpenElement? e = document.Find(id);
            if (e is null)
            {
                continue;
            }
            JsonObject json = ElementJson(document, e);
            json.Remove("externalPath");
            elements.Add(json);
            foreach (var (path, _) in AssetRefs.Of(e))
            {
                if (document.Model.Assets.TryGetValue(path, out byte[]? bytes))
                {
                    assets[path] = AssetRefs.Sha256(bytes);
                }
            }
        }
        if (elements.Count == 0)
        {
            return;
        }
        var root = new JsonObject { ["format"] = Format, ["pasteCount"] = 0, ["elements"] = elements, ["assets"] = assets };
        store.SetText(root.ToJsonString());
    }

    // Inserts the copied elements; +10 px per repeat relative to the source. Returns new element ids.
    public IReadOnlyList<string> Paste(EditorDocument document)
    {
        JsonObject? root = Parse(store.GetText());
        if (root is null || root["elements"] is not JsonArray list || list.Count == 0)
        {
            return Array.Empty<string>();
        }
        int count = root["pasteCount"] is JsonValue v && v.TryGetValue(out int c) ? c : 0;
        int offset = 10 * (count + 1);
        JsonObject hashes = root["assets"] as JsonObject ?? new JsonObject();

        var byHash = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, byte[]> kv in document.Model.Assets)
        {
            byHash.TryAdd(AssetRefs.Sha256(kv.Value), kv.Key);
        }

        var created = new List<OpenElement>();
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonNode? node in list)
        {
            if (node is null)
            {
                continue;
            }
            OpenElement element;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(node.ToJsonString());
                element = OpenThemeLoader.ParseElement(doc.RootElement);
            }
            catch (Exception ex) when (ex is JsonException or OpenThemeLoadException)
            {
                continue;
            }
            foreach (var (path, set) in AssetRefs.Of(element))
            {
                if (hashes[path]?.GetValue<string>() is string h && byHash.TryGetValue(h, out string? name))
                {
                    set(name);
                }
            }
            string id = element.Id;
            if (document.IndexOf(id) >= 0 || !used.Add(id))
            {
                id = document.NewUniqueId(element.Id);
                while (!used.Add(id))
                {
                    id += "-x";
                }
            }
            element.Id = id;
            element.X += offset;
            element.Y += offset;
            created.Add(element);
        }
        if (created.Count == 0)
        {
            return Array.Empty<string>();
        }
        document.Execute(new PasteElementsCommand(created));
        root["pasteCount"] = count + 1;
        store.SetText(root.ToJsonString());
        return created.Select(e => e.Id).ToList();
    }

    private static JsonObject? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(text) is JsonObject o && o["format"]?.GetValue<string>() == Format ? o : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static JsonObject ElementJson(EditorDocument document, OpenElement element)
    {
        var tmp = new OpenThemeDocument
        {
            SchemaVersion = document.Model.SchemaVersion,
            Name = document.Model.Name,
            Author = document.Model.Author,
            Canvas = document.Model.Canvas,
            Background = document.Model.Background,
            RefreshMs = document.Model.RefreshMs,
            VideoFrameRate = document.Model.VideoFrameRate,
            Elements = new[] { element },
            Raw = document.Model.Raw,
        };
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(tmp, ms);
        ms.Position = 0;
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        using Stream s = zip.GetEntry("theme.json")!.Open();
        JsonNode theme = JsonNode.Parse(s)!;
        return (JsonObject)theme["elements"]![0]!.DeepClone();
    }
}
