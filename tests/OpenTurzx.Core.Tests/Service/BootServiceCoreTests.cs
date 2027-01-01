// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Service;
using OpenTurzx.Core.Transports;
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
        Assert.Contains("(A;;0x12019b;;;AU)", BootServiceProtocol.PipeSddl);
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

    private const string SidA = "S-1-5-21-USER-A";
    private const string SidB = "S-1-5-21-USER-B";
    private const string PathA = @"D:\Apps\OpenTURZX\OpenTURZX.exe";
    private const string PathB = @"E:\Portable\OpenTURZX.exe";

    private BootDisplayConfigStore SeededStore(out string file)
    {
        file = Path.Combine(_dir, "boot-display.json");
        var store = new BootDisplayConfigStore(file);
        store.UpdateDisplay(rotationDegrees: 90, brightness: 80, language: "cs", use12Hour: true);
        store.UpsertApp(SidA, PathA);
        store.UpsertApp(SidB, PathB);
        return store;
    }

    private static void AssertDisplayUnchanged(BootDisplayConfig cfg)
    {
        Assert.Equal(90, cfg.RotationDegrees);
        Assert.Equal(80, cfg.Brightness);
        Assert.Equal("cs", cfg.Language);
        Assert.True(cfg.Use12Hour);
    }

    [Theory]
    [InlineData(SidA, PathA)]
    [InlineData("s-1-5-21-user-a", @"d:\apps\openturzx\OPENTURZX.EXE")]
    public void RecordClaim_RegisteredSamePath_DoesNotWrite(string sid, string path)
    {
        var store = SeededStore(out var file);
        var past = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, past);
        var before = File.ReadAllBytes(file);

        Assert.False(store.RecordClaim(sid, path, _ => true));
        Assert.Equal(before, File.ReadAllBytes(file));
        Assert.Equal(past, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public void RecordClaim_RegisteredNewPath_UpdatesOnlyThatPath()
    {
        var store = SeededStore(out _);

        Assert.True(store.RecordClaim(SidA, @"D:\NewDir\OpenTURZX.exe", _ => true));

        var cfg = store.Load();
        Assert.Equal(2, cfg.RegisteredApps!.Count);
        Assert.Contains(new BootRegisteredApp(SidA, @"D:\NewDir\OpenTURZX.exe"), cfg.RegisteredApps);
        Assert.Contains(new BootRegisteredApp(SidB, PathB), cfg.RegisteredApps);
        AssertDisplayUnchanged(cfg);
    }

    [Fact]
    public void RecordClaim_RejectedPath_DoesNotWrite()
    {
        var store = SeededStore(out var file);
        var before = File.ReadAllBytes(file);

        Assert.False(store.RecordClaim(SidA, @"\\srv\share\a.exe", p => BootServiceProtocol.IsLocalAppPathAllowed(p)));
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public void RecordClaim_UnknownUser_IsAddedWithoutTouchingOthers()
    {
        var store = SeededStore(out _);

        Assert.True(store.RecordClaim("S-1-5-21-USER-C", @"D:\C\OpenTURZX.exe", _ => true));

        var cfg = store.Load();
        Assert.Equal(3, cfg.RegisteredApps!.Count);
        Assert.Contains(new BootRegisteredApp(SidA, PathA), cfg.RegisteredApps);
        Assert.Contains(new BootRegisteredApp(SidB, PathB), cfg.RegisteredApps);
        Assert.Contains(new BootRegisteredApp("S-1-5-21-USER-C", @"D:\C\OpenTURZX.exe"), cfg.RegisteredApps);
        AssertDisplayUnchanged(cfg);
    }

    [Theory]
    [InlineData(null, PathA)]
    [InlineData("", PathA)]
    [InlineData("  ", PathA)]
    [InlineData(SidA, null)]
    [InlineData(SidA, "")]
    [InlineData(SidA, "  ")]
    public void RecordClaim_BlankInput_DoesNotWrite(string? sid, string? path)
    {
        var file = Path.Combine(_dir, "boot-display.json");

        Assert.False(new BootDisplayConfigStore(file).RecordClaim(sid, path, _ => true));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Standby_EmptyScan_ScansAgainNextCall()
    {
        var rig = new PanelRig();

        Assert.False(rig.Refresh());
        Assert.False(rig.Refresh());

        Assert.Equal(2, rig.Scans);
    }

    [Fact]
    public void Standby_LoneLinkDropped_OpensTheNewAddress()
    {
        var rig = new PanelRig("COM3");
        Assert.True(rig.Refresh());
        rig.Panels.Sent("Serial:COM3");

        rig.Panels.Drop("Serial:COM3");
        rig.Move("COM7");

        Assert.True(rig.Refresh());
        Assert.Equal(new[] { "Serial:COM7" }, rig.Panels.Links.Keys);
        Assert.Equal("88inch", rig.Panels.Links["Serial:COM7"].PanelName);
        Assert.Equal(1, rig.Links[0].Closes);
        Assert.Equal(3, rig.Links[1].Brightness);
    }

    [Fact]
    public void Standby_OneOfTwoDropped_RescansAndKeepsTheOther()
    {
        var rig = new PanelRig("COM3", "COM4");
        rig.Refresh();
        rig.Panels.Sent("Serial:COM3");
        rig.Panels.Sent("Serial:COM4");

        rig.Panels.Drop("Serial:COM4");
        rig.Move("COM3", "COM9");

        Assert.True(rig.Refresh());
        Assert.Equal(3, rig.Links.Count);
        Assert.Equal(0, rig.Links[0].Closes);
        Assert.Contains("Serial:COM9", rig.Panels.Links.Keys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Standby_FailedOpen_IsClosedAndRetried(bool throws)
    {
        var rig = new PanelRig("COM3", "COM4");
        rig.OnOpen = l => l.Address != "COM4" || (throws ? throw new IOException("busy") : false);
        rig.Refresh();
        rig.Panels.Sent("Serial:COM3");

        rig.Refresh();

        Assert.Equal(2, rig.Scans);
        Assert.Equal(3, rig.Links.Count);
        Assert.Equal(1, rig.Links[1].Closes);
        Assert.Equal(1, rig.Links[2].Closes);
    }

    [Fact]
    public void Standby_AllProven_DoesNotScan()
    {
        var rig = new PanelRig("COM3");
        rig.Refresh();
        rig.Panels.Sent("Serial:COM3");

        Assert.False(rig.Refresh());

        Assert.Equal(1, rig.Scans);
    }

    [Fact]
    public void Standby_NeverSentLinkDropped_DoesNotForceScan()
    {
        var rig = new PanelRig("COM3", "COM4");
        rig.Refresh();
        rig.Panels.Sent("Serial:COM3");
        rig.Panels.Drop("Serial:COM4");

        Assert.False(rig.Refresh());

        Assert.Equal(1, rig.Scans);
    }

    [Fact]
    public void Standby_StopBeforeFirstCandidate_CreatesNothing()
    {
        var rig = new PanelRig("COM3") { Stop = true };

        Assert.False(rig.Refresh());

        Assert.Empty(rig.Links);
    }

    [Fact]
    public void Standby_StopDuringOpenPause_EndsWithinOneSlice()
    {
        var rig = new PanelRig("COM3", "COM4");
        rig.OnSleep = () => rig.Stop = true;
        rig.OnOpen = _ => { rig.Panels.Sleep(8000); return true; };

        Assert.False(rig.Refresh());

        Assert.Equal(new[] { 100 }, rig.Slept);
        Assert.Single(rig.Links);
        Assert.Equal(1, rig.Links[0].Closes);
        Assert.Empty(rig.Panels.Links);
    }

    [Fact]
    public void Standby_SleepOutsideRefresh_IgnoresStop()
    {
        var rig = new PanelRig { Stop = true };
        rig.Refresh();

        rig.Panels.Sleep(300);

        Assert.Equal(new[] { 300 }, rig.Slept);
    }

    [Fact]
    public void Standby_CloseAll_StartsClean()
    {
        var rig = new PanelRig("COM3", "COM4");
        rig.Refresh();
        rig.Panels.Sent("Serial:COM3");
        rig.Panels.Sent("Serial:COM4");

        rig.Panels.CloseAll();
        Assert.Empty(rig.Panels.Links);
        Assert.Equal(1, rig.Links[0].Closes);
        Assert.Equal(1, rig.Links[1].Closes);

        rig.Move("COM3");
        Assert.True(rig.Refresh());
        rig.Panels.Sent("Serial:COM3");
        Assert.False(rig.Refresh());
        Assert.Equal(2, rig.Scans);
    }

    private sealed class PanelRig
    {
        private string[] _addresses;

        public PanelRig(params string[] addresses)
        {
            _addresses = addresses;
            Panels = new StandbyPanels(3, ms => { Slept.Add(ms); OnSleep?.Invoke(); });
        }

        public StandbyPanels Panels { get; }
        public List<PanelLink> Links { get; } = new();
        public List<int> Slept { get; } = new();
        public int Scans { get; private set; }
        public bool Stop { get; set; }
        public Action? OnSleep { get; set; }
        public Func<PanelLink, bool> OnOpen { get; set; } = _ => true;

        public void Move(params string[] addresses) => _addresses = addresses;

        public bool Refresh() => Panels.Refresh(Scan, Create, () => Stop);

        private IReadOnlyList<DeviceCandidate> Scan()
        {
            Scans++;
            return Array.ConvertAll(_addresses, a => new DeviceCandidate(TransportChoice.Serial, 1, 2, "s", a));
        }

        private IDeviceLink Create(DeviceCandidate candidate)
        {
            var link = new PanelLink(this, candidate.Address);
            Links.Add(link);
            return link;
        }
    }

    private sealed class PanelLink : IDeviceLink
    {
        private readonly PanelRig _rig;
        public PanelLink(PanelRig rig, string address) { _rig = rig; Address = address; }
        public string Address { get; }
        public int Closes { get; private set; }
        public int Brightness { get; private set; }
        public DeviceTransportKind Kind => default;
        public int MinPeriodMs => 0;
        public bool Open() => _rig.OnOpen(this);
        public void Close() => Closes++;
        public bool SetBrightness(int percent) { Brightness = percent; return true; }
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }
}
