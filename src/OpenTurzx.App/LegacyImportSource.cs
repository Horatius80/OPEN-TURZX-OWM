// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App;

// S09 sec 7.1 / S08 sec 4.4 adapter: wraps LegacyImport.Preview/Apply for the SImp view model.
// Opt-in and skipped rows (not selected by default) are not offered; Apply writes only the ticked fields, via SettingsStore.
public sealed class LegacyImportSource : ISettingsImportSource
{
    private readonly SettingsStore _store;
    private readonly Func<IReadOnlyList<string>>? _deviceIds;
    private LegacyImportPreview? _last;

    private static readonly HashSet<string> DeviceFields = new(StringComparer.Ordinal)
    {
        "brightness", "hideData", "burnPrevent", "offlineClock", "sleepDelayMin", "rotation", "flip", "startMode", "offlineMode",
    };

    public LegacyImportSource(SettingsStore store, Func<IReadOnlyList<string>>? deviceIds = null)
    {
        _store = store;
        _deviceIds = deviceIds;
    }

    public SettingsImportPreview Preview(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var preview = LegacyImport.Preview(stream, _store.Model);
            _last = preview.Readable ? preview : null;
            bool hasDevices = _deviceIds?.Invoke().Count > 0;
            var rows = preview.Changes
                .Where(c => c.Selected && c.SkipReason is null && (hasDevices || !DeviceFields.Contains(c.Field)))
                .Select(c => new SettingsImportRow(c.Field, c.Old, c.New))
                .ToList();
            return new SettingsImportPreview(preview.Readable, preview.Message, rows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _last = null;
            return new SettingsImportPreview(false, LegacyImport.CouldNotImport, new List<SettingsImportRow>());
        }
    }

    public void Apply(IReadOnlyList<SettingsImportRow> rows)
    {
        if (_last is null)
        {
            return;
        }

        var kept = rows.Select(r => r.Field).ToHashSet(StringComparer.Ordinal);
        var changes = _last.Changes.Select(c => c with { Selected = c.Selected && kept.Contains(c.Field) }).ToList();
        LegacyImport.Apply(_last with { Changes = changes }, _store, _deviceIds?.Invoke());
    }
}
