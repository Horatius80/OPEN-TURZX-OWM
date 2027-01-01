// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace OpenTurzx.Core.Service;

public sealed record BootRegisteredApp(string UserSid, string ExePath);

public sealed record BootDisplayConfig(
    int RotationDegrees = 0,
    int Brightness = 100,
    string Language = "en",
    bool Use12Hour = false,
    IReadOnlyList<BootRegisteredApp>? RegisteredApps = null);

// Persists shared pre-logon display settings (rotation, brightness, locale, registered user apps)
// in %PROGRAMDATA%\OpenTURZX\boot-display.json using atomic temp-file replacement.
public sealed class BootDisplayConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _path;

    public BootDisplayConfigStore(string? filePath = null)
    {
        _path = string.IsNullOrWhiteSpace(filePath) ? DefaultPath() : filePath;
    }

    // Optional log seam; warnings are written when the file is damaged or unreadable.
    public OpenTurzx.Core.Logging.RollingLog? Log { get; init; }

    public string FilePath => _path;

    public static string DefaultDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenTURZX");

    public static string DefaultPath() => Path.Combine(DefaultDir(), "boot-display.json");

    public static string DefaultServiceExePath() => Path.Combine(DefaultDir(), "BootService", "OpenTURZX.BootService.exe");

    public BootDisplayConfig Load()
    {
        try
        {
            if (!File.Exists(_path)) return new BootDisplayConfig(RegisteredApps: Array.Empty<BootRegisteredApp>());
            var cfg = JsonSerializer.Deserialize<BootDisplayConfig>(File.ReadAllText(_path), JsonOpts);
            return cfg is null
                ? new BootDisplayConfig(RegisteredApps: Array.Empty<BootRegisteredApp>())
                : cfg with
                {
                    RotationDegrees = NormalizeRotation(cfg.RotationDegrees),
                    Brightness = Math.Clamp(cfg.Brightness, 0, 100),
                    Language = string.IsNullOrWhiteSpace(cfg.Language) ? "en" : cfg.Language,
                    RegisteredApps = cfg.RegisteredApps ?? Array.Empty<BootRegisteredApp>(),
                };
        }
        catch (JsonException ex)
        {
            // Invalid content: keep the old bytes once in <name>.bad, then continue with defaults.
            KeepBadCopy(ex);
            return new BootDisplayConfig(RegisteredApps: Array.Empty<BootRegisteredApp>());
        }
        catch
        {
            // Cannot be read now: defaults for this call, Save() checks the file again.
            return new BootDisplayConfig(RegisteredApps: Array.Empty<BootRegisteredApp>());
        }
    }

    // Copies the current file to <name>.bad (replacing an older copy) and logs one line. Best effort.
    private void KeepBadCopy(Exception ex)
    {
        try
        {
            File.Copy(_path, _path + ".bad", overwrite: true);
            Log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "bootcfg", "damaged config copied to " + _path + ".bad: " + ex.Message);
        }
        catch { }
    }

    public void Save(BootDisplayConfig config)
    {
        // A file that exists but cannot be read now must not be overwritten with defaults.
        if (File.Exists(_path) && !CanRead())
        {
            Log?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "bootcfg", "save skipped, config unreadable: " + _path);
            return;
        }
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var normalized = config with
        {
            RotationDegrees = NormalizeRotation(config.RotationDegrees),
            Brightness = Math.Clamp(config.Brightness, 0, 100),
            Language = string.IsNullOrWhiteSpace(config.Language) ? "en" : config.Language,
            RegisteredApps = config.RegisteredApps ?? Array.Empty<BootRegisteredApp>(),
        };
        var tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(normalized, JsonOpts));
        File.Move(tmp, _path, overwrite: true);
    }

    // Registers or updates a user's OpenTURZX.exe path (refcounted per UserSid).
    public BootDisplayConfig UpsertApp(string userSid, string exePath)
    {
        var cfg = Load();
        if (string.IsNullOrWhiteSpace(userSid) || string.IsNullOrWhiteSpace(exePath)) return cfg;
        var list = (cfg.RegisteredApps ?? Array.Empty<BootRegisteredApp>())
            .Where(a => !string.Equals(a.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            .ToList();
        list.Add(new BootRegisteredApp(userSid, exePath));
        var next = cfg with { RegisteredApps = list };
        Save(next);
        return next;
    }

    // Claim only saves a new or moved app path. True when something was written.
    public bool RecordClaim(string? userSid, string? appPath, Func<string, bool> isAllowedPath)
    {
        if (string.IsNullOrWhiteSpace(userSid) || string.IsNullOrWhiteSpace(appPath)) return false;
        var known = Load().RegisteredApps ?? Array.Empty<BootRegisteredApp>();
        if (known.Any(a => string.Equals(a.UserSid, userSid, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(a.ExePath, appPath, StringComparison.OrdinalIgnoreCase))) return false;
        if (!isAllowedPath(appPath)) return false;
        UpsertApp(userSid, appPath);
        return true;
    }

    // Removes a user's autostart registration; returns the updated config (0 registered apps => ready for uninstall).
    public BootDisplayConfig RemoveUser(string userSid)
    {
        var cfg = Load();
        if (string.IsNullOrWhiteSpace(userSid)) return cfg;
        var list = (cfg.RegisteredApps ?? Array.Empty<BootRegisteredApp>())
            .Where(a => !string.Equals(a.UserSid, userSid, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var next = cfg with { RegisteredApps = list };
        Save(next);
        return next;
    }

    public BootDisplayConfig UpdateDisplay(int? rotationDegrees = null, int? brightness = null, string? language = null, bool? use12Hour = null)
    {
        var cfg = Load();
        var next = cfg with
        {
            RotationDegrees = rotationDegrees.HasValue ? NormalizeRotation(rotationDegrees.Value) : cfg.RotationDegrees,
            Brightness = brightness.HasValue ? Math.Clamp(brightness.Value, 0, 100) : cfg.Brightness,
            Language = !string.IsNullOrWhiteSpace(language) ? language : cfg.Language,
            Use12Hour = use12Hour ?? cfg.Use12Hour,
        };
        Save(next);
        return next;
    }

    // Returns true when at least one registered OpenTURZX.exe still exists on disk (or when no apps were ever registered).
    public bool AnyRegisteredAppExists(Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        var apps = Load().RegisteredApps;
        if (apps is null || apps.Count == 0) return false;
        foreach (var app in apps)
        {
            try { if (!string.IsNullOrWhiteSpace(app.ExePath) && exists(app.ExePath)) return true; }
            catch { }
        }
        return false;
    }

    // True when the file is missing (a save may create it) or can be opened for reading right now.
    private bool CanRead()
    {
        try
        {
            using var fs = File.Open(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static int NormalizeRotation(int deg)
    {
        int r = ((deg % 360) + 360) % 360;
        return r is 90 or 180 or 270 ? r : 0;
    }
}
