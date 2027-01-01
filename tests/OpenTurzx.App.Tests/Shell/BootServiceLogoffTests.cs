// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Logging;
using OpenTurzx.Core.Service;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Fakes only: every RELEASE goes to the seam, never to the live BootService pipe.
public class BootServiceLogoffTests
{
    private const int PidA = 1001, PidB = 2002;

    private sealed class NoSched : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Nop();
        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs => 0; }

    // Serial panel with the exit sequence of the real one; records every command.
    private sealed class PanelLink(List<string> ops) : IDeviceLink, IExitSequenceLink
    {
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() { ops.Add("open"); return true; }
        public void Close() => ops.Add("close");
        public bool SetBrightness(int percent) { ops.Add($"brightness:{percent}"); return true; }
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() { ops.Add("poweroff"); return true; }
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
        public bool SaveConfigForExit() { ops.Add("saveconfig"); return true; }
        public bool ShutScreen() { ops.Add("shutscreen"); return true; }
    }

    // Passing ops connects one fake panel and records its commands there.
    private static ComposedDevices Devices(Action<string> release, bool handoff = true, List<string>? ops = null)
    {
        DeviceCandidate[] present = ops is null ? Array.Empty<DeviceCandidate>()
            : new[] { new DeviceCandidate(TransportChoice.Serial, 0x0525, 0xA4A7, "SER-1", "addr-a") };
        var rt = new DeviceRuntime(() => present, _ => new PanelLink(ops!), new NoSched());
        if (ops is not null)
        {
            rt.StartDiscovery(); // inline scheduler: the panel is connected on return
            Assert.Contains("open", ops);
        }
        var sm = new DeviceSessionManager(rt, _ => null, (_, _) => throw new InvalidOperationException(), new NoSched(), new Clock());
        var devices = new ComposedDevices(rt, sm) { ReleaseDisplay = release };
        devices.Finish(); // unhook the real OS session/power events; exit releases are still sent
        devices.EnableBootServiceHandoff = handoff;
        return devices;
    }

    [Theory]
    [InlineData(ReasonSessionEnding.Logoff, "standby")]
    [InlineData(ReasonSessionEnding.Shutdown, "off")]
    [InlineData(null, "off")]
    public async Task ReleaseAsync_SendsModeForExitReason(ReasonSessionEnding? reason, string expected)
    {
        var sent = new List<string>();
        var devices = Devices(sent.Add);
        if (reason is { } r) devices.NoteSessionEnding(r);

        await devices.ReleaseAsync(forceOff: true, CancellationToken.None);

        Assert.Equal(new[] { expected }, sent);
    }

    [Theory]
    [InlineData(ReasonSessionEnding.Logoff, "standby")]
    [InlineData(ReasonSessionEnding.Shutdown, "off")]
    [InlineData(null, "off")]
    public void Dispose_SendsModeForExitReason(ReasonSessionEnding? reason, string expected)
    {
        var sent = new List<string>();
        var devices = Devices(sent.Add);
        if (reason is { } r) devices.NoteSessionEnding(r);

        devices.Dispose();

        Assert.Equal(new[] { expected }, sent);
    }

    [Fact]
    public async Task Logoff_ReleasesPanelWithoutPowerOff_AndClosesPortBeforeStandby()
    {
        var ops = new List<string>();
        var devices = Devices(mode => ops.Add("release:" + mode), ops: ops);
        devices.NoteSessionEnding(ReasonSessionEnding.Logoff);

        await devices.ReleaseAsync(forceOff: true, CancellationToken.None);

        Assert.DoesNotContain("poweroff", ops);
        Assert.DoesNotContain("shutscreen", ops);
        Assert.DoesNotContain("saveconfig", ops);
        Assert.DoesNotContain("brightness:0", ops);
        Assert.Equal(new[] { "close", "release:standby" }, ops.TakeLast(2));
    }

    [Theory]
    [InlineData(ReasonSessionEnding.Shutdown)]
    [InlineData(null)]
    public async Task ShutdownAndExit_StillTurnThePanelOff(ReasonSessionEnding? reason)
    {
        var ops = new List<string>();
        var devices = Devices(mode => ops.Add("release:" + mode), ops: ops);
        if (reason is { } r) devices.NoteSessionEnding(r);

        await devices.ReleaseAsync(forceOff: true, CancellationToken.None);

        Assert.Contains("poweroff", ops);
        Assert.Contains("shutscreen", ops);
        Assert.Equal(new[] { "close", "release:off" }, ops.TakeLast(2));
    }

    [Fact]
    public async Task HandoffDisabled_SendsNothing()
    {
        var sent = new List<string>();
        var devices = Devices(sent.Add, handoff: false);
        devices.NoteSessionEnding(ReasonSessionEnding.Logoff);

        await devices.ReleaseAsync(forceOff: true, CancellationToken.None);
        devices.Dispose();

        Assert.Empty(sent);
    }

    [Fact]
    public async Task SecondUserLogsOff_ServiceHoldsStandby_UntilFirstUserClaims()
    {
        var service = new BootOwnershipStateMachine();
        var userB = Devices(mode => service.Release(PidB, mode));
        service.Claim(PidA);
        service.Release(PidA, "standby"); // A switches user
        service.Claim(PidB);

        userB.NoteSessionEnding(ReasonSessionEnding.Logoff);
        await userB.ReleaseAsync(forceOff: true, CancellationToken.None);

        Assert.Equal(BootDisplayMode.Standby, service.Mode);
        Assert.True(service.ShouldHoldDisplay);

        service.Claim(PidA);
        Assert.Equal(PidA, service.OwnerPid);
        userB.Dispose(); // late release from B

        Assert.Equal(BootDisplayMode.Claimed, service.Mode);
        Assert.Equal(PidA, service.OwnerPid);
    }

    [Fact]
    public void BackgroundUserLogsOff_OwnerKeepsDisplay()
    {
        var service = new BootOwnershipStateMachine();
        var userA = Devices(mode => service.Release(PidA, mode));
        service.Claim(PidA);
        service.Release(PidA, "standby");
        service.Claim(PidB);

        userA.NoteSessionEnding(ReasonSessionEnding.Logoff);
        userA.Dispose();

        Assert.Equal(BootDisplayMode.Claimed, service.Mode);
        Assert.Equal(PidB, service.OwnerPid);
    }

    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    // Devices with every pipe call faked; the fake service decides the last state.
    private static ComposedDevices Handover(BootOwnershipStateMachine service, Func<bool>? claim = null,
        Action<string>? release = null)
    {
        var devices = Devices(release ?? (mode => service.Release(PidA, mode)));
        devices.ServiceAvailable = () => true;
        devices.ClaimDisplay = claim ?? (() => { service.Claim(PidA); return true; });
        service.Claim(PidA);
        return devices;
    }

    private static Task Done(ComposedDevices devices) => devices.Handover.WaitAsync(Wait);

    [Theory]
    [InlineData(new[] { SessionSwitchReason.SessionLock, SessionSwitchReason.SessionUnlock }, BootDisplayMode.Claimed)]
    [InlineData(new[] { SessionSwitchReason.SessionLock, SessionSwitchReason.SessionUnlock, SessionSwitchReason.SessionLock }, BootDisplayMode.Standby)]
    [InlineData(new[] { SessionSwitchReason.SessionLock, SessionSwitchReason.ConsoleDisconnect }, BootDisplayMode.Standby)]
    public async Task QuickSwitches_EndWithTheRightOwner(SessionSwitchReason[] reasons, BootDisplayMode expected)
    {
        var service = new BootOwnershipStateMachine();
        var claimed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var devices = Handover(service, () => { service.Claim(PidA); claimed.TrySetResult(); return true; });

        foreach (var reason in reasons) devices.HandleSessionSwitch(reason);
        if (expected == BootDisplayMode.Claimed) await claimed.Task.WaitAsync(Wait);
        await Done(devices);

        Assert.Equal(expected, service.Mode);
    }

    [Fact]
    public async Task LockWhileClaimIsRunning_EndsInStandby()
    {
        var service = new BootOwnershipStateMachine();
        using var entered = new ManualResetEventSlim();
        using var gate = new ManualResetEventSlim();
        using var standby2 = new ManualResetEventSlim();
        var claimed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int standbys = 0;
        var devices = Handover(service,
            () => { entered.Set(); gate.Wait(Wait); service.Claim(PidA); claimed.TrySetResult(); return true; },
            mode => { service.Release(PidA, mode); if (Interlocked.Increment(ref standbys) == 2) standby2.Set(); });

        devices.HandleSessionSwitch(SessionSwitchReason.SessionLock);
        await Done(devices);
        devices.HandleSessionSwitch(SessionSwitchReason.SessionUnlock);
        Assert.True(entered.Wait(Wait));
        devices.HandleSessionSwitch(SessionSwitchReason.SessionLock);
        standby2.Wait(TimeSpan.FromSeconds(1)); // must not pass a running claim
        gate.Set();
        await claimed.Task.WaitAsync(Wait);
        await Done(devices);

        Assert.Equal(BootDisplayMode.Standby, service.Mode);
    }

    [Fact]
    public async Task UnlockWithoutLock_OrWithoutService_DoesNotClaim()
    {
        var sent = new List<string>();
        int claims = 0;
        var devices = Devices(sent.Add);
        devices.ServiceAvailable = () => false;
        devices.ClaimDisplay = () => { claims++; return true; };

        devices.HandleSessionSwitch(SessionSwitchReason.SessionUnlock);
        devices.HandleSessionSwitch(SessionSwitchReason.SessionLock);
        devices.HandleSessionSwitch(SessionSwitchReason.SessionUnlock);
        await Done(devices);

        Assert.Empty(sent);
        Assert.Equal(0, claims);
    }

    [Theory]
    [InlineData("claim throws")]
    [InlineData("claim refused")]
    [InlineData("standby throws")]
    [InlineData("service throws")]
    public async Task FailedHandoverStep_WritesOneLogLine(string fault)
    {
        var dir = Path.Combine(Path.GetTempPath(), "t1240-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sent = new List<string>();
            var claimed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var devices = Devices(mode =>
            {
                sent.Add(mode);
                if (fault == "standby throws" && sent.Count == 1) throw new IOException("boom");
            });
            devices.ServiceAvailable = () => fault == "service throws" && sent.Count == 0 && !claimed.Task.IsCompleted
                ? throw new IOException("boom") : true;
            devices.ClaimDisplay = () =>
            {
                claimed.TrySetResult();
                if (fault == "claim throws") throw new IOException("boom");
                return fault != "claim refused";
            };
            using (var log = new RollingLog(new RollingLogOptions { Directory = dir }))
            {
                devices.Log = log;
                devices.HandleSessionSwitch(SessionSwitchReason.SessionLock);
                if (fault == "service throws") claimed.TrySetResult();
                else
                {
                    devices.HandleSessionSwitch(SessionSwitchReason.SessionUnlock);
                    await claimed.Task.WaitAsync(Wait);
                }
                await Done(devices);
                devices.HandleSessionSwitch(SessionSwitchReason.SessionLock);
                await Done(devices);
            }

            var lines = Directory.GetFiles(dir, "app-*.log").SelectMany(File.ReadAllLines).ToArray();
            Assert.Single(lines, l => l.Contains("handover"));
            Assert.Equal("standby", sent.Last());
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task FailedHandoverStep_WithoutLog_DoesNotThrow()
    {
        var devices = Devices(_ => throw new IOException("boom"));
        devices.ServiceAvailable = () => true;

        devices.HandleSessionSwitch(SessionSwitchReason.SessionLock);
        await Done(devices);

        Assert.True(devices.Handover.IsCompletedSuccessfully);
    }

    // Source-text wiring pins: both switch branches call the live BootService pipe.
    private static string SessionSwitchBody()
    {
        const string rel = @"OpenTurzx.App\Shell\Adapters.cs";
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", rel))) dir = dir.Parent;
        Assert.NotNull(dir);
        var src = File.ReadAllText(Path.Combine(dir!.FullName, "src", rel));
        var at = src.IndexOf("void OnSessionSwitch(", StringComparison.Ordinal);
        var end = src.IndexOf("void OnPowerModeChanged(", StringComparison.Ordinal);
        Assert.True(at >= 0 && end > at, "OnSessionSwitch not found");
        return src[at..end];
    }

    [Fact]
    public void Unlock_ClaimsOnlyAfterLockReleaseAndStandby()
    {
        var body = SessionSwitchBody();
        var stored = body.IndexOf("_lockReleaseTask = Task.Run(", StringComparison.Ordinal);
        var standby = body.IndexOf("ReleaseDisplay(\"standby\")", StringComparison.Ordinal);
        Assert.True(stored >= 0 && standby > stored, "lock branch must keep the release + standby task");

        var unlock = body[body.IndexOf("SessionSwitchReason.SessionUnlock", StringComparison.Ordinal)..];
        var capture = unlock.IndexOf("= _lockReleaseTask;", StringComparison.Ordinal);
        var cleared = unlock.IndexOf("_releasedForLock = false;", StringComparison.Ordinal);
        var wait = unlock.IndexOf("await release.ConfigureAwait(false); } catch { }", StringComparison.Ordinal);
        var relocked = unlock.IndexOf("if (_releasedForLock) return;", StringComparison.Ordinal);
        var claim = unlock.IndexOf("ClaimDisplay()", StringComparison.Ordinal);
        var discover = unlock.IndexOf("Runtime.StartDiscovery()", StringComparison.Ordinal);
        Assert.True(capture >= 0 && cleared > capture, "unlock must take the task before clearing the flag");
        Assert.True(wait > cleared, "unlock must await the release and survive its failure");
        Assert.True(relocked > wait, "a new lock during the wait must cancel the claim");
        Assert.True(claim > relocked && discover > claim, "Claim then discovery come last");
    }
}
