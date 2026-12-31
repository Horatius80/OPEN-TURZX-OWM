// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Frames;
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
}
