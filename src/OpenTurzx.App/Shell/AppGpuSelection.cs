// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;

namespace OpenTurzx.App.Shell;

// S30: stored telemetry.sensor.gpu ("GPU #N: <model>") selects adapter N only on an exact entry-text match; else Automatic (null).
internal sealed class AppGpuSelection : IGpuSelection
{
    private readonly IGpuAdapters _adapters;
    private readonly Func<string?> _read;

    public AppGpuSelection(IGpuAdapters adapters, Func<string?>? read) { _adapters = adapters; _read = read ?? (() => null); }

    public int? SelectedIndex
    {
        get
        {
            try
            {
                var stored = _read();
                if (string.IsNullOrEmpty(stored)) return null;
                var list = _adapters.Adapters;
                for (var i = 0; i < list.Count; i++)
                    if (stored == EntryText(i, list[i])) return i;
            }
            catch (Exception) { }
            return null;
        }
    }

    // Same model text as gpu.model.full (vendor brand kept).
    public static string EntryText(int index, IGpuAdapter adapter) =>
        $"GPU #{index}: {GpuModelName.Normalize(adapter.Description)}";

    // Production reader: re-reads settings.json only when (LastWriteTimeUtc, Length) changes; missing file -> null (Automatic); read failure (lock) keeps last good and retries; corrupt JSON keeps last good.
    public static Func<string?> SettingsReader(string settingsDir)
    {
        var path = Path.Combine(settingsDir, "settings.json");
        var gate = new object();
        (DateTime, long)? stamp = null;
        string? last = null;
        return () =>
        {
            lock (gate)
            {
                switch (SettingsFileRead.Read(path, ref stamp, out var root))
                {
                    case SettingsReadResult.Missing: last = null; break;
                    case SettingsReadResult.Ok:
                        last = SettingsModel.Resolve(root, "telemetry.sensor.gpu") is JsonValue v && v.TryGetValue(out string? s) ? s : null;
                        break;
                }
                return last;
            }
        };
    }
}
