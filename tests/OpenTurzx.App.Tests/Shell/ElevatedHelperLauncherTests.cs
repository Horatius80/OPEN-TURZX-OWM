// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 sec 2.2.1 HLP-I4a RED tests: ElevatedHelperLauncher (HLP5, HLP8, HLP9; HLP-T11; A22, A27).
// Fakes only: no UAC, no ShellExecute, no real pipe, no helper process.
public sealed class ElevatedHelperLauncherTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string AppDirectory = @"C:\Fake\OpenTURZX";
    private const int ParentPid = 4242;
    private const int HelperPid = 7777;
    private const int ErrorCancelled = 1223;
    private const int ErrorFileNotFound = 2;

    // HLP8 / HLP5: helper exe next to the main exe; args exactly --pipe-nonce / --parent-pid / --user-sid.
    [Fact]
    public async Task RequestElevation_LaunchesHelperNextToMainExeWithHlp5Args()
    {
        var elevated = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var connector = new LauncherFakePipeConnector(HelperPid, new LauncherFakeChannel());
        var launcher = NewLauncher(elevated, connector);

        var outcome = await launcher.RequestElevationAsync();

        Assert.Equal(ElevationOutcome.Granted, outcome);
        Assert.Single(elevated.Requests);
        Assert.Equal(Path.Combine(AppDirectory, "OpenTURZX.Helper.exe"), elevated.Requests[0].FilePath);
        Assert.Equal($"--pipe-nonce {Nonce} --parent-pid {ParentPid} --user-sid {UserSid}", elevated.Requests[0].Arguments);
        Assert.Equal(HelperLinkState.Connected, launcher.State);
    }

    // HLP-T11 / HLP8: 1223 -> Declined; no second launch without MarkExplicitEnable; the explicit call launches again.
    [Fact]
    public async Task RequestElevation_Cancelled_IsDeclinedAndNotRelaunchedUntilExplicitEnable()
    {
        var elevated = new LauncherFakeElevatedLauncher(
            new ElevatedLaunchResult(null, ErrorCancelled),
            new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var connector = new LauncherFakePipeConnector(HelperPid, new LauncherFakeChannel());
        var launcher = NewLauncher(elevated, connector);

        var first = await launcher.RequestElevationAsync();
        Assert.Equal(ElevationOutcome.Declined, first);
        Assert.Single(elevated.Requests);

        var second = await launcher.RequestElevationAsync();
        Assert.Equal(ElevationOutcome.Declined, second);
        Assert.Single(elevated.Requests);

        launcher.MarkExplicitEnable();
        var third = await launcher.RequestElevationAsync();
        Assert.Equal(ElevationOutcome.Granted, third);
        Assert.Equal(2, elevated.Requests.Count);
    }

    // HLP8: other Win32 errors (file missing, blocked) -> helper-unavailable with a reason.
    [Fact]
    public async Task RequestElevation_OtherWin32Error_IsHelperUnavailableWithReason()
    {
        var elevated = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(null, ErrorFileNotFound));
        var connector = new LauncherFakePipeConnector(HelperPid, new LauncherFakeChannel());
        var launcher = NewLauncher(elevated, connector);

        await launcher.RequestElevationAsync();

        Assert.Equal(HelperLinkState.HelperUnavailable, launcher.State);
        Assert.NotNull(launcher.UnavailableReason);
        Assert.Contains("2", launcher.UnavailableReason!);
        Assert.Equal(0, connector.ConnectCount);
    }

    // HLP9 / IHelperHost.Stop: sends stop, then closes the pipe.
    [Fact]
    public async Task Stop_SendsStopAndClosesPipe()
    {
        var channel = new LauncherFakeChannel();
        var elevated = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var launcher = NewLauncher(elevated, new LauncherFakePipeConnector(HelperPid, channel));
        await launcher.RequestElevationAsync();

        launcher.Stop();

        Assert.Contains(channel.Requests, r => LauncherFakeChannel.TypeOf(r) == "stop");
        Assert.True(channel.Disposed);
        Assert.Equal(HelperLinkState.Disconnected, launcher.State);
    }

    // HLP9 / HLP8: Stop sends the pipe stop, waits 2 s grace on the launched process (from the launch result), Kill once if still running.
    [Fact]
    public async Task Stop_AfterGrantedLaunch_WaitsTwoSecondGraceThenKillsLaunchedProcess()
    {
        var channel = new LauncherFakeChannel();
        var process = new LauncherStubbornProcess(HelperPid);
        var elevated = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(process, 0));
        var launcher = NewLauncher(elevated, new LauncherFakePipeConnector(HelperPid, channel));
        Assert.Equal(ElevationOutcome.Granted, await launcher.RequestElevationAsync());

        launcher.Stop();

        Assert.Contains(channel.Requests, r => LauncherFakeChannel.TypeOf(r) == "stop");
        Assert.Equal(TimeSpan.FromSeconds(2), Assert.Single(process.WaitTimeouts));
        Assert.Equal(1, process.KillCount);
    }

    // Review (4): handshake failed (no pipe / connect timeout) -> the started helper process is killed.
    [Fact]
    public async Task HandshakeFailed_KillsStartedHelperProcess()
    {
        var process = new LauncherFakeProcess(HelperPid);
        var elevated = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(process, 0));
        var launcher = NewLauncher(elevated, new LauncherSilentPipeConnector());

        await launcher.RequestElevationAsync();

        Assert.Equal(HelperLinkState.HelperUnavailable, launcher.State);
        Assert.True(process.Killed, "started helper process was not killed after the failed handshake");
    }

    // Review (3): handshake failed -> latched for the session; a later request does not relaunch the helper.
    [Fact]
    public async Task HandshakeFailed_LatchesSession_NoAutomaticRelaunch()
    {
        var elevated = new LauncherFakeElevatedLauncher(
            new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0),
            new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var launcher = NewLauncher(elevated, new LauncherSilentPipeConnector());

        await launcher.RequestElevationAsync();
        await launcher.RequestElevationAsync();

        Assert.Single(elevated.Requests);
    }

    private sealed class LauncherSilentPipeConnector : IHelperPipeConnector
    {
        public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout) => null;
    }

    private static ElevatedHelperLauncher NewLauncher(IElevatedLauncher elevated, IHelperPipeConnector connector) =>
        new(elevated, connector, AppDirectory, ParentPid, UserSid, () => Nonce);
}

