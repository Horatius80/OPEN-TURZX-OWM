// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Service;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Fakes only: no file, pipe, process or installed service is touched.
public sealed class ServiceRenewalTests
{
    private const string App = @"C:\App\OpenTURZX.exe";
    private const string Bundled = @"C:\App\OpenTURZX.BootService.exe";
    private const string Installed = @"C:\Fake\Installed\OpenTURZX.BootService.exe";
    private const string Old = "0.1.3.1";
    private const string New = "0.2.0.0";
    private static readonly string[] Renewed = { Bundled + "|--install", "reclaim" };

    private readonly List<string> _calls = new();
    private readonly HashSet<string> _files = new() { Bundled, Installed };
    private readonly Dictionary<string, string> _hashes = new() { [Bundled] = "AB", [Installed] = "CD" };
    private readonly Dictionary<string, string?> _versions = new() { [Bundled] = New, [Installed] = Old };
    private Func<bool> _install = () => true;

    private ServiceRenewal Fake() => new(
        Installed,
        _files.Contains,
        path => _hashes[path],
        path => _versions[path] is { } v ? Version.Parse(v) : null,
        (exe, args) =>
        {
            _calls.Add(exe + "|" + args);
            return _install();
        },
        () => _calls.Add("reclaim"));

    private bool Sync(bool pipeOk) => BootServiceClient.SyncAutostart(
        true, App, rotation: 90, brightness: 3, language: "cs", use12Hour: true,
        send: _ => pipeOk ? new BootServiceResponse(true) : null,
        renewal: Fake());

    [Theory]
    [InlineData(New, Old)]
    [InlineData(Old, Old)]
    [InlineData(null, Old)]
    [InlineData(New, null)]
    [InlineData(null, null)]
    public void AfterUpdate_DifferentProgram_InstallsOnceThenReclaims(string? bundled, string? installed)
    {
        _versions[Bundled] = bundled;
        _versions[Installed] = installed;

        BootServiceClient.RenewAfterUpdate(App, Fake());

        Assert.Equal(Renewed, _calls);
    }

    [Fact]
    public void AfterUpdate_FailedInstall_StillReclaimsOnce()
    {
        _install = () => false;

        BootServiceClient.RenewAfterUpdate(App, Fake());

        Assert.Equal(Renewed, _calls);
    }

    [Theory]
    [InlineData("AB")]
    [InlineData("ab")]
    public void AfterUpdate_SameProgram_DoesNothing(string installedHash)
    {
        _hashes[Installed] = installedHash;

        BootServiceClient.RenewAfterUpdate(App, Fake());

        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData(Installed)]
    [InlineData(Bundled)]
    public void AfterUpdate_MissingProgram_DoesNothing(string missing)
    {
        _files.Remove(missing);

        BootServiceClient.RenewAfterUpdate(App, Fake());

        Assert.Empty(_calls);
    }

    [Fact]
    public void AfterUpdate_UnknownAppPath_DoesNothing()
    {
        BootServiceClient.RenewAfterUpdate("", Fake());

        Assert.Empty(_calls);
    }

    [Fact]
    public void AfterUpdate_OlderBundledProgram_DoesNothing()
    {
        _versions[Bundled] = Old;
        _versions[Installed] = New;

        BootServiceClient.RenewAfterUpdate(App, Fake());

        Assert.Empty(_calls);
    }

    [Fact]
    public void Autostart_RunningOlderService_IsRenewed()
    {
        Assert.True(Sync(pipeOk: true));

        Assert.Equal(Renewed, _calls);
    }

    [Theory]
    [InlineData(Old, Old)]
    [InlineData(Old, New)]
    [InlineData(null, Old)]
    [InlineData(New, null)]
    public void Autostart_RunningServiceThatIsNotOlder_IsKept(string? bundled, string? installed)
    {
        _versions[Bundled] = bundled;
        _versions[Installed] = installed;

        Assert.True(Sync(pipeOk: true));

        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData(Installed)]
    [InlineData(Bundled)]
    public void Autostart_RunningService_MissingProgram_IsKept(string missing)
    {
        _files.Remove(missing);

        Assert.True(Sync(pipeOk: true));

        Assert.Empty(_calls);
    }

    [Fact]
    public void Autostart_FailedRenewal_StillReportsSuccess()
    {
        _install = () => false;

        Assert.True(Sync(pipeOk: true));

        Assert.Equal(Renewed, _calls);
    }

