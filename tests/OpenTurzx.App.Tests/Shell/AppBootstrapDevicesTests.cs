// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 2.3 startup order (tray start -> device discovery) with an injected device runtime. Headless; no hardware.
[Collection("AppBootstrapStatics")]
public sealed class AppBootstrapDevicesTests : IDisposable
{
    private readonly List<string> _suffixes = new();
    private readonly List<string> _dirs = new();

    public void Dispose()
    {
        foreach (var suffix in _suffixes)
        {
            // Best effort: the pipe is absent when the run never started.
            using var client = new SingleInstance(SingleInstance.DefaultMutexName + suffix, SingleInstance.BuildPipeName() + suffix);
            client.Send("EXIT");
        }
        foreach (var dir in _dirs)
        {
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void DeviceDiscovery_StartsOnce_AfterTrayStart_WhenRuntimeOverrideInjected()
    {
        var order = new List<string>();
        var o = new BootstrapOverrides
        {
            InstanceSuffix = NewSuffix(),
            TrayFactory = _ => new OrderTray(order),
            WindowHostFactory = _ => new NoopWindow(),
            DeviceRuntimeFactory = _ => new OrderDevice(order),
        };

        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, o));

        Assert.Equal(new[] { "tray.start", "discovery" }, order);
    }

    // S01 0 test-mode guard: a non-empty instance suffix (test mode) must compose NullDeviceRuntime, never the real one.
    [Fact]
    public void TestMode_ComposesNullDeviceRuntime_WhenNoDeviceRuntimeFactoryOverride()
    {
        IDeviceRuntime? created = null;
        var o = new BootstrapOverrides
        {
            InstanceSuffix = NewSuffix(),
            TrayFactory = _ => new OrderTray(new List<string>()),
            WindowHostFactory = _ => new NoopWindow(),
            OnDeviceRuntimeCreated = rt => created = rt,
        };

        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", NewSettingsDir(), "--no-activate" }, o));

        Assert.NotNull(created);
        Assert.IsType<NullDeviceRuntime>(created);
    }

    private string NewSuffix()
    {
        var s = "." + Guid.NewGuid().ToString("N");
        _suffixes.Add(s);
        return s;
    }

    private string NewSettingsDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "ot-s01-" + Guid.NewGuid().ToString("N"));
        _dirs.Add(d);
        return d;
    }

    private sealed class OrderTray : ITrayHost
    {
        private readonly List<string> _order;
        public OrderTray(List<string> order) => _order = order;
        public void Start() => _order.Add("tray.start");
        public void Remove() { }
    }

    // S08 2.3 / audit cause 5: the resolved --settings-dir must reach the production composer (no real devices: test-mode suffix).
    [Fact]
    public void Run_PassesResolvedSettingsDir_ToDeviceComposer()
    {
        string dir = NewSettingsDir();
        string? composedDir = null;
        var o = new BootstrapOverrides
        {
            InstanceSuffix = NewSuffix(),
            TrayFactory = _ => new OrderTray(new List<string>()),
            WindowHostFactory = _ => new NoopWindow(),
            DeviceComposer = d => { composedDir = d; return null; },
        };

        Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, o));

        Assert.NotNull(composedDir);
        Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(composedDir!));
    }

    private sealed class OrderDevice : IDeviceRuntime
    {
        private readonly List<string> _order;
        public OrderDevice(List<string> order) => _order = order;
        public void StartDiscovery() => _order.Add("discovery");
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, System.Threading.CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoopWindow : IMainWindowHost
    {
        public void Show() { }
        public void Hide() { }
    }
}
