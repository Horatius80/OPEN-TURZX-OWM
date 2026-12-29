// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T14d1 wiring. RED = runtime lookup of new seams (no compile coupling). Fakes only; no real process, no real window.
// Seams asserted by name: BootstrapOverrides.ProcessLauncher, AppBootstrap.Lifecycle (internal static, like ShowMainWindow),
// AppBootstrap+LifecycleRestarter(Func<AppLifecycle>) : IAppRestarter, IMainWindowHost.ShowSettings().
[Collection("AppBootstrapStatics")]
public sealed class T14dWiringTests : IDisposable
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var s in _suffixes)
        {
            using var c = new SingleInstance(@"Local\OpenTURZX.SingleInstance" + s, SingleInstance.BuildPipeName() + s);
            c.Send("EXIT");
        }
        foreach (var d in _dirs)
            try { if (Directory.Exists(d)) Directory.Delete(d, true); } catch (IOException) { }
    }

    private sealed class FakeLauncher : IProcessLauncher
    {
        public List<string> Args { get; } = new();
        public bool Throw;
        public void StartSelf(string args) { Args.Add(args); if (Throw) throw new InvalidOperationException("start failed"); }
    }

    private sealed class FakeTray : ITrayHost { public void Start() { } public void Remove() { } }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }

    // Records every IMainWindowHost call by name (default interface members included).
    public class WindowProxy : DispatchProxy
    {
        public List<string> Calls { get; } = new();
        protected override object? Invoke(MethodInfo? m, object?[]? args) { lock (Calls) Calls.Add(m!.Name); return null; }
        public int Count(string name) { lock (Calls) return Calls.Count(c => c == name); }
    }

    private static WindowProxy NewWindow(out IMainWindowHost host)
    {
        var p = DispatchProxy.Create<IMainWindowHost, WindowProxy>();
        host = p;
        return (WindowProxy)(object)p;
    }

    private string NewSuffix() { var s = "." + Guid.NewGuid().ToString("N"); _suffixes.Add(s); return s; }
    private string NewDir() { var d = Path.Combine(Path.GetTempPath(), "ot-t14d-" + Guid.NewGuid().ToString("N")); _dirs.Add(d); return d; }

    private static BootstrapOverrides Make(string suffix, IMainWindowHost window, IProcessLauncher? launcher)
    {
        var o = new BootstrapOverrides
        {
            InstanceSuffix = suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => window,
            DeviceRuntimeFactory = _ => new FakeDevice(),
        };
        if (launcher is not null)
        {
            var prop = typeof(BootstrapOverrides).GetProperty("ProcessLauncher", All)
                ?? throw new Xunit.Sdk.XunitException("seam missing: BootstrapOverrides.ProcessLauncher (IProcessLauncher?, init)");
            prop.SetValue(o, launcher);
        }
        return o;
    }

    private static AppLifecycle CurrentLifecycle()
    {
        var p = typeof(AppBootstrap).GetProperty("Lifecycle", All)
            ?? throw new Xunit.Sdk.XunitException("seam missing: internal static AppLifecycle? AppBootstrap.Lifecycle (set by Run)");
        return (AppLifecycle?)p.GetValue(null) ?? throw new Xunit.Sdk.XunitException("AppBootstrap.Lifecycle is null after Run");
    }

    private static void RequireLauncherSeam() => Assert.True(
        typeof(BootstrapOverrides).GetProperty("ProcessLauncher", All) is not null,
        "seam missing: BootstrapOverrides.ProcessLauncher");

    [Fact]
    public void Seams_Exist()
    {
        Assert.NotNull(typeof(BootstrapOverrides).GetProperty("ProcessLauncher", All));
        Assert.NotNull(typeof(AppBootstrap).GetProperty("Lifecycle", All));
        Assert.NotNull(typeof(AppBootstrap).GetNestedType("LifecycleRestarter", All));
        Assert.True(typeof(IMainWindowHost).GetMethod("ShowSettings") is not null, "seam missing: IMainWindowHost.ShowSettings() default no-op");
    }

    [Fact]
    public async Task Bootstrap_PassesLauncher_RestartAsync_StartsFakeWithRestartArg()
    {
        RequireLauncherSeam();
        var fake = new FakeLauncher();
        var suffix = NewSuffix();
        NewWindow(out var host);

        int code = AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, Make(suffix, host, fake));
        Assert.Equal(0, code);
        bool ok = await CurrentLifecycle().RestartAsync();

        Assert.True(ok);
        Assert.Single(fake.Args);
        Assert.Equal("--restart", fake.Args[0]);
    }

    [Fact]
    public async Task Bootstrap_TestSuffix_NoOverride_NoLauncher_RestartReturnsFalse()
    {
        var suffix = NewSuffix();
        NewWindow(out var host);

        int code = AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, Make(suffix, host, null));
        Assert.Equal(0, code);
        bool ok = await CurrentLifecycle().RestartAsync();

        Assert.False(ok); // test suffix: never a real SelfLauncher
    }

    [Fact]
    public async Task Bootstrap_LauncherThrows_RestartReturnsFalse()
    {
        RequireLauncherSeam();
        var fake = new FakeLauncher { Throw = true };
        NewWindow(out var host);

        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, Make(NewSuffix(), host, fake)));
        bool ok = await CurrentLifecycle().RestartAsync();

        Assert.False(ok);
        Assert.Single(fake.Args);
    }

    private static object NewRestarter(AppLifecycle lc)
    {
        var t = typeof(AppBootstrap).GetNestedType("LifecycleRestarter", All)
            ?? throw new Xunit.Sdk.XunitException("seam missing: private nested AppBootstrap.LifecycleRestarter : IAppRestarter(Func<AppLifecycle>)");
        Func<AppLifecycle> f = () => lc;
        return Activator.CreateInstance(t, All, null, new object[] { f }, null)!;
    }

    private async Task<(AppLifecycle lc, FakeLauncher l)> RunWith(bool launcherThrows, bool withLauncher)
    {
        var fake = new FakeLauncher { Throw = launcherThrows };
        NewWindow(out var host);
        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, Make(NewSuffix(), host, withLauncher ? fake : null)));
        await Task.CompletedTask;
        return (CurrentLifecycle(), fake);
    }

    [Fact]
    public async Task LifecycleRestarter_StartFails_Throws_SoVmShowsSetErrorRestart()
    {
        var (lc, fake) = await RunWith(launcherThrows: true, withLauncher: true);
        var restarter = (OpenTurzx.App.ViewModels.IAppRestarter)NewRestarter(lc);

        await Assert.ThrowsAnyAsync<Exception>(() => restarter.RestartAsync()); // VM catch maps throw -> set.error.restart
        Assert.Single(fake.Args);
    }

    [Fact]
    public async Task LifecycleRestarter_NoLauncher_Throws()
    {
        var (lc, _) = await RunWith(launcherThrows: false, withLauncher: false);
        var restarter = (OpenTurzx.App.ViewModels.IAppRestarter)NewRestarter(lc);

        await Assert.ThrowsAnyAsync<Exception>(() => restarter.RestartAsync());
    }

    [Fact]
    public async Task LifecycleRestarter_Success_CompletesAndStartsOnce()
    {
        RequireLauncherSeam();
        var (lc, fake) = await RunWith(launcherThrows: false, withLauncher: true);
        var restarter = (OpenTurzx.App.ViewModels.IAppRestarter)NewRestarter(lc);

        await restarter.RestartAsync();

        Assert.Single(fake.Args);
        Assert.Equal("--restart", fake.Args[0]);
    }

    private static async Task<bool> PollAsync(Func<bool> cond)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < end) { if (cond()) return true; await Task.Delay(25); }
        return cond();
    }

    [Fact]
    public async Task RestartStart_ShowsSettingsPage_Once()
    {
        var w = NewWindow(out var host);
        Assert.NotNull(typeof(IMainWindowHost).GetMethod("ShowSettings"));

        int code = AppBootstrap.Run(new[] { "--restart", "--settings-dir", NewDir(), "--no-activate" }, Make(NewSuffix(), host, null));

        Assert.Equal(0, code);
        Assert.True(await PollAsync(() => w.Count("ShowSettings") == 1), "window host did not get ShowSettings after --restart");
        Assert.Equal(1, w.Count("ShowSettings"));
    }

    [Fact]
    public void NormalStart_DoesNotShowSettingsPage()
    {
        var w = NewWindow(out var host);
        Assert.NotNull(typeof(IMainWindowHost).GetMethod("ShowSettings"));

        int code = AppBootstrap.Run(new[] { "--settings-dir", NewDir(), "--no-activate" }, Make(NewSuffix(), host, null));

        Assert.Equal(0, code);
        Assert.Equal(0, w.Count("ShowSettings"));
    }

    // Manifest EDGE: child TryAcquire(10s) timeout -> behaves as 2nd instance. Hardcoded 10 s wait, no seam: this test takes ~10 s.
    [Fact]
    public async Task RestartStart_WithoutGate_DoesNotShowWindowOrSettings()
    {
        var w = NewWindow(out var host);
        var suffix = NewSuffix();
        using var holder = new SingleInstance(@"Local\OpenTURZX.SingleInstance" + suffix, SingleInstance.BuildPipeName() + suffix);
        Assert.True(holder.TryAcquire());
        holder.RunServer(_ => "OK");

        // Mutex is thread-affine: run the child on another thread so it cannot re-enter the holder's mutex.
        int code = await Task.Run(() => AppBootstrap.Run(new[] { "--restart", "--settings-dir", NewDir(), "--no-activate" }, Make(suffix, host, null)));

        Assert.Equal(0, code);
        Assert.Equal(0, w.Count("ShowSettings"));
        Assert.Equal(0, w.Count("Show"));
    }

    // T14d1b RED: restarter pass-through + MainWindowHost.ShowSettings (runtime lookup, fakes only, no window/process).
    private sealed class FakeRestarter : OpenTurzx.App.ViewModels.IAppRestarter
    {
        public Task RestartAsync() => Task.CompletedTask;
    }

    private static object ComposeWith(string dir, object? restarter)
    {
        var m = typeof(MainWindowHost).GetMethod("Compose", All) ?? throw new Xunit.Sdk.XunitException("MainWindowHost.Compose missing");
        var ps = m.GetParameters();
        var args = new object?[ps.Length];
        for (int i = 0; i < ps.Length; i++)
        {
            args[i] = ps[i].Name switch
            {
                "settingsDir" => dir,
                "language" => "en",
                "noActivate" => true,
                "useRealLibrary" => false,
                "restarter" => restarter,
                _ => ps[i].HasDefaultValue ? ps[i].DefaultValue : null,
            };
        }
        return m.Invoke(null, args)!;
    }

    private static object? RestarterField(object host)
        => typeof(MainWindowHost).GetField("_restarter", All)?.GetValue(host);

    [Fact]
    public void MainWindowHost_DeclaresShowSettings_NotJustInterfaceDefault()
    {
        var m = typeof(MainWindowHost).GetMethod("ShowSettings", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.NotNull(m);
    }

    [Fact]
    public void MainWindowHost_ShowSettings_WithoutWindow_DoesNotThrow()
    {
        var host = new MainWindowHost(NewDir(), "en", true);
        var m = typeof(MainWindowHost).GetMethod("ShowSettings", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.NotNull(m);
        var ex = Record.Exception(() => m!.Invoke(host, null));
        Assert.Null(ex);
    }

    [Fact]
    public void Compose_HasRestarterParameter_OfTypeIAppRestarter()
    {
        var m = typeof(MainWindowHost).GetMethod("Compose", All);
        Assert.NotNull(m);
        var p = m!.GetParameters().FirstOrDefault(x => x.Name == "restarter");
        Assert.NotNull(p);
        Assert.Equal(typeof(OpenTurzx.App.ViewModels.IAppRestarter), p!.ParameterType);
        Assert.Equal("restarter", m.GetParameters().Last().Name);
    }

    [Fact]
    public void Compose_WithRestarter_StoresItInField()
    {
        var fake = new FakeRestarter();
        var host = ComposeWith(NewDir(), fake);
        var f = typeof(MainWindowHost).GetField("_restarter", All);
        Assert.NotNull(f);
        Assert.Same(fake, f!.GetValue(host));
    }

    [Fact]
    public void Compose_WithoutRestarter_FieldIsNull()
    {
        var host = ComposeWith(NewDir(), null);
        var f = typeof(MainWindowHost).GetField("_restarter", All);
        Assert.NotNull(f);
        Assert.Null(f!.GetValue(host));
    }
}
