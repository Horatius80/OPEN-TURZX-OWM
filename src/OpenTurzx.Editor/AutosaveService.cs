// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public sealed record RecoveryEntry(string RecoveryKey, string ThemeName, DateTimeOffset SavedAt, string Path);

// Autosave and recovery (sec 3.4). Recovery copies live in RecoveryFolder, never next to the user file.
public sealed class AutosaveService(IEditorFileSystem fileSystem, IEditorClock clock, string recoveryFolder)
{
    public const int KeepTotal = 3;
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);
    private const string Extension = ".otheme";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly char[] FileNameChars = Path.GetInvalidFileNameChars();

    // T879: Path-based keys are hashed to stay valid file names; plain keys pass through unchanged.
    private static string MapKey(string key)
    {
        if (key.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 ||
            key.IndexOfAny(FileNameChars) >= 0)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key.ToUpperInvariant()));
            return "file-" + Convert.ToHexString(hash, 0, 16);
        }
        return key;
    }

    private readonly Dictionary<string, DateTimeOffset> _lastWrite = new();

    public IEditorFileSystem FileSystem { get; } = fileSystem;
    public IEditorClock Clock { get; } = clock;
    public string RecoveryFolder { get; } = recoveryFolder;

    // Writes a recovery copy when dirty and Interval has elapsed since the last write for this key (force skips the gate).
    public bool Tick(string recoveryKey, EditorDocument document, bool dirty, bool force = false)
    {
        recoveryKey = MapKey(recoveryKey);
        if (!dirty)
        {
            _lastWrite.Remove(recoveryKey);
            return false;
        }
        DateTimeOffset now = Clock.UtcNow;
        if (!force)
        {
            if (!_lastWrite.TryGetValue(recoveryKey, out DateTimeOffset last))
            {
                _lastWrite[recoveryKey] = now;
                return false;
            }
            if (now - last < Interval)
            {
                return false;
            }
        }
        string path = string.Empty;
        try
        {
            using var ms = new MemoryStream();
            OpenThemeWriter.Save(document.Model, ms);
            FileSystem.CreateDirectory(RecoveryFolder);
            string name = RecoveryFileName(document.Model.Name, recoveryKey, now);
            path = System.IO.Path.Combine(RecoveryFolder, name);
            string temp = path + ".tmp";
            FileSystem.WriteAllBytes(temp, ms.ToArray());
            FileSystem.Replace(temp, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        _lastWrite[recoveryKey] = now;
        EnforceKeepTotal(path);
        return true;
    }

    // Oldest first.
    public IReadOnlyList<string> RecoveryFiles(string recoveryKey) =>
        All().Where(f => f.Key == MapKey(recoveryKey))
              .OrderBy(f => f.At)
              .ThenBy(f => f.Path, StringComparer.Ordinal)
              .Select(f => f.Path)
              .ToList();

    // Every readable copy, oldest first.
    public IReadOnlyList<RecoveryEntry> ListRecovery()
    {
        var result = new List<RecoveryEntry>();
        foreach (var (key, path, at) in All().OrderBy(f => f.At).ThenBy(f => f.Path, StringComparer.Ordinal))
        {
            string name;
            try
            {
                using var ms = new MemoryStream(FileSystem.ReadAllBytes(path));
                name = OpenThemeLoader.Load(ms).Name ?? "";
            }
            catch (Exception ex) when (ex is OpenThemeLoadException or IOException or KeyNotFoundException)
            {
                continue;
            }
            result.Add(new RecoveryEntry(key, name, at, path));
        }
        return result;
    }

    // Opens the copy as an unsaved document.
    public EditorDocument? Restore(RecoveryEntry entry)
    {
        try
        {
            using var ms = new MemoryStream(FileSystem.ReadAllBytes(entry.Path));
            return new EditorDocument(OpenThemeLoader.Load(ms), Clock);
        }
        catch (Exception ex) when (ex is OpenThemeLoadException or IOException or KeyNotFoundException)
        {
            return null;
        }
    }

    public void Discard(string recoveryKey)
    {
        recoveryKey = MapKey(recoveryKey);
        _lastWrite.Remove(recoveryKey);
        foreach (string f in RecoveryFiles(recoveryKey))
        {
            FileSystem.Delete(f);
        }
    }

    public void DiscardEntry(RecoveryEntry entry)
    {
        FileSystem.Delete(entry.Path);
    }

    private static string RecoveryFileName(string? themeName, string key, DateTimeOffset now)
    {
        string stamp = now.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss-fff", Invariant);
        string safe = SafeName(themeName);
        return $"{safe}_{stamp}_{key}{Extension}";
    }

    private static string SafeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "theme";
        }
        string normalized = name.Normalize(NormalizationForm.FormD);
        var chars = normalized.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray();
        string baseName = new string(chars);
        var builder = new StringBuilder(baseName.Length);
        foreach (char c in baseName)
        {
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                builder.Append(c);
            }
            else
            {
                builder.Append('-');
            }
        }
        string collapsed = Collapse(builder.ToString());
        if (collapsed.Length > 40)
        {
            collapsed = collapsed[..40].Trim('-');
        }
        return string.IsNullOrEmpty(collapsed) ? "theme" : collapsed;
    }

    private static string Collapse(string s)
    {
        var result = new StringBuilder(s.Length);
        bool previousWasDash = false;
        foreach (char c in s)
        {
            if (c == '-')
            {
                if (!previousWasDash)
                {
                    result.Append(c);
                }
                previousWasDash = true;
            }
            else
            {
                result.Append(c);
                previousWasDash = false;
            }
        }
        return result.ToString().Trim('-');
    }

    private void EnforceKeepTotal(string writtenPath)
    {
        var all = All().OrderBy(f => f.At).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();
        if (all.Count <= KeepTotal)
        {
            return;
        }

        // First pass: oldest copy of any key with more than one copy; never the copy just written.
        var byKey = all.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var (_, files) in byKey)
        {
            if (files.Count <= 1)
            {
                continue;
            }
            var victim = files.FirstOrDefault(f => f.Path != writtenPath);
            if (victim.Path != null)
            {
                FileSystem.Delete(victim.Path);
                all.Remove(victim);
                if (all.Count <= KeepTotal)
                {
                    return;
                }
            }
        }

        // Second pass: oldest overall; never the copy just written.
        while (all.Count > KeepTotal)
        {
            var victim = all.FirstOrDefault(f => f.Path != writtenPath);
            if (victim.Path == null)
            {
                break;
            }
            FileSystem.Delete(victim.Path);
            all.Remove(victim);
        }
    }

    private static bool MatchesNewFormat(string stem, out string key, out DateTimeOffset at)
    {
        key = string.Empty;
        at = default;
        // Pattern: <name>_<yyyy-MM-dd_HH-mm-ss-fff>_<key>
        // The key must not contain '_' (MapKey hashes path keys but plain keys keep underscores).
        // So the last '_' separates the stamp from the key.
        int lastUnderscore = stem.LastIndexOf('_');
        if (lastUnderscore < 0)
        {
            return false;
        }
        key = stem[(lastUnderscore + 1)..];
        if (string.IsNullOrEmpty(key))
        {
            return false;
        }
        // The stamp is exactly 23 chars: yyyy-MM-dd_HH-mm-ss-fff
        const int stampLen = 23;
        if (lastUnderscore - stampLen < 1)
        {
            return false;
        }
        int stampStart = lastUnderscore - stampLen - 1; // position of the '_' before the stamp
        if (stem[stampStart] != '_')
        {
            return false;
        }
        string stamp = stem[(stampStart + 1)..lastUnderscore];
        // The stamp is local time; store it with offset 0 so ordering stays stable (test machine offset may vary).
        if (DateTimeOffset.TryParseExact(stamp, "yyyy-MM-dd_HH-mm-ss-fff", Invariant,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsed))
        {
            at = parsed;
            return true;
        }
        return false;
    }

    private static bool MatchesOldFormat(string stem, out string key, out DateTimeOffset at)
    {
        key = string.Empty;
        at = default;
        int sep = stem.LastIndexOf('~');
        if (sep <= 0 || !long.TryParse(stem[(sep + 1)..], out long ticks))
        {
            return false;
        }
        key = stem[..sep];
        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }

    private IEnumerable<(string Key, string Path, DateTimeOffset At)> All()
    {
        foreach (string f in FileSystem.ListFiles(RecoveryFolder, "*" + Extension))
        {
            string file = System.IO.Path.GetFileName(f);
            if (!file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string stem = file[..^Extension.Length];
            if (MatchesNewFormat(stem, out string key, out DateTimeOffset at))
            {
                yield return (key, f, at);
            }
            else if (MatchesOldFormat(stem, out key, out at))
            {
                yield return (key, f, at);
            }
        }
    }
}