internal sealed class LauncherFakeElevatedLauncher : IElevatedLauncher
{
    private readonly Queue<ElevatedLaunchResult> _results;

    public LauncherFakeElevatedLauncher(params ElevatedLaunchResult[] results) => _results = new Queue<ElevatedLaunchResult>(results);

    public List<ElevatedLaunchRequest> Requests { get; } = new();

    public ElevatedLaunchResult Launch(ElevatedLaunchRequest request)
    {
        Requests.Add(request);
        return _results.Count > 0 ? _results.Dequeue() : new ElevatedLaunchResult(null, ErrorFileNotFound);
    }

    private const int ErrorFileNotFound = 2;
}

internal sealed class LauncherFakeProcess : IElevatedProcess
{
    public LauncherFakeProcess(int processId) => ProcessId = processId;

    public int ProcessId { get; }

    public bool Killed { get; private set; }

    public void Kill() => Killed = true;
}

internal sealed class LauncherFakeChannel : IHelperChannel
{
    public List<string> Requests { get; } = new();

    public bool Disposed { get; private set; }

    public string? Exchange(string requestJson, TimeSpan timeout)
    {
        Requests.Add(requestJson);
        using var doc = JsonDocument.Parse(requestJson);
        var root = doc.RootElement;
        var id = root.GetProperty("id").GetInt32();
        return root.GetProperty("type").GetString() == "hello"
            ? $"{{\"v\":1,\"id\":{id},\"ok\":true,\"code\":\"ok\",\"helperPid\":{HelperPidFromHello},\"nonce\":\"{root.GetProperty("nonce").GetString()}\",\"protocol\":1,\"build\":\"test\"}}"
            : $"{{\"v\":1,\"id\":{id},\"ok\":true,\"code\":\"ok\"}}";
    }

    private const int HelperPidFromHello = 7777;

    public void Dispose() => Disposed = true;

    public static string? TypeOf(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("type").GetString();
    }
}

internal sealed class LauncherStubbornProcess : IElevatedProcess, IElevatedProcessExit
{
    public LauncherStubbornProcess(int processId) => ProcessId = processId;

    public int ProcessId { get; }

    public List<TimeSpan> WaitTimeouts { get; } = new();

    public int KillCount { get; private set; }

    // Never exits within the grace period.
    public bool WaitForExit(TimeSpan timeout)
    {
        WaitTimeouts.Add(timeout);
        return false;
    }

    public void Kill() => KillCount++;
}

internal sealed class LauncherFakePipeConnector : IHelperPipeConnector
{
    private readonly IHelperChannel _channel;
    private readonly int _serverProcessId;

    public LauncherFakePipeConnector(int serverProcessId, IHelperChannel channel)
    {
        _serverProcessId = serverProcessId;
        _channel = channel;
    }

    public int ConnectCount { get; private set; }

    public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout)
    {
        ConnectCount++;
        return new HelperPipeConnection(_channel, _serverProcessId);
    }
}
