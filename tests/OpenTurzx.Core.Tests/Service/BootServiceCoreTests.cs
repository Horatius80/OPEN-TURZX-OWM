// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class BootServiceCoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-bootsvc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void PipeSddl_AllowsSystemAdminsAndAuthenticatedUsers_NoEveryoneOrAnonymous()
    {
        Assert.Contains("(A;;GA;;;SY)", BootServiceProtocol.PipeSddl);
        Assert.Contains("(A;;GA;;;BA)", BootServiceProtocol.PipeSddl);
        Assert.Contains("(A;;GRGW;;;AU)", BootServiceProtocol.PipeSddl);
        Assert.DoesNotContain(";;;WD)", BootServiceProtocol.PipeSddl);
        Assert.DoesNotContain(";;;AN)", BootServiceProtocol.PipeSddl);
    }

    [Fact]
    public void OwnershipStateMachine_MultiUserHandoffAndCrashRecovery()
    {
        var sm = new BootOwnershipStateMachine();
        Assert.Equal(BootDisplayMode.Standby, sm.Mode);
        Assert.True(sm.ShouldHoldDisplay);

        // User A claims
        sm.Claim(1001);
        Assert.Equal(BootDisplayMode.Claimed, sm.Mode);
        Assert.Equal(1001, sm.OwnerPid);
        Assert.False(sm.ShouldHoldDisplay);

        // Stale release from another PID is ignored
        sm.Release(9999, "standby");
        Assert.Equal(BootDisplayMode.Claimed, sm.Mode);
        Assert.Equal(1001, sm.OwnerPid);

        // User A locks (Win+L) -> standby
        sm.Release(1001, "standby");
        Assert.Equal(BootDisplayMode.Standby, sm.Mode);
        Assert.Null(sm.OwnerPid);
        Assert.True(sm.ShouldHoldDisplay);

        // User B claims, then crashes without releasing
        sm.Claim(2002);
        Assert.False(sm.ReapDeadOwner(p => p == 2002));
        Assert.True(sm.ReapDeadOwner(_ => false));
        Assert.Equal(BootDisplayMode.Standby, sm.Mode);
        Assert.True(sm.ShouldHoldDisplay);

        // Explicit Exit ("off") keeps display off until resume
        sm.Claim(3003);
        sm.Release(3003, "off");
        Assert.Equal(BootDisplayMode.Off, sm.Mode);
        Assert.False(sm.ShouldHoldDisplay);

        // Suspend / Resume restores standby on wake
        sm.OnSuspend();
        Assert.False(sm.ShouldHoldDisplay);
        sm.OnResume();
        Assert.Equal(BootDisplayMode.Standby, sm.Mode);
        Assert.True(sm.ShouldHoldDisplay);
    }

    [Fact]
    public void ConfigStore_RefcountsMultipleUsers_AndDetectsMissingPortableExe()
    {
        var store = new BootDisplayConfigStore(Path.Combine(_dir, "boot-display.json"));

        store.UpdateDisplay(rotationDegrees: 90, brightness: 80, language: "cs", use12Hour: false);
        store.UpsertApp("S-1-5-21-USER-A", @"D:\Apps\OpenTURZX\OpenTURZX.exe");
        store.UpsertApp("S-1-5-21-USER-B", @"E:\Portable\OpenTURZX.exe");

        var loaded = store.Load();
        Assert.Equal(90, loaded.RotationDegrees);
        Assert.Equal(80, loaded.Brightness);
        Assert.Equal("cs", loaded.Language);
        Assert.Equal(2, loaded.RegisteredApps!.Count);

        // Moving portable app updates path for User A without duplicating User A
        store.UpsertApp("S-1-5-21-USER-A", @"D:\NewDir\OpenTURZX.exe");
        Assert.Equal(2, store.Load().RegisteredApps!.Count);

        // User B disables autostart -> User A still keeps service alive
        var afterB = store.RemoveUser("S-1-5-21-USER-B");
        Assert.Single(afterB.RegisteredApps!);

        // Missing portable detection
        Assert.True(store.AnyRegisteredAppExists(p => p == @"D:\NewDir\OpenTURZX.exe"));
        Assert.False(store.AnyRegisteredAppExists(_ => false));

        // Last user disables autostart -> count drops to 0 (ready to uninstall)
        var afterA = store.RemoveUser("S-1-5-21-USER-A");
        Assert.Empty(afterA.RegisteredApps!);
    }
}