    [Fact]
    public void Autostart_ThrowingRenewal_StillReportsSuccess()
    {
        _install = () => throw new InvalidOperationException("install failed");

        Assert.True(Sync(pipeOk: true));

        Assert.Equal(Renewed.Take(1), _calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Autostart_WithoutARunningService_InstallsWithAllSettings(bool installOk)
    {
        _install = () => installOk;

        Assert.Equal(installOk, Sync(pipeOk: false));

        Assert.Equal(2, _calls.Count);
        Assert.StartsWith(Bundled + "|--install --user-sid \"S-1-", _calls[0]);
        Assert.EndsWith($"\" --app-path \"{App}\" --rotation 90 --brightness 3 --lang \"cs\" --12h 1", _calls[0]);
        Assert.Equal("reclaim", _calls[1]);
    }
}

// A start after an update renews the service in the background, and only after the start was reported.
[Collection("AppBootstrapStatics")]
public sealed class ServiceRenewalStartTests : IDisposable
{
    private const string Version = "1.2.3.4";
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly string _suffix = "." + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-renewal-" + Guid.NewGuid().ToString("N"));
    private readonly FakeWindow _window = new();
    private readonly EventWaitHandle _success;
    private readonly ManualResetEventSlim _called = new();
    private int _calls;

    public ServiceRenewalStartTests() =>
        _success = new EventWaitHandle(false, EventResetMode.ManualReset, ApplyUpdateCommand.SuccessEventName(_suffix));

    public void Dispose()
    {
        // Best effort: the pipe is absent when the run never started, and Send then returns exit code 3.
        using (var client = new SingleInstance(SingleInstance.DefaultMutexName + _suffix, SingleInstance.BuildPipeName() + _suffix))
            client.Send("EXIT");
        _success.Dispose();
        // Async exit may still hold settings.json for a moment; temp folder cleanup is best effort.
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        catch (IOException) { }
    }

    [Fact]
    public void UpdatedStart_RenewsOnce_AfterTheSuccessReport()
    {
        bool reportedBefore = false;

        int code = Run(() => reportedBefore = _success.WaitOne(0), "--updated", Version);

        Assert.Equal(0, code);
        Assert.True(_called.Wait(Limit));
        Assert.True(reportedBefore);
        Assert.Equal(1, Volatile.Read(ref _calls));
    }

    [Fact]
    public async Task UpdatedStart_DoesNotWaitForABlockedRenewal()
    {
        using var release = new ManualResetEventSlim();
        using var finished = new ManualResetEventSlim();
        try
        {
            // The start runs on its own task, so a start that does wait fails here instead of hanging the test run.
            var start = Task.Run(() => Run(() =>
            {
                _called.Set();
                release.Wait(Limit * 3);
                finished.Set();
            }, "--updated", Version));

            Assert.True(_called.Wait(Limit));
            Assert.Equal(0, await start.WaitAsync(Limit));
            Assert.False(finished.IsSet);
            Assert.True(_success.WaitOne(0));
        }
        finally
        {
            release.Set();
            if (_called.IsSet) finished.Wait(Limit);
        }
    }

    [Fact]
    public void UpdatedStart_SurvivesAThrowingRenewal()
    {
        int code = Run(() => throw new InvalidOperationException("renewal failed"), "--updated", Version);

        Assert.Equal(0, code);
        Assert.True(_called.Wait(Limit));
        Assert.True(_success.WaitOne(0));
    }

    [Theory]
    [InlineData]
    [InlineData("--update-failed")]
    public void OtherStarts_DoNotRenew(params string[] extra)
    {
        int code = Run(() => { }, extra);

        Assert.Equal(0, code);
        Assert.False(_called.Wait(300));
    }

    [Fact]
    public void UpdatedStart_WhenTheWindowFails_DoesNotRenew()
    {
        _window.OnShow = () => throw new InvalidOperationException("window failed");

        Assert.Throws<InvalidOperationException>(() => Run(() => { }, "--updated", Version));

        Assert.False(_called.Wait(300));
    }

    private int Run(Action renew, params string[] extra)
    {
        var args = new List<string> { "--settings-dir", _dir, "--no-activate" };
        args.AddRange(extra);
        return AppBootstrap.Run(args.ToArray(), new BootstrapOverrides
        {
            InstanceSuffix = _suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => _window,
            DeviceRuntimeFactory = _ => new FakeDevice(),
            RenewService = () =>
            {
                Interlocked.Increment(ref _calls);
                try { renew(); }
                finally { _called.Set(); }
            },
        });
    }

    private sealed class FakeTray : ITrayHost
    {
        public void Start() { }
        public void Remove() { }
    }

    private sealed class FakeWindow : IMainWindowHost
    {
        public Action? OnShow;
        public void Show() => OnShow?.Invoke();
        public void Hide() { }
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }
}
