// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Transports;

// S16 UR10 (a): is the panel already held by another program (vendor TURZX app or another OpenTURZX)?
public interface IForeignOwnerProbe
{
    bool IsPanelOwnedByOther();
}

public sealed record ForeignProcessInfo(int ProcessId, string ProcessName, string? ExecutablePath, int? SessionId = null);

// Pure: process enumeration is injected; no Process.GetProcesses inside Core.
public sealed class ProcessForeignOwnerProbe : IForeignOwnerProbe
{
    private readonly Func<IEnumerable<ForeignProcessInfo>> _listProcesses;
    private readonly int _ownProcessId;
    private readonly int _ownSessionId; // 0 = unknown, no session filter

    public ProcessForeignOwnerProbe(Func<IEnumerable<ForeignProcessInfo>> listProcesses, int ownProcessId)
        : this(listProcesses, ownProcessId, 0)
    {
    }

    public ProcessForeignOwnerProbe(Func<IEnumerable<ForeignProcessInfo>> listProcesses, int ownProcessId, int ownSessionId)
    {
        _listProcesses = listProcesses;
        _ownProcessId = ownProcessId;
        _ownSessionId = ownSessionId;
    }

    public bool IsPanelOwnedByOther()
    {
        foreach (ForeignProcessInfo p in _listProcesses())
        {
            if (string.Equals(p.ProcessName, "TURZX", StringComparison.OrdinalIgnoreCase)) return true;
            // Another user's OpenTURZX does not count; an unknown session still does.
            bool sameSession = p.SessionId is null || _ownSessionId == 0 || p.SessionId == _ownSessionId;
            if (sameSession && p.ProcessId != _ownProcessId && string.Equals(p.ProcessName, "OpenTURZX", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

public sealed class NeverOwnedForeignOwnerProbe : IForeignOwnerProbe
{
    public static readonly NeverOwnedForeignOwnerProbe Instance = new();
    public bool IsPanelOwnedByOther() => false;
}
