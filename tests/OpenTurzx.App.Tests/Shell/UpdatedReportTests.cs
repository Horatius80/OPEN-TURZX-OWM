// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// A start after an update opens the window and then tells the waiting applier that it succeeded.
[Collection("AppBootstrapStatics")]
public sealed class UpdatedReportTests : IDisposable
{
    private const string Version = "1.2.3.4";
    private readonly string _suffix = "." + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-updated-" + Guid.NewGuid().ToString("N"));
    private readonly FakeWindow _window = new();

    public void Dispose()
    {
        // Best effort: the pipe is absent when the run never started, and Send then returns exit code 3.
        using (var client = new SingleInstance(SingleInstance.DefaultMutexName + _suffix, SingleInstance.BuildPipeName() + _suffix))
            client.Send("EXIT");
        // Async exit may still hold settings.json for a moment; temp folder cleanup is best effort.
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        catch (IOException) { }
    }

    [Fact]
    public void UpdatedStart_OpensTheWindow_AndSignalsSuccess()
    {
        using var success = CreateSuccessEvent();

        int code = Run("--updated", Version);

        Assert.Equal(0, code);
        Assert.Equal(1, _window.ShowCount);
        Assert.True(success.WaitOne(0));
    }

    [Fact]
    public void UpdatedStart_SignalsOnlyAfterTheWindowIsShown()
    {
        using var success = CreateSuccessEvent();
        bool? signalledDuringShow = null;
        _window.OnShow = () => signalledDuringShow = success.WaitOne(0);

        Run("--updated", Version);

        Assert.False(signalledDuringShow);
        Assert.True(success.WaitOne(0));
    }

    [Fact]
    public void UpdatedStart_WithoutAWaitingApplier_StartsAndCreatesNoEvent()
    {
        int code = Run("--updated", Version);

        Assert.Equal(0, code);
        Assert.Equal(1, _window.ShowCount);
        Assert.False(EventWaitHandle.TryOpenExisting(ApplyUpdateCommand.SuccessEventName(_suffix), out _));
    }

    [Fact]
    public void NormalStart_ShowsNoWindow_AndSignalsNothing()
    {
        using var success = CreateSuccessEvent();

        int code = Run();

        Assert.Equal(0, code);
        Assert.Equal(0, _window.ShowCount);
        Assert.False(success.WaitOne(0));
    }

    [Fact]
    public void UpdatedWithoutAVersion_BehavesLikeANormalStart()
    {
        using var success = CreateSuccessEvent();

        int code = Run("--updated");

        Assert.Equal(0, code);
        Assert.Equal(0, _window.ShowCount);
        Assert.False(success.WaitOne(0));
    }

    [Fact]
    public void UpdatedStart_WhenTheWindowFails_DoesNotSignalSuccess()
    {
        using var success = CreateSuccessEvent();
        _window.OnShow = () => throw new InvalidOperationException("window failed");

        Assert.Throws<InvalidOperationException>(() => Run("--updated", Version));

        Assert.False(success.WaitOne(0));
    }

    private EventWaitHandle CreateSuccessEvent() =>
        new(false, EventResetMode.ManualReset, ApplyUpdateCommand.SuccessEventName(_suffix));

    private int Run(params string[] extra)
    {
        var args = new List<string> { "--settings-dir", _dir, "--no-activate" };
        args.AddRange(extra);
        return AppBootstrap.Run(args.ToArray(), new BootstrapOverrides
        {
            InstanceSuffix = _suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => _window,
            DeviceRuntimeFactory = _ => new FakeDevice(),
        });
    }

    private sealed class FakeTray : ITrayHost
    {
        public void Start() { }
        public void Remove() { }
    }

    private sealed class FakeWindow : IMainWindowHost
    {
        public int ShowCount;
        public Action? OnShow;
        public void Show()
        {
            Interlocked.Increment(ref ShowCount);
            OnShow?.Invoke();
        }
        public void Hide() { }
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }
}
