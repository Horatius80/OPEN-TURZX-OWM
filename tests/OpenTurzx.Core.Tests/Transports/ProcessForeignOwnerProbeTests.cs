// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S16-00 UR10 (a) default Windows probe. RED: ProcessForeignOwnerProbe and ForeignProcessInfo do not exist yet.
// Process enumeration is injected (no real Process.GetProcesses in unit tests).
// Detects: process name "TURZX" (case-insensitive, any path), or another OpenTURZX instance (name "OpenTURZX",
// case-insensitive, any path) whose PID differs from our own.
public class ProcessForeignOwnerProbeTests
{
    private const int OwnPid = 4000;

    private static ProcessForeignOwnerProbe Probe(params ForeignProcessInfo[] procs) =>
        new(() => procs, OwnPid);

    // P1: empty process list -> not owned.
    [Fact]
    public void S16_00_P1_EmptyProcessList_NotOwned()
    {
        Assert.False(Probe().IsPanelOwnedByOther());
    }

    // P2: TURZX.exe running from Program Files -> owned.
    [Fact]
    public void S16_00_P2_TurzxProcess_AnyPath_Owned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(1234, "TURZX", @"C:\Program Files\TURZX\TURZX.exe"));
        Assert.True(probe.IsPanelOwnedByOther());
    }

    // P3: name match is case-insensitive and path-independent -> owned.
    [Fact]
    public void S16_00_P3_TurzxProcess_CaseInsensitiveNameAndPortablePath_Owned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(2222, "turzx", @"D:\portable\turzx.exe"));
        Assert.True(probe.IsPanelOwnedByOther());
    }

    // P4: a different program whose name merely starts with TURZX is not the panel owner -> not owned.
    [Fact]
    public void S16_00_P4_SimilarlyNamedHelper_NotOwned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(3333, "TURZXHelper", @"C:\tools\TURZXHelper.exe"));
        Assert.False(probe.IsPanelOwnedByOther());
    }

    // P5: another OpenTURZX instance (different PID) -> owned.
    [Fact]
    public void S16_00_P5_OtherOpenTurzxInstance_Owned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(5555, "OpenTURZX", @"C:\Apps\OpenTURZX\OpenTURZX.exe"));
        Assert.True(probe.IsPanelOwnedByOther());
    }

    // P6: our own OpenTURZX process (same PID) is excluded -> not owned.
    [Fact]
    public void S16_00_P6_OwnOpenTurzxProcess_Excluded_NotOwned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(OwnPid, "OpenTURZX", @"C:\Apps\OpenTURZX\OpenTURZX.exe"));
        Assert.False(probe.IsPanelOwnedByOther());
    }

    // P7: unrelated process only -> not owned.
    [Fact]
    public void S16_00_P7_UnrelatedProcess_NotOwned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(6666, "notepad", @"C:\Windows\notepad.exe"));
        Assert.False(probe.IsPanelOwnedByOther());
    }

    // P8: own PID excluded but a foreign TURZX among several processes -> owned.
    [Fact]
    public void S16_00_P8_MixedList_ForeignTurzxFoundAmongOthers_Owned()
    {
        ProcessForeignOwnerProbe probe = Probe(
            new ForeignProcessInfo(OwnPid, "OpenTURZX", @"C:\Apps\OpenTURZX\OpenTURZX.exe"),
            new ForeignProcessInfo(6666, "notepad", @"C:\Windows\notepad.exe"),
            new ForeignProcessInfo(1234, "TURZX", @"C:\Program Files\TURZX\TURZX.exe"));
        Assert.True(probe.IsPanelOwnedByOther());
    }

    private const int OwnSession = 1;
    private const int OtherSession = 2;

    private static ProcessForeignOwnerProbe SessionProbe(params ForeignProcessInfo[] procs) =>
        new(() => procs, OwnPid, OwnSession);

    [Theory]
    [InlineData("OpenTURZX", OtherSession, false)]
    [InlineData("openturzx", OtherSession, false)]
    [InlineData("OpenTURZX", OwnSession, true)]
    [InlineData("openturzx", OwnSession, true)]
    [InlineData("OpenTURZX", null, true)]
    [InlineData("TURZX", OtherSession, true)]
    [InlineData("turzx", OtherSession, true)]
    public void T1212_SessionRule(string name, int? session, bool owned)
    {
        ProcessForeignOwnerProbe probe = SessionProbe(new ForeignProcessInfo(5555, name, null, session));
        Assert.Equal(owned, probe.IsPanelOwnedByOther());
    }

    [Fact]
    public void T1212_NoOwnSession_OtherSessionOpenTurzx_Owned()
    {
        ProcessForeignOwnerProbe probe = Probe(new ForeignProcessInfo(5555, "OpenTURZX", null, OtherSession));
        Assert.True(probe.IsPanelOwnedByOther());
    }
}
