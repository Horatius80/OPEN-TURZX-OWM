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

public sealed record ForeignProcessInfo(int ProcessId, string ProcessName, string? ExecutablePath);

// Pure: process enumeration is injected; no Process.GetProcesses inside Core.
public sealed class ProcessForeignOwnerProbe : IForeignOwnerProbe
{
    private readonly Func<IEnumerable<ForeignProcessInfo>> _listProcesses;
    private readonly int _ownProcessId;

    public ProcessForeignOwnerProbe(Func<IEnumerable<ForeignProcessInfo>> listProcesses, int ownProcessId)
    {
        _listProcesses = listProcesses;
        _ownProcessId = ownProcessId;
    }

    public bool IsPanelOwnedByOther()
    {
        foreach (ForeignProcessInfo p in _listProcesses())
        {
            if (string.Equals(p.ProcessName, "TURZX", StringComparison.OrdinalIgnoreCase)) return true;
            if (p.ProcessId != _ownProcessId && string.Equals(p.ProcessName, "OpenTURZX", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

public sealed class NeverOwnedForeignOwnerProbe : IForeignOwnerProbe
{
    public static readonly NeverOwnedForeignOwnerProbe Instance = new();
    public bool IsPanelOwnedByOther() => false;
}
