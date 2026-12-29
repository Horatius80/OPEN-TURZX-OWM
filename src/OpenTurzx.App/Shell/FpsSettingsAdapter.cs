// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App.Shell;

// S13 sec 9 PL6: SettingsStore-backed IFpsSettings. The store has no change event (the Settings window writes via its own
// store instance), so settings.json is re-read once per second and Changed is raised only when the options differ.
internal sealed class FpsSettingsAdapter : IFpsSettings, IDisposable
{
    private readonly SettingsModel _defaults; // fresh store's Model = Defaults(); constructor only, never Load()
    private readonly string _path;
    private readonly object _gate = new();
    private readonly Timer _timer;
    private readonly string _dir;
    private (DateTime, long)? _stamp;
    private FpsTargetOptions _options;

    public FpsSettingsAdapter(string settingsDir) : this(settingsDir, 1000) { }

    internal FpsSettingsAdapter(string settingsDir, int pollMs)
    {
        _dir = settingsDir;
        _path = Path.Combine(settingsDir, "settings.json");
        _defaults = new SettingsStore(settingsDir).Model;
        _options = Map(null);
        Reload();
        _timer = new Timer(_ => Poll(), null, pollMs, pollMs);
    }

    public FpsTargetOptions Options
    {
        get { lock (_gate) { return _options; } }
    }

    public event Action? Changed;

    public void Dispose() => _timer.Dispose();

    internal int ReloadCount { get; private set; }

    internal void Poll()
    {
        FpsTargetOptions next;
        lock (_gate)
        {
            if (!Reload(out next)) return;
            if (Same(_options, next)) return;
            _options = next;
        }
        Changed?.Invoke();
    }

    // Read-only: missing / unreadable / corrupt file keeps the last good options.
    private bool Reload(out FpsTargetOptions next)
    {
        next = _options;
        var r = SettingsFileRead.Read(_path, ref _stamp, out var root);
        if (r == SettingsReadResult.Ok) ReloadCount++;
        if (r != SettingsReadResult.Ok) return false;
        next = Map(root);
        return true;
    }

    private void Reload()
    {
        if (Reload(out var o)) _options = o;
    }

    // File value, else the store default (same result the merged SettingsStore.Model gave for a missing key).
    private JsonNode? Get(JsonNode? root, string path) => SettingsModel.Resolve(root, path) ?? _defaults.Get(path);

    private FpsTargetOptions Map(JsonNode? root)
    {
        string? mode = Str(Get(root, "fps.mode"));
        var fm = mode switch { "off" => FpsMode.Off, "pin" => FpsMode.Pin, _ => FpsMode.Auto };
        return new FpsTargetOptions(fm, null, true, 0, Array.Empty<string>());
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue(out string? s) ? s : null;

    private static bool Same(FpsTargetOptions a, FpsTargetOptions b) =>
        a.Mode == b.Mode && a.PinnedExe == b.PinnedExe && a.IgnoreBrowsers == b.IgnoreBrowsers
        && (a.UserIgnore ?? Array.Empty<string>()).SequenceEqual(b.UserIgnore ?? Array.Empty<string>());
}
