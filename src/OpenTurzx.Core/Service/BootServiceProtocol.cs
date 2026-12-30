// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenTurzx.Core.Service;

// Variant 2 (Pre-Logon / Lock-Screen Standby Service) IPC contract.
// Only fixed verbs (claim, release, update, status) are accepted; no arbitrary execution.
public static class BootServiceProtocol
{
    public const string ServiceName = "OpenTURZX.BootService";
    public const string PipeName = "OpenTURZX.BootService.Control";

    // SYSTEM + Administrators full control, Authenticated Users read/write; no Everyone, no Anonymous.
    public const string PipeSddl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GRGW;;;AU)";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize<T>(T msg) => JsonSerializer.Serialize(msg, JsonOpts);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOpts);
}

public sealed record BootServiceRequest(
    string Type,
    int Pid = 0,
    string? Mode = null,
    string? UserSid = null,
    string? AppPath = null,
    int? RotationDegrees = null,
    int? Brightness = null,
    string? Language = null,
    bool? Use12Hour = null,
    bool? AutostartEnabled = null);

public sealed record BootServiceResponse(
    bool Ok,
    string State = "standby",
    int? OwnerPid = null,
    int RegisteredCount = 0,
    bool ShouldUninstall = false,
    string? Error = null);

public enum BootDisplayMode
{
    Standby,
    Claimed,
    Off,
}

// Pure state machine for USB display ownership handoff between OpenTURZX.BootService (Session 0)
// and per-user OpenTURZX.exe instances (Session 1+).
public sealed class BootOwnershipStateMachine
{
    private readonly object _gate = new();
    private BootDisplayMode _mode = BootDisplayMode.Standby;
    private int? _ownerPid;
    private bool _suspended;

    public BootDisplayMode Mode { get { lock (_gate) return _mode; } }
    public int? OwnerPid { get { lock (_gate) return _ownerPid; } }
    public bool ShouldHoldDisplay { get { lock (_gate) return !_suspended && _mode == BootDisplayMode.Standby; } }

    // Session 1 client claims the display before opening USB/Serial/HID.
    public BootDisplayMode Claim(int pid)
    {
        if (pid <= 0) return Mode;
        lock (_gate)
        {
            _ownerPid = pid;
            _mode = BootDisplayMode.Claimed;
            return _mode;
        }
    }

    // Session 1 client releases the display (mode: "standby" on lock/logoff/switch, "off" on explicit Exit).
    public BootDisplayMode Release(int pid, string? mode)
    {
        lock (_gate)
        {
            if (_ownerPid is int cur && pid > 0 && cur != pid)
                return _mode; // Ignore stale release from an older/other session's client.
            _ownerPid = null;
            _mode = string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase)
                ? BootDisplayMode.Off
                : BootDisplayMode.Standby;
            return _mode;
        }
    }

    // Reclaims the display into Standby if the claiming Session 1 process crashed without sending RELEASE.
    public bool ReapDeadOwner(Func<int, bool> isAlive)
    {
        ArgumentNullException.ThrowIfNull(isAlive);
        lock (_gate)
        {
            if (_mode != BootDisplayMode.Claimed || _ownerPid is not int pid) return false;
            if (isAlive(pid)) return false;
            _ownerPid = null;
            _mode = BootDisplayMode.Standby;
            return true;
        }
    }

    public void OnSuspend()
    {
        lock (_gate) { _suspended = true; }
    }

    public void OnResume(Func<int, bool>? isAlive = null)
    {
        lock (_gate)
        {
            _suspended = false;
            if (_mode == BootDisplayMode.Claimed && _ownerPid is int pid && isAlive is not null && !isAlive(pid))
            {
                _ownerPid = null;
                _mode = BootDisplayMode.Standby;
            }
            else if (_mode == BootDisplayMode.Off)
            {
                // Wake to lock screen restores Standby if no user holds CLAIM.
                _mode = BootDisplayMode.Standby;
            }
        }
    }
}
