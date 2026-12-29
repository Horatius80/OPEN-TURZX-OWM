// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App.Shell;

// S19 sec 2 / 3: first-start manufacturer import in the background, and a throttled rescan on window activation.
internal sealed class LibraryMaintenance
{
    public static readonly TimeSpan MinRescanGap = TimeSpan.FromSeconds(2);

    private readonly SettingsStore _store;
    private readonly ThemeLibrary _library;
    private readonly IManufacturerThemeLocator _locator;
    private readonly Action _rebuild;
    private readonly Func<DateTime> _now;
    private DateTime? _last;
    private readonly object _ioLock; // the SettingsStoreAdapter lock: one writer for settings.json
    private int _running;

    public LibraryMaintenance(SettingsStore store, ThemeLibrary library, IManufacturerThemeLocator locator, Action rebuild, Func<DateTime>? now = null, object? ioLock = null)
    {
        _store = store;
        _library = library;
        _locator = locator;
        _rebuild = rebuild;
        _ioLock = ioLock ?? new object();
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>Set once the first-start import ran (null when it was already done earlier).</summary>
    public AutoImportResult? Hint { get; private set; }

    /// <summary>Raised after the import finished with a result, on the thread that ran it.</summary>
    public event Action<AutoImportResult>? HintReady;

    public async Task RunFirstStartAsync(CancellationToken ct = default)
    {
        AutoImportResult? r;
        try { r = await AutoImporter.RunOnceAsync(_store, _library, _locator, ct, _ioLock); }
        catch (Exception ex) when (ex is System.IO.IOException or OperationCanceledException or UnauthorizedAccessException) { return; } // flag stays false: retried next start
        if (r is null) return;
        lock (_ioLock) _store.Save();
        Hint = r;
        _rebuild();
        HintReady?.Invoke(r);
    }

    /// <summary>Rescans the library root unless the last rescan was under 2 s ago; true when it ran.</summary>
    public bool OnActivated()
    {
        DateTime now = _now();
        if (_last is { } l && now - l < MinRescanGap) return false;
        if (Interlocked.Exchange(ref _running, 1) == 1) return false;
        try
        {
            _last = now;
            _library.Rescan();
            _rebuild();
            return true;
        }
        finally { _running = 0; }
    }

    public static string HintKey(AutoImportResult r) => r.Imported > 0 ? "imp.summary.count" : "themes.autoImport.none";
}
