// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 PM1 / sec 2.1 / 2.3 / 2.4 / 2.5 in-process bootstrap tests. Headless: fake tray, window and device runtime; no UI.
[Collection("AppBootstrapStatics")]
public sealed class AppBootstrapTests : IDisposable
{
    private static readonly TimeSpan PollLimit = TimeSpan.FromSeconds(5);
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var suffix in _suffixes)
        {
            // Best effort: the pipe is absent when the run never started, and Send then returns exit code 3.
            using var client = new SingleInstance(MutexName(suffix), PipeName(suffix));
            client.Send("EXIT");
        }
        foreach (var dir in _dirs)
        {
            // Async exit may still hold settings.json for a moment; temp folder cleanup is best effort.
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void Version_WritesVersionLine_ReturnsZero_AndStartsNothing()
    {
        var p = new Probe();
        using var stdout = new StringWriter();

        int code = AppBootstrap.Run(new[] { "--version" }, Make(p, NewSuffix(), stdout));

        var expected = typeof(AppBootstrap).Assembly.GetName().Version!.ToString();
        var text = stdout.ToString().Trim();
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(0, code);
        Assert.Single(lines);
        Assert.Contains(expected, text);
        Assert.Equal(0, p.TrayFactoryCalls);
        Assert.Equal(0, p.WindowFactoryCalls);
        Assert.Equal(0, p.DeviceFactoryCalls);
    }

    [Fact]
    public void Version_DoesNotHoldInstance_NextOwnerRunStartsNormally()
    {
        var suffix = NewSuffix();
        using (var versionOut = new StringWriter())
        {
            Assert.Equal(0, AppBootstrap.Run(new[] { "--version" }, Make(new Probe(), suffix, versionOut)));
        }

        var owner = new Probe();
        int code = AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(owner, suffix, null));

        Assert.Equal(0, code);
        Assert.Equal(1, owner.TrayFactoryCalls);
        Assert.Equal(1, owner.Tray.StartCount);
    }

    [Fact]
    public void NormalRun_CreatesSettingsDir_ReadableSettingsJson_TrayAndShowsWindow()
    {
        var p = new Probe();
        var dir = NewSettingsDir();
        var suffix = NewSuffix();

        int code = AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, Make(p, suffix, null));

        Assert.Equal(0, code);
        Assert.Equal(0, p.Window.ShowCount); // S32: start in tray, window stays hidden
        ShowFromTray(suffix);
        Assert.True(Directory.Exists(dir), "settings dir was not created");
        var settingsPath = Path.Combine(dir, "settings.json");
        Assert.True(File.Exists(settingsPath), "settings.json missing after start");
        using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        Assert.True(doc.RootElement.TryGetProperty("schemaVersion", out _), "schemaVersion missing at root");
        Assert.Equal(1, p.Tray.StartCount);
        Assert.Equal(1, p.Device.DiscoveryCount);
        Assert.Equal(1, p.Window.ShowCount);
        Assert.NotNull(p.WindowArgs);
        Assert.True(p.WindowArgs!.NoActivate, "--no-activate was not passed to the window host factory");
    }

    [Fact]
    public void Autostart_StartsTrayAndDevices_DoesNotShowWindow()
    {
        var p = new Probe();

        int code = AppBootstrap.Run(
            new[] { "--settings-dir", NewSettingsDir(), "--no-activate", "--autostart" },
            Make(p, NewSuffix(), null));

        Assert.Equal(0, code);
        Assert.Equal(1, p.Tray.StartCount);
        Assert.Equal(1, p.Device.DiscoveryCount);
        Assert.Equal(0, p.Window.ShowCount);
    }

    [Fact]
    public void SecondRun_SameSuffix_SendsShowToFirst_ReturnsZero_AndCreatesNothing()
    {
        var suffix = NewSuffix();
        var first = new Probe();
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(first, suffix, null)));
        ShowFromTray(suffix);
        Assert.Equal(1, first.Window.ShowCount);

        var second = new Probe();
        int code = AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(second, suffix, null));

        Assert.Equal(0, code);
        Assert.Equal(2, first.Window.ShowCount);
        Assert.Equal(0, second.TrayFactoryCalls);
        Assert.Equal(0, second.WindowFactoryCalls);
        Assert.Equal(0, second.DeviceFactoryCalls);
    }

    [Fact]
    public void DifferentSuffixes_DoNotInterfere()
    {
        var sa = NewSuffix();
        var sb = NewSuffix();
        var a = new Probe();
        var b = new Probe();
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(a, sa, null)));
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(b, sb, null)));
        Assert.Equal(1, a.Tray.StartCount);
        Assert.Equal(1, b.Tray.StartCount);
        ShowFromTray(sa);
        ShowFromTray(sb);
        Assert.Equal(1, a.Window.ShowCount);
        Assert.Equal(1, b.Window.ShowCount);

        // A second launch on suffix B must reach B only.
        var third = new Probe();
        int code = AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(third, sb, null));

        Assert.Equal(0, code);
        Assert.Equal(2, b.Window.ShowCount);
        Assert.Equal(1, a.Window.ShowCount);
        Assert.Equal(0, third.TrayFactoryCalls);
    }

    [Fact]
    public void ExitOverPipe_RemovesTrayAndReleasesDevices_OfFirstRun()
    {
        var suffix = NewSuffix();
        var p = new Probe();
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, Make(p, suffix, null)));
        Assert.Equal(1, p.Tray.StartCount);

        using var client = new SingleInstance(MutexName(suffix), PipeName(suffix));
        var reply = client.Send("EXIT");

        Assert.Equal(0, reply.ExitCode);
        Assert.Equal("OK", reply.Reply);
        Assert.True(WaitUntil(() => p.Tray.RemoveCount == 1, PollLimit), "tray was not removed after EXIT");
        Assert.Equal(1, p.Device.ReleaseCount);
    }

    private sealed class FakeTray : ITrayHost
    {
        public int StartCount;
        public int RemoveCount;
        public void Start() => Interlocked.Increment(ref StartCount);
        public void Remove() => Interlocked.Increment(ref RemoveCount);
    }

    private sealed class FakeWindow : IMainWindowHost
    {
        public int ShowCount;
        public int HideCount;
        public void Show() => Interlocked.Increment(ref ShowCount);
        public void Hide() => Interlocked.Increment(ref HideCount);
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public int DiscoveryCount;
        public int ReleaseCount;
        public void StartDiscovery() => Interlocked.Increment(ref DiscoveryCount);
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct)
        {
            Interlocked.Increment(ref ReleaseCount);
            return Task.CompletedTask;
        }
    }

    private sealed class Probe
    {
        public FakeTray Tray { get; } = new();
        public FakeWindow Window { get; } = new();
        public FakeDevice Device { get; } = new();
        public int TrayFactoryCalls;
        public int WindowFactoryCalls;
        public int DeviceFactoryCalls;
        public LaunchArgs? WindowArgs;
    }

    private static BootstrapOverrides Make(Probe p, string? suffix, TextWriter? stdout) => new()
    {
        Stdout = stdout,
        InstanceSuffix = suffix,
        TrayFactory = _ => { Interlocked.Increment(ref p.TrayFactoryCalls); return p.Tray; },
        WindowHostFactory = a => { Interlocked.Increment(ref p.WindowFactoryCalls); p.WindowArgs = a; return p.Window; },
        DeviceRuntimeFactory = _ => { Interlocked.Increment(ref p.DeviceFactoryCalls); return p.Device; },
    };

    private string NewSuffix()
    {
        var s = "." + Guid.NewGuid().ToString("N");
        _suffixes.Add(s);
        return s;
    }

    private string NewSettingsDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "ot-s08-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(d);
        return d;
    }

    // S32: start is tray-only; a user tray click reaches the owner over the control pipe as SHOW.
    private static void ShowFromTray(string suffix)
    {
        using var client = new SingleInstance(MutexName(suffix), PipeName(suffix));
        var reply = client.Send("SHOW");
        Assert.Equal(0, reply.ExitCode);
        Assert.Equal("OK", reply.Reply);
    }

    private static string MutexName(string suffix) => @"Local\OpenTURZX.SingleInstance" + suffix;

    private static string PipeName(string suffix) => SingleInstance.BuildPipeName() + suffix;

    private static bool WaitUntil(Func<bool> condition, TimeSpan limit)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > limit) return false;
            Thread.Sleep(20);
        }
        return true;
    }
}
