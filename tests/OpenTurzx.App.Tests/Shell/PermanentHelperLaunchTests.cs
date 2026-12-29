// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S34 Design 3/4/5, Nemesis answers 3/4 (binding). RED: seam types OpenTurzx.App.Shell.PermanentTaskElevatedLauncher,
// OpenTurzx.App.Shell.VerifiedHelperPipeConnector and the 7-arg ElevatedHelperLauncher ctor (appBuild) do not exist yet.
// Every OS access is faked: task runner, runas launcher, server identity, pipe. No UAC, no ShellExecute, no real task.
public sealed class PermanentHelperLaunchTests
{
    private const string Nonce = "00112233445566778899aabbccddeeff";
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string AppDirectory = @"C:\Fake\OpenTURZX";
    private const string TargetHelper = @"C:\Program Files\OpenTURZX\Helper\OpenTURZX.Helper.exe";
    private const string TaskName = @"\OpenTURZX\Helper-S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string AppBuild = "1.1.0";
    private const int ParentPid = 4242;
    private const int HelperPid = 7777;

    // HLP5 per-session args; the task receives exactly this string as $(Arg0).
    private static readonly string SessionArgs = $"--pipe-nonce {Nonce} --parent-pid {ParentPid} --user-sid {UserSid}";
    private static readonly string LocalHelper = Path.Combine(AppDirectory, "OpenTURZX.Helper.exe");

    // S34 Design 3: IsPermanent -> task run with per-session args; no runas/UAC. Not permanent -> existing runas path (HLP8).
    [Fact]
    public void PermanentProbe_IsPermanent_RunsTaskWithPerSessionArgs_NoRunas()
    {
        var runas = new LauncherFakeElevatedLauncher();
        var tasks = new TaskRecorder();
        var sut = (IElevatedLauncher)Make("PermanentTaskElevatedLauncher", runas,
            (Func<PermanentHelperProbe>)Permanent, (Func<string, string, ElevatedLaunchResult>)tasks.Run, TaskName);

        var result = sut.Launch(new ElevatedLaunchRequest(LocalHelper, SessionArgs));

        Assert.Single(tasks.Runs);
        Assert.Equal(TaskName, tasks.Runs[0].Task);
        Assert.Equal(SessionArgs, tasks.Runs[0].Args);
        Assert.Matches(@"^--pipe-nonce [0-9a-f]{32} --parent-pid 4242 --user-sid S-1-[0-9-]+$", tasks.Runs[0].Args);
        Assert.Empty(runas.Requests);
        Assert.Equal(HelperPid, result.Process!.ProcessId);
    }

    // S34 Design 3 / Nemesis 4: probe false (task or hash drift) -> per-start runas fallback once, no task run.
    [Theory]
    [InlineData("task-drift")]
    [InlineData("hash-drift")]
    public void PermanentProbe_NotPermanent_UsesRunasOnce_NeverRunsTask(string reason)
    {
        var runas = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var tasks = new TaskRecorder();
        var sut = (IElevatedLauncher)Make("PermanentTaskElevatedLauncher", runas,
            (Func<PermanentHelperProbe>)(() => new PermanentHelperProbe(false, reason)),
            (Func<string, string, ElevatedLaunchResult>)tasks.Run, TaskName);

        var result = sut.Launch(new ElevatedLaunchRequest(LocalHelper, SessionArgs));

        Assert.Empty(tasks.Runs);
        Assert.Single(runas.Requests);
        Assert.Equal(LocalHelper, runas.Requests[0].FilePath);
        Assert.Equal(HelperPid, result.Process!.ProcessId);
    }

