// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;

namespace OpenTurzx.App.Shell;

internal enum SettingsReadResult { Unchanged, Missing, Unreadable, Corrupt, Ok }

// Read-only settings.json access for background pollers (never SettingsStore.Load: it can move a corrupt file to .bad).
internal static class SettingsFileRead
{
    // Re-reads only when (LastWriteTimeUtc, Length) differs from stamp. The stamp is stored only after a successful read, so
    // lock/IO failures (Unreadable) retry next call, while corrupt JSON is stored (not re-parsed) and reported once.
    public static SettingsReadResult Read(string path, ref (DateTime, long)? stamp, out JsonNode? root)
    {
        root = null;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) { stamp = null; return SettingsReadResult.Missing; }
            var now = (fi.LastWriteTimeUtc, fi.Length);
            if (stamp == now) return SettingsReadResult.Unchanged;
            string text;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs)) text = sr.ReadToEnd();
            stamp = now;
            try { root = JsonNode.Parse(text); if (root is not System.Text.Json.Nodes.JsonObject) { root = null; return SettingsReadResult.Corrupt; } }
            catch (Exception) { return SettingsReadResult.Corrupt; }
            return SettingsReadResult.Ok;
        }
        catch (Exception) { return SettingsReadResult.Unreadable; }
    }
}
