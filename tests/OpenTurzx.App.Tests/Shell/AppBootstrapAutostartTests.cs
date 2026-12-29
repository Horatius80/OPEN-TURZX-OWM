// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 sec 3.2 / AS1: startup reconcile of the autostart task through a fake ITaskSchedulerService. Never touches real schtasks.
[Collection("AppBootstrapStatics")]
public sealed class AppBootstrapAutostartTests : IDisposable
{
    private const string FakeExe = @"C:\OpenTURZX-test\OpenTURZX.App.exe";
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var suffix in _suffixes)
        {
            // Best effort: the pipe is absent when the run never started.
            using var client = new SingleInstance(@"Local\OpenTURZX.SingleInstance" + suffix, SingleInstance.BuildPipeName() + suffix);
            client.Send("EXIT");
        }
        foreach (var dir in _dirs)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void AutostartOn_TaskMissing_CreatesExactlyOnce_AfterSettingsLoad()
    {
        var dir = NewSettingsDir();
        WriteSettings(dir, autostart: true);
        var sched = new FakeScheduler(Path.Combine(dir, "settings.json"));

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, Make(NewSuffix(), sched, null));

        Assert.Equal(0, code);
        Assert.Equal(1, sched.CreateCalls);
        Assert.Equal(0, sched.DeleteCalls);
        Assert.True(sched.SettingsExistedAtCreate, "autostart task was created before settings were loaded");
        Assert.Single(sched.Created);
        Assert.Contains(FakeExe, sched.Created[0]);
        Assert.Contains("--autostart", sched.Created[0]);
    }

    [Fact]
    public void AutostartOff_TaskExists_DeletesIt()
    {
        var dir = NewSettingsDir();
        WriteSettings(dir, autostart: false);
        var sched = new FakeScheduler(Path.Combine(dir, "settings.json")) { Stored = "<Task version=\"1.2\"/>" };

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, Make(NewSuffix(), sched, null));

        Assert.Equal(0, code);
        Assert.Equal(1, sched.DeleteCalls);
        Assert.Equal(0, sched.CreateCalls);
    }

    // T943 / A-095: first run (empty settings dir) turns autostart on like the original.
    [Fact]
    public void Autostart_FirstRun_EmptyDir_CreatesTaskAndWritesSettings()
    {
        var dir = NewSettingsDir(); // no settings.json: first run
        var sched = new FakeScheduler(Path.Combine(dir, "settings.json"));

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, Make(NewSuffix(), sched, null));

        Assert.Equal(0, code);
        Assert.Equal(1, sched.CreateCalls);
        Assert.Equal(0, sched.DeleteCalls);
        Assert.Single(sched.Created);
        Assert.Contains(FakeExe, sched.Created[0]);
        Assert.Contains("--autostart", sched.Created[0]);
        var json = File.ReadAllText(Path.Combine(dir, "settings.json"));
        Assert.Contains("\"autostart\": true", json);
    }

    // T943 / A-095: existing settings without the key keep today's behaviour - nothing registered, nothing written.
    [Fact]
    public void Autostart_ExistingWithoutKey_KeepsOff_NoRegistration()
    {
        var dir = NewSettingsDir();
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "settings.json");
        File.WriteAllText(file, """{"schemaVersion":2,"shell":{"msgOnBoot":true}}""");
        var before = File.ReadAllText(file);
        var sched = new FakeScheduler(file);

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, Make(NewSuffix(), sched, null));

        Assert.Equal(0, code);
        Assert.Equal(0, sched.CreateCalls);
        Assert.Equal(0, sched.DeleteCalls);
        Assert.Equal(before, File.ReadAllText(file));
    }

    // T943 / A-095 edge 5: test mode (suffix, no injected scheduler) never registers anything.
    [Fact]
    public void Autostart_SuffixNoScheduler_RegistersNothing()
    {
        var dir = NewSettingsDir(); // first run, but test mode must not touch the scheduler
        var o = Make(NewSuffix(), null!, null);

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, o);

        Assert.Equal(0, code);
        Assert.DoesNotContain("\"autostart\": true", File.ReadAllText(Path.Combine(dir, "settings.json")));
    }

    // T943 / A-095 edge 9: corrupt settings.json -> FirstRun false, no first-run write.
    [Fact]
    public void Autostart_CorruptSettings_NoFirstRunWrite()
    {
        var dir = NewSettingsDir();
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "settings.json");
        File.WriteAllText(file, "{ not json");

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, Make(NewSuffix(), null!, null));

        Assert.Equal(0, code);
        var json = File.ReadAllText(file);
        Assert.DoesNotContain("\"autostart\": true", json);
    }

    [Fact]
    public void Version_MakesNoSchedulerCalls()
    {
        var sched = new FakeScheduler(Path.Combine(NewSettingsDir(), "settings.json"));
        using var stdout = new StringWriter();

        int code = AppBootstrap.Run(new[] { "--version" }, Make(NewSuffix(), sched, stdout));

        Assert.Equal(0, code);
        Assert.Contains(typeof(AppBootstrap).Assembly.GetName().Version!.ToString(), stdout.ToString());
        Assert.Equal(0, sched.QueryCalls);
        Assert.Equal(0, sched.CreateCalls);
        Assert.Equal(0, sched.DeleteCalls);
    }

    private sealed class FakeScheduler : ITaskSchedulerService
    {
        private readonly string _settingsFile;
        public string? Stored;
        public int QueryCalls;
        public int CreateCalls;
        public int DeleteCalls;
        public bool SettingsExistedAtCreate;
        public List<string> Created { get; } = new();

        public FakeScheduler(string settingsFile) => _settingsFile = settingsFile;

        public void Create(string xml)
        {
            CreateCalls++;
            SettingsExistedAtCreate = File.Exists(_settingsFile);
            Created.Add(xml);
            Stored = xml;
        }

        public void Delete()
        {
            DeleteCalls++;
            Stored = null;
        }

        public string? QueryXml()
        {
            QueryCalls++;
            return Stored;
        }
    }

    private sealed class NoopTray : ITrayHost
    {
        public void Start() { }
        public void Remove() { }
    }

    private sealed class NoopWindow : IMainWindowHost
    {
        public void Show() { }
        public void Hide() { }
    }

    private sealed class NoopDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }

    private static BootstrapOverrides Make(string suffix, ITaskSchedulerService sched, TextWriter? stdout) => new()
    {
        Stdout = stdout,
        InstanceSuffix = suffix,
        TrayFactory = _ => new NoopTray(),
        WindowHostFactory = _ => new NoopWindow(),
        DeviceRuntimeFactory = _ => new NoopDevice(),
        AutostartScheduler = sched,
        AutostartExePath = FakeExe,
    };

    private static void WriteSettings(string dir, bool autostart)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"),
            JsonSerializer.Serialize(new { schemaVersion = 1, shell = new { autostart } }));
    }

    private string NewSuffix()
    {
        var s = "." + Guid.NewGuid().ToString("N");
        _suffixes.Add(s);
        return s;
    }

    private string NewSettingsDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "ot-s08-as-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(d);
        return d;
    }
}