    // S34 Design 4 / Nemesis 3: server must be elevated and its canonical image == Program Files helper.
    // Mismatch -> disconnect (no hello), helper-unavailable, runas fallback exactly once.
    [Fact]
    public async Task ServerIdentity_NotElevatedProgramFilesHelper_DisconnectsAndFallsBackToRunasOnce()
    {
        var runas = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var tasks = new TaskRecorder();
        var channel = new LauncherFakeChannel();
        var identityCalls = new List<(int Pid, string Path)>();
        var verified = Make("VerifiedHelperPipeConnector", new FixedConnector(channel, HelperPid),
            (Func<int, string, bool>)((pid, path) => { identityCalls.Add((pid, path)); return false; }), TargetHelper);
        var elevated = Make("PermanentTaskElevatedLauncher", runas,
            (Func<PermanentHelperProbe>)Permanent, (Func<string, string, ElevatedLaunchResult>)tasks.Run, TaskName);
        var launcher = NewLauncher((IElevatedLauncher)elevated, (IHelperPipeConnector)verified);

        await launcher.RequestElevationAsync();

        Assert.Single(tasks.Runs);
        Assert.Single(identityCalls);
        Assert.Equal(HelperPid, identityCalls[0].Pid);
        Assert.Equal(TargetHelper, identityCalls[0].Path);
        Assert.Empty(channel.Requests);
        Assert.Equal(HelperLinkState.HelperUnavailable, launcher.State);

        await launcher.RequestElevationAsync();

        Assert.Single(runas.Requests);
        Assert.Equal(LocalHelper, runas.Requests[0].FilePath);
    }

    // S34 Design 5 / USER checkbox: hello build != app build -> runas fallback with the LOCAL helper, status update-needed.
    [Fact]
    public async Task HelloBuild_DiffersFromApp_FallsBackToLocalHelperRunas_WithUpdateNeeded()
    {
        var runas = new LauncherFakeElevatedLauncher(new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0));
        var tasks = new TaskRecorder();
        var channel = new LauncherFakeChannel(); // fake hello reports build "test"
        var elevated = Make("PermanentTaskElevatedLauncher", runas,
            (Func<PermanentHelperProbe>)Permanent, (Func<string, string, ElevatedLaunchResult>)tasks.Run, TaskName);
        var ctor = typeof(ElevatedHelperLauncher).GetConstructor(new[]
        {
            typeof(IElevatedLauncher), typeof(IHelperPipeConnector), typeof(string), typeof(int), typeof(string),
            typeof(Func<string>), typeof(string),
        });
        Assert.True(ctor is not null, "seam missing: ElevatedHelperLauncher(..., Func<string> nonceFactory, string appBuild)");
        var launcher = (ElevatedHelperLauncher)ctor!.Invoke(new object[]
        {
            (IElevatedLauncher)elevated, new FixedConnector(channel, HelperPid), AppDirectory, ParentPid, UserSid,
            (Func<string>)(() => Nonce), AppBuild,
        });

        await launcher.RequestElevationAsync();

        Assert.Single(tasks.Runs);
        Assert.Single(runas.Requests);
        Assert.Equal(LocalHelper, runas.Requests[0].FilePath);
        Assert.Contains("update-needed", launcher.UnavailableReason ?? string.Empty);
    }

    private static PermanentHelperProbe Permanent() => new(true);

    private static ElevatedHelperLauncher NewLauncher(IElevatedLauncher elevated, IHelperPipeConnector connector) =>
        new(elevated, connector, AppDirectory, ParentPid, UserSid, () => Nonce);

    // Reflection seam: fails with "seam missing" until the type exists in the App Shell namespace.
    private static object Make(string name, params object[] args)
    {
        var t = typeof(ElevatedHelperLauncher).Assembly.GetType("OpenTurzx.App.Shell." + name);
        Assert.True(t is not null, "seam missing: OpenTurzx.App.Shell." + name);
        return Activator.CreateInstance(t!, args)!;
    }

    private sealed class TaskRecorder
    {
        public List<(string Task, string Args)> Runs { get; } = new();

        public ElevatedLaunchResult Run(string task, string args)
        {
            Runs.Add((task, args));
            return new ElevatedLaunchResult(new LauncherFakeProcess(HelperPid), 0);
        }
    }

    private sealed class FixedConnector : IHelperPipeConnector
    {
        private readonly IHelperChannel _channel;
        private readonly int _serverPid;

        public FixedConnector(IHelperChannel channel, int serverPid)
        {
            _channel = channel;
            _serverPid = serverPid;
        }

        public HelperPipeConnection? Connect(string pipeName, TimeSpan timeout) => new(_channel, _serverPid);
    }
}
