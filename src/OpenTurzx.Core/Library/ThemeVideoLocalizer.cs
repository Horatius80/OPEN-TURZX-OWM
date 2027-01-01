// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Frames;

namespace OpenTurzx.Core.Library;

// Imported vendor themes point their video at the author's machine (e.g. G:\...\2.mp4). This copies the clip into the
// app's own video store (<store>\<res>\name.mp4, same name so a clip already on the panel is reused) and rewrites
// theme.json externalPath to it. Themes whose video is bundled as an asset are left alone. Never deletes anything.
public sealed class ThemeVideoLocalizer
{
    private readonly string _store;
    private readonly Func<IEnumerable<string>> _vendorRoots;
    private readonly object _gate = new();

    public ThemeVideoLocalizer(string storeRoot, Func<IEnumerable<string>> vendorRoots)
    {
        _store = Path.GetFullPath(storeRoot);
        _vendorRoots = vendorRoots;
    }

    public string StoreRoot => _store;

    // Search roots for one import: the store, every "video" folder next to an ancestor of the source file, vendor roots.
    private IEnumerable<string> Roots(string? sourceFile)
    {
        yield return _store;
        string? dir = string.IsNullOrEmpty(sourceFile) ? null : Path.GetDirectoryName(Path.GetFullPath(sourceFile));
        for (int i = 0; dir is not null && i < 4; i++, dir = Path.GetDirectoryName(dir))
            yield return Path.Combine(dir, "video");
        IEnumerable<string> vendor;
        try { vendor = _vendorRoots().ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { vendor = Array.Empty<string>(); }
        foreach (string v in vendor) yield return v;
    }

    // True when theme.json was rewritten.
    public bool Localize(string themeFolder, string? sourceFile = null)
    {
        string json = Path.Combine(themeFolder, "theme.json");
        lock (_gate)
        {
            JsonObject? doc;
            try { doc = JsonNode.Parse(File.ReadAllText(json))?.AsObject(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
            if (doc?["elements"] is not JsonArray elements) return false;
            int w = Int(doc["canvas"]?["width"]), h = Int(doc["canvas"]?["height"]);
            string? res = ThemeVideoResolver.ResolutionFolder(w, h);
            bool changed = false;
            foreach (JsonObject el in elements.OfType<JsonObject>())
            {
                if (Str(el["kind"]) != "video") continue;
                string? src = Str(el["source"]);
                if (!string.IsNullOrEmpty(src) && File.Exists(Path.Combine(themeFolder, src.Replace('/', Path.DirectorySeparatorChar)))) continue;
                string? ext = Str(el["externalPath"]);
                if (string.IsNullOrWhiteSpace(ext)) continue;
                string name = Path.GetFileName(ext.Replace('/', '\\'));
                if (!name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
                string target = res is null ? Path.Combine(_store, name) : Path.Combine(_store, res, name);
                if (string.Equals(SafeFull(ext), target, StringComparison.OrdinalIgnoreCase) && File.Exists(target)) continue;
                string? direct = SafeExists(ext) ? SafeFull(ext) : null;
                if (direct is not null && !ThemeVideoResolver.MatchesResolution(direct, res)) direct = null;
                string? found = direct ?? ThemeVideoResolver.FindVideoFile(name, res, Roots(sourceFile));
                string? use = Place(found, target);
                if (use is null || string.Equals(use, ext, StringComparison.OrdinalIgnoreCase)) continue;
                el["externalPath"] = use;
                changed = true;
            }
            if (!changed) return false;
            string tmp = json + ".tmp";
            File.WriteAllText(tmp, doc.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            File.Move(tmp, json, overwrite: true);
            return true;
        }
    }

    // Every library theme; returns how many were rewritten.
    public int LocalizeAll(ThemeLibrary library)
    {
        int n = 0;
        foreach (string id in library.ThemeIds())
        {
            try
            {
                string folder = ThemeLibrary.ResolveFolder(library.Root, id);
                string? source = Directory.Exists(Path.Combine(folder, "source"))
                    ? Directory.EnumerateFiles(Path.Combine(folder, "source"), "*.turtheme").FirstOrDefault() : null;
                if (Localize(folder, source)) n++;
            }
            catch (Exception ex) { LogFailure(id, ex); } // one bad theme must not end the pass
        }
        return n;
    }

    // Copies `found` to `target` (kept when an equal-size file is already there). Returns the path to store, or null.
    private static string? Place(string? found, string target)
    {
        try
        {
            var t = new FileInfo(target);
            if (found is null) return t.Exists && t.Length > 0 ? target : null;
            if (string.Equals(Path.GetFullPath(found), target, StringComparison.OrdinalIgnoreCase)) return target;
            long len = new FileInfo(found).Length;
            if (t.Exists) return t.Length == len ? target : found; // a different clip of the same name: keep pointing at the source
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string tmp = target + ".part";
            File.Copy(found, tmp, overwrite: true);
            File.Move(tmp, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return found;
        }
    }

    private static bool SafeExists(string path)
    {
        try { return Path.IsPathFullyQualified(path) && File.Exists(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return false; }
    }

    private static string? SafeFull(string path)
    {
        try { return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : null; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static int Int(JsonNode? n) => n is JsonValue v && v.TryGetValue(out int i) ? i : 0;

    public static void LogFailure(string themeId, Exception ex)
    {
        try { Trace.TraceWarning($"theme video not copied ({themeId}): {ex.GetType().Name}"); }
        catch { /* tracing must never throw */ }
    }
}
