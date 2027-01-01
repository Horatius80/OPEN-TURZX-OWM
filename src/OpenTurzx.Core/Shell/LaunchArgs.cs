// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenTurzx.Core.Shell;

// S08 sec 2.1 launch arguments.
public sealed record LaunchArgs(
    bool Autostart,
    bool NoActivate,
    string? SettingsDir,
    string? Port,
    bool Version,
    IReadOnlyList<string> Unknown,
    bool HasError,
    bool Install = false,
    bool Uninstall = false,
    bool Quiet = false,
    bool KeepSettings = false,
    bool DeleteSettings = false,
    bool Smoke = false,
    string? CrashTest = null,
    bool Editor = false,
    bool RemovePermanent = false,
    bool Restart = false,
    bool ApplyUpdate = false,
    int? ParentPid = null,
    string? UpdatedVersion = null,
    bool UpdateFailed = false)
{
    public static LaunchArgs Parse(string[] args)
    {
        bool smoke = false, install = false, uninstall = false, quiet = false, keep = false, del = false;
        bool removePerm = false, restart = false, applyUpdate = false, updateFailed = false;
        bool autostart = false, noActivate = false, version = false, error = false, editor = false;
        string? settings = null, port = null, crash = null, updated = null;
        int? parentPid = null;
        var unknown = new List<string>();
        args ??= Array.Empty<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--autostart":
                case "-auto": autostart = true; break;
                case "--no-activate": noActivate = true; break;
                case "--install": install = true; break;
                case "--uninstall": uninstall = true; break;
                case "--quiet": quiet = true; break;
                case "--keep-settings": keep = true; break;
                case "--delete-settings": del = true; break;
                case "--version": version = true; break;
                case "--smoke": smoke = true; break;
                case "--editor": editor = true; break;
                case "--restart": restart = true; break;
                case "--remove-permanent": removePerm = true; break;
                case "--settings-dir":
                    if (i + 1 < args.Length) settings = args[++i]; else error = true;
                    break;
                case "--port":
                    if (i + 1 < args.Length) port = args[++i]; else error = true;
                    break;
                case "--apply-update": applyUpdate = true; break;
                case "--updated":
                    if (i + 1 < args.Length) updated = args[++i]; else error = true;
                    break;
                case "--update-failed": updateFailed = true; break;
                case "--parent":
                    if (i + 1 < args.Length
                        && int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out int pid) && pid > 0)
                        parentPid = pid;
                    else error = true;
                    break;
                case "--crash-test=view-ctor": crash = "view-ctor"; break;
                case "--crash-test=dispatcher-post": crash = "dispatcher-post"; break;
                default: unknown.Add(args[i]); break;
            }
        }
        return new LaunchArgs(autostart, noActivate, settings, port, version, unknown, error, install, uninstall, quiet, keep, del, smoke, crash, editor, removePerm, restart, applyUpdate, parentPid, updated, updateFailed);
    }
}
