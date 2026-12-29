// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Library;

// S08 sec 5 theme library.

public sealed record LibraryCopyResult(int Copied, int Skipped, int Failed);

public enum DuplicatePolicy { Skip, ImportAsCopy }

public enum ImportRejectReason { Unreadable, PathTraversal, AbsolutePath, Executable, EntryCount, TotalSize }

public sealed record ThemeImportError(string Source, ImportRejectReason? Reason, string Message);

public sealed record ThemeImportResult(int Imported, int Skipped, IReadOnlyList<string> ThemeIds, IReadOnlyList<ThemeImportError> Errors)
{
    public IReadOnlyList<ThemeImportError> Warnings { get; init; } = Array.Empty<ThemeImportError>();
}

// S08 sec 5.2 archive limits (defaults = spec values).
public sealed record ImportLimits(int MaxEntries = 5000, long MaxTotalBytes = 512L * 1024 * 1024);

public interface IRecycleSink
{
    void Recycle(string folderPath);
}

public sealed class ThemeLibrary
{
    private const string ThemeFile = "theme.json";   // plain JSON (S08 sec 5.1); assets live in <id>/assets/
    private const string HashFile = "content.sha256";
    private static readonly Regex ResolutionFolder = new("^([0-9]+x[0-9]+|[0-9]{6,8})$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> BlockedExt = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".dll", ".bat", ".ps1", ".cmd", ".scr", ".msi", ".js", ".vbs" };

    private readonly object _gate = new(); // one lock: import (pool thread) vs rescan/list (UI)
    private string _root;
    private readonly Dictionary<string, (long Size, DateTime Mtime)> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly IRecycleSink _recycle;
    private readonly ImportLimits _limits;
    private readonly Dictionary<string, string> _active = new(StringComparer.Ordinal);

    public ThemeLibrary(string root, IRecycleSink recycle, ImportLimits? limits = null)
    {
        _root = Path.GetFullPath(root);
        _recycle = recycle ?? throw new ArgumentNullException(nameof(recycle));
        _limits = limits ?? new ImportLimits();
    }

    public string Root => _root;


    // Optional: copies an imported theme's video into the app video store and rewrites its path.

    public ThemeVideoLocalizer? Videos { get; set; }


    // S19: reload from another root (loose files there are imported); nothing is moved or deleted.
    public void SwitchRoot(string newRoot)
    {
        lock (_gate) SwitchRootCore(newRoot);
    }

    private void SwitchRootCore(string newRoot)
    {
        _root = Path.GetFullPath(newRoot);
        _seen.Clear();
        Rescan();
    }

    // S19 sec 3: import loose *.turtheme files in the root. Only new/changed (size or mtime) files are hashed.
    public ThemeImportResult Rescan()
    {
        lock (_gate) return RescanCore();
    }

    private ThemeImportResult RescanCore()
    {
        var ids = new List<string>();
        var errors = new List<ThemeImportError>();
        var warnings = new List<ThemeImportError>();
        int skipped = 0;
        if (!Directory.Exists(_root)) return new ThemeImportResult(0, 0, ids, errors);
        HashSet<string>? known = null;
        foreach (FileInfo fi in new DirectoryInfo(_root).EnumerateFiles("*.turtheme"))
        {
            var stamp = (fi.Length, fi.LastWriteTimeUtc);
            if (_seen.TryGetValue(fi.FullName, out var old) && old == stamp) continue;
            _seen[fi.FullName] = stamp;
            try
            {
                known ??= ThemeIds().Select(HashOf).Where(h => h is not null).ToHashSet()!;
                string h = System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(fi.FullName))).ToLowerInvariant();
                if (known.Contains(h)) { skipped++; continue; }
                int before = ids.Count;
                skipped += ImportTurthemeCore(fi.FullName, DuplicatePolicy.Skip, ids, errors, warnings);
                if (ids.Count > before) known.Add(h);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(new ThemeImportError(fi.FullName, ImportRejectReason.Unreadable, ex.Message));
            }
        }
        return new ThemeImportResult(ids.Count, skipped, ids, errors) { Warnings = warnings };
    }

    // S19 1.7: copy entry folders to destRoot; existing ids are skipped; the source is never modified.
    public LibraryCopyResult CopyContentsTo(string destRoot)
    {
        lock (_gate) return CopyContentsToCore(destRoot);
    }

    private LibraryCopyResult CopyContentsToCore(string destRoot)
    {
        string dest = Path.GetFullPath(destRoot);
        if (LibraryFolders.Nested(dest, _root)) throw new IOException("Destination and library root are nested.");
        int copied = 0, skipped = 0, failed = 0;
        Directory.CreateDirectory(dest);
        foreach (string id in ThemeIds())
        {
            string source = ResolveThemeFolder(id);
            string target = Path.Combine(dest, Path.GetRelativePath(_root, source));
            if (Directory.Exists(target)) { skipped++; continue; }
            string tmp = Path.Combine(dest, ".tmp-" + Guid.NewGuid().ToString("N"));
            try
            {
                CopyDir(source, tmp);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(tmp, target);
                copied++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
                try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch (IOException) { }
            }
        }
        return new LibraryCopyResult(copied, skipped, failed);
    }

    public ThemeImportResult ImportTurtheme(string path, DuplicatePolicy policy, int? width = null, int? height = null)
    {
        lock (_gate) return ImportTurthemeCore(path, policy, ResolutionOf(width, height));
    }

    private ThemeImportResult ImportTurthemeCore(string path, DuplicatePolicy policy, (int Width, int Height)? resolution)
    {
        var ids = new List<string>();
        var errors = new List<ThemeImportError>();
        var warnings = new List<ThemeImportError>();
        int skipped = ImportTurthemeCore(path, policy, ids, errors, warnings, resolution);
        return new ThemeImportResult(ids.Count, skipped, ids, errors) { Warnings = warnings };
    }

    public ThemeImportResult ImportManufacturerFolder(string folder, DuplicatePolicy policy)
    {
        lock (_gate) return ImportManufacturerFolderCore(folder, policy);
    }

    private ThemeImportResult ImportManufacturerFolderCore(string folder, DuplicatePolicy policy)
    {
        var ids = new List<string>();
        var errors = new List<ThemeImportError>();
        var warnings = new List<ThemeImportError>();
        int skipped = 0;
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(folder, "*.turtheme", SearchOption.AllDirectories)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add(new ThemeImportError(folder, ImportRejectReason.Unreadable, ex.Message));
            return new ThemeImportResult(0, 0, ids, errors);
        }
        foreach (string f in files) skipped += ImportTurthemeCore(f, policy, ids, errors, warnings);
        return new ThemeImportResult(ids.Count, skipped, ids, errors) { Warnings = warnings };
    }

    public ThemeImportResult ImportArchive(string zipPath, DuplicatePolicy policy, int? width = null, int? height = null)
    {
        lock (_gate) return ImportArchiveCore(zipPath, policy, ResolutionOf(width, height));
    }

    private ThemeImportResult ImportArchiveCore(string zipPath, DuplicatePolicy policy, (int Width, int Height)? resolution)
    {
        var ids = new List<string>();
        var errors = new List<ThemeImportError>();
        int skipped = 0;
        try
        {
            byte[] data = File.ReadAllBytes(zipPath);
            using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            {
                ThemeImportError? bad = CheckArchive(zipPath, zip);
                if (bad is not null) { errors.Add(bad); return new ThemeImportResult(0, 0, ids, errors); }
            }
            try { OpenThemeLoader.Load(new MemoryStream(data)); }
            catch (Exception ex)
            {
                errors.Add(new ThemeImportError(zipPath, ImportRejectReason.Unreadable, ex.Message));
                return new ThemeImportResult(0, 0, ids, errors);
            }
            string hash = System.Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            string? id = Store(hash, policy, data, null, null, resolution, out bool dup);
            if (dup) skipped++;
            else if (id is not null) ids.Add(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            errors.Add(new ThemeImportError(zipPath, ImportRejectReason.Unreadable, ex.Message));
        }
        return new ThemeImportResult(ids.Count, skipped, ids, errors);
    }

    public IReadOnlyList<string> ThemeIds()
    {
        lock (_gate) return ThemeIdsCore();
    }

    /// <summary>
    /// T906: Extract theme ids from a list of parent folders, tolerating folders that vanish during enumeration.
    /// A parent that no longer exists is skipped (catch DirectoryNotFoundException only).
    /// </summary>
    internal static IReadOnlyList<string> ThemeIdsFrom(IEnumerable<string> parents)
    {
        return parents
            .SelectMany(parent =>
            {
                try
                {
                    return Directory.EnumerateDirectories(parent).ToList();
                }
                catch (DirectoryNotFoundException)
                {
                    // Folder vanished during enumeration; skip it
                    return Enumerable.Empty<string>();
                }
            })
            .Where(d => !Path.GetFileName(d).StartsWith('.') && File.Exists(Path.Combine(d, ThemeFile)))
            .Select(d => Path.GetFileName(d))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    private IReadOnlyList<string> ThemeIdsCore()
    {
        if (!Directory.Exists(_root)) return Array.Empty<string>();
        try
        {
            return ThemeIdsFrom(ThemeParents());
        }
        catch (DirectoryNotFoundException)
        {
            // T906: the root vanished while ThemeParents was enumerating it
            return Array.Empty<string>();
        }
    }

    // Folders that hold themes: the root itself (flat layout) first, then every <W>x<H> subfolder.
    private IEnumerable<string> ThemeParents()
    {
        if (!Directory.Exists(_root)) return Array.Empty<string>();
        return EnumerateSizedFolders(_root).Prepend(_root);
    }

    private string? FindThemeFolder(string id) =>
        ThemeParents().Select(p => Path.Combine(p, id)).FirstOrDefault(f => File.Exists(Path.Combine(f, ThemeFile)));

    // T864: an id is unique library-wide only when no theme folder (root or <W>x<H>) holds it yet.
    private bool IdExistsInAnyThemeFolder(string id) =>
        ThemeParents().Any(parent => Directory.Exists(Path.Combine(parent, id)));

    public static string ResolutionFolderName(int width, int height) =>
        OpenTurzx.Core.Frames.ThemeVideoResolver.ResolutionFolder(width, height)
        ?? string.Create(CultureInfo.InvariantCulture, $"{Math.Min(width, height)}{Math.Max(width, height)}");

    private static (int Width, int Height)? ResolutionOf(int? width, int? height) =>
        width is > 0 && height is > 0 ? (width.Value, height.Value) : null;

    /// <summary>T870: Resolve the folder for a theme: flat if it has theme.json or root missing; else first sized folder with the theme; else flat.</summary>
    public static string ResolveFolder(string root, string themeId)
    {
        string flat = Path.Combine(root, themeId);
        if (File.Exists(Path.Combine(flat, ThemeFile)) || !Directory.Exists(root)) return flat;
        return EnumerateSizedFolders(root)
            .Select(d => Path.Combine(d, themeId))
            .FirstOrDefault(d => File.Exists(Path.Combine(d, ThemeFile))) ?? flat;
    }

    internal static IEnumerable<string> EnumerateSizedFolders(string root) =>
        Directory.Exists(root)
            ? Directory.EnumerateDirectories(root)
                .Where(d => ResolutionFolder.IsMatch(Path.GetFileName(d)))
                .OrderBy(d => d, StringComparer.Ordinal)
            : Array.Empty<string>();

    // S08 sec 5.3 library operations.
    public string Duplicate(string themeId)
    {
        string src = ResolveThemeFolder(themeId);
        string themeJson = Path.Combine(src, ThemeFile);
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(themeJson))?.AsObject()
            ?? throw new InvalidDataException("theme.json is not an object");
        string name = node["name"]?.GetValue<string>() ?? "";
        node["name"] = name + " (copy)";

        string baseId = SanitizeFolderName(name + " (copy)", System.Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant());
        string id = baseId;
        for (int n = 2; IdExistsInAnyThemeFolder(id); n++) id = baseId + "-" + n;

        string tmp = Path.Combine(_root, ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            CopyDir(src, tmp);
            File.WriteAllText(Path.Combine(tmp, ThemeFile), node.ToJsonString(new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            Directory.Move(tmp, Path.Combine(_root, id));
        }
        catch
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch (IOException) { }
            throw;
        }
        return id;
    }

    public void ExportOpenFormat(string themeId, string destPath, bool overwrite = false)
    {
        string src = ResolveThemeFolder(themeId);
        CheckDest(destPath, overwrite);
        OpenThemeDocument doc = OpenThemeLoader.LoadFolder(src);
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        WriteAtomic(destPath, ms.ToArray(), overwrite);
    }

    public IReadOnlyList<ConvertDiagnostic> ExportTurtheme(string themeId, string destPath, string version, bool overwrite = false)
    {
        string src = ResolveThemeFolder(themeId);
        CheckDest(destPath, overwrite);
        OpenThemeDocument doc = OpenThemeLoader.LoadFolder(src);
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ConvertResult cr = ThemeConverter.Convert(ms.ToArray(), ConvertDirection.OtToTur, new ConvertOptions { Target = version });
        if (cr.OutputBytes is null || cr.Status is ConvertStatus.Failed or ConvertStatus.FailedStrict)
        {
            string msg = cr.Errors.Count > 0 ? cr.Errors[0].Code + ": " + cr.Errors[0].Message : "conversion failed";
            throw new InvalidOperationException(msg);
        }
        WriteAtomic(destPath, cr.OutputBytes, overwrite);
        return cr.Losses.ToList();
    }

    private string ResolveThemeFolder(string themeId)
    {
        if (string.IsNullOrEmpty(themeId) || themeId != Path.GetFileName(themeId) || themeId.StartsWith('.'))
            throw new ArgumentException("invalid theme id", nameof(themeId));
        string folder = Path.GetFullPath(FindThemeFolder(themeId) ?? Path.Combine(_root, themeId));
        if (!folder.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("theme outside library", nameof(themeId));
        if (!File.Exists(Path.Combine(folder, ThemeFile))) throw new KeyNotFoundException("unknown theme id: " + themeId);
        return folder;
    }

    private static void CheckDest(string destPath, bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(destPath)) throw new ArgumentException("destination required", nameof(destPath));
        if (!overwrite && File.Exists(destPath)) throw new IOException("destination exists: " + destPath);
    }

    private static void WriteAtomic(string destPath, byte[] data, bool overwrite)
    {
        string dest = Path.GetFullPath(destPath);
        string dir = Path.GetDirectoryName(dest)!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, dest, overwrite);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
        }
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string f in Directory.EnumerateFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
        foreach (string d in Directory.EnumerateDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    public void SetActive(string deviceId, string themeId) => _active[deviceId] = themeId;

    public string? ActiveThemeOf(string deviceId) => _active.TryGetValue(deviceId, out string? t) ? t : null;

    public void Delete(string themeId)
    {
        if (string.IsNullOrEmpty(themeId) || themeId != Path.GetFileName(themeId) || themeId.StartsWith('.'))
            throw new ArgumentException("invalid theme id", nameof(themeId));
        string folder = Path.GetFullPath(FindThemeFolder(themeId) ?? Path.Combine(_root, themeId));
        if (!folder.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("theme outside library", nameof(themeId));
        if (!Directory.Exists(folder)) return;

        // No playlist (SC-6): devices that showed the deleted theme fall back to none.
        string? next = null;
        _recycle.Recycle(folder);
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        foreach (string dev in _active.Where(kv => kv.Value == themeId).Select(kv => kv.Key).ToList())
        {
            if (next is null) _active.Remove(dev); else _active[dev] = next;
        }
    }

    // Returns 1 when skipped as duplicate, else 0; appends to ids/errors.
    private int ImportTurthemeCore(string path, DuplicatePolicy policy, List<string> ids, List<ThemeImportError> errors, List<ThemeImportError> warnings,
        (int Width, int Height)? resolution = null)
    {
        try
        {
            byte[] src = File.ReadAllBytes(path);
            ConvertResult cr = ThemeConverter.Convert(src, ConvertDirection.TurToOt, new ConvertOptions());
            if (cr.OutputBytes is null || cr.Status is ConvertStatus.Failed or ConvertStatus.FailedStrict)
            {
                string msg = cr.Errors.Count > 0 ? cr.Errors[0].Code + ": " + cr.Errors[0].Message : "conversion failed";
                errors.Add(new ThemeImportError(path, ImportRejectReason.Unreadable, msg));
                return 0;
            }
            string hash = System.Convert.ToHexString(SHA256.HashData(src)).ToLowerInvariant();
            string? id = Store(hash, policy, cr.OutputBytes, Path.GetFileName(path), src, resolution, out bool dup);
            if (dup) return 1;
            if (id is not null)
            {
                ids.Add(id);
                try { Videos?.Localize(ResolveFolder(_root, id), path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                foreach (ConvertDiagnostic w in cr.Warnings.Concat(cr.Losses))
                    warnings.Add(new ThemeImportError(path, null, w.Code + ": " + w.Message));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors.Add(new ThemeImportError(path, ImportRejectReason.Unreadable, ex.Message));
        }
        return 0;
    }

    private ThemeImportError? CheckArchive(string source, ZipArchive zip)
    {
        if (zip.Entries.Count > _limits.MaxEntries)
            return new ThemeImportError(source, ImportRejectReason.EntryCount, "too many entries");
        long total = 0;
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            string n = e.FullName.Replace('\\', '/');
            if (n.StartsWith('/') || (n.Length >= 2 && n[1] == ':') || Path.IsPathRooted(e.FullName))
                return new ThemeImportError(source, ImportRejectReason.AbsolutePath, "absolute path entry");
            if (n.Split('/').Any(p => p == ".."))
                return new ThemeImportError(source, ImportRejectReason.PathTraversal, "path traversal entry");
            if (BlockedExt.Contains(Path.GetExtension(n)))
                return new ThemeImportError(source, ImportRejectReason.Executable, "executable entry type");
            total += e.Length;
            if (total > _limits.MaxTotalBytes)
                return new ThemeImportError(source, ImportRejectReason.TotalSize, "total size over limit");
        }
        return null;
    }

    // Hash dedupe + atomic folder creation. Returns the new id, or null when skipped (dup = true).
    private string? Store(string hash, DuplicatePolicy policy, byte[] package, string? sourceName, byte[]? sourceBytes, (int Width, int Height)? resolution, out bool dup)
    {
        dup = false;
        bool exists = ThemeIds().Any(id => HashOf(id) == hash);
        if (exists && policy == DuplicatePolicy.Skip) { dup = true; return null; }

        Directory.CreateDirectory(_root);
        string tmp = Path.Combine(_root, ".tmp-" + Guid.NewGuid().ToString("N"));
        string id;
        try
        {
            Directory.CreateDirectory(tmp);
            Directory.CreateDirectory(Path.Combine(tmp, "assets"));
            Extract(package, tmp);
            File.WriteAllText(Path.Combine(tmp, HashFile), hash);
            if (sourceName is not null && sourceBytes is not null)
            {
                Directory.CreateDirectory(Path.Combine(tmp, "source"));
                File.WriteAllBytes(Path.Combine(tmp, "source", Path.GetFileName(sourceName)), sourceBytes);
            }
            var (themeName, canvasSize) = ReadThemeMeta(Path.Combine(tmp, ThemeFile));
            string? resolvedName = themeName ?? (sourceName is not null ? Path.GetFileNameWithoutExtension(sourceName) : null);
            var folderRes = resolution is { } res ? (canvasSize ?? res) : ((int Width, int Height)?)null;
            string baseDir = folderRes is { } fr ? Path.Combine(_root, ResolutionFolderName(fr.Width, fr.Height)) : _root;
            Directory.CreateDirectory(baseDir);
            string baseId = SanitizeFolderName(resolvedName, hash[..12]);
            id = baseId;
            for (int n = 2; Directory.Exists(Path.Combine(baseDir, id)) || IdExistsInAnyThemeFolder(id); n++) id = baseId + "-" + n;
            Directory.Move(tmp, Path.Combine(baseDir, id));
        }
        catch
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, recursive: true); } catch (IOException) { }
            throw;
        }
        return id;
    }

    // Extracts the S03 package: theme.json at the folder root, every other entry below it (assets\...). Entries were validated by OpenThemeLoader.Load.
    private static void Extract(byte[] package, string dest)
    {
        string full = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            if (e.FullName.EndsWith('/')) continue;
            string target = Path.GetFullPath(Path.Combine(dest, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(full, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("entry outside folder");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using Stream o = File.Create(target);
            using Stream i = e.Open();
            i.CopyTo(o);
        }
    }

    private string? HashOf(string id)
    {
        string f = Path.Combine(FindThemeFolder(id) ?? Path.Combine(_root, id), HashFile);
        try { return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }
        catch (IOException) { return null; }
    }

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static (string? Name, (int Width, int Height)? Canvas) ReadThemeMeta(string themeJsonPath)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(themeJsonPath));
            string? name = node?["name"]?.GetValue<string>();
            int w = node?["canvas"]?["width"]?.GetValue<int>() ?? 0;
            int h = node?["canvas"]?["height"]?.GetValue<int>() ?? 0;
            return (name, w > 0 && h > 0 ? (w, h) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return (null, null);
        }
    }

    internal static string SanitizeFolderName(string? raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            if (char.IsControl(c) || c == '/' || c == '\\' || Array.IndexOf(invalid, c) >= 0) sb.Append('_');
            else sb.Append(c);
        }
        string clean = sb.ToString().Trim().TrimStart('.').TrimEnd('.', ' ');
        if (clean.Length > 64) clean = clean[..64].TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(clean) || ReservedDeviceNames.Contains(clean)) return fallback;
        return clean;
    }
}
