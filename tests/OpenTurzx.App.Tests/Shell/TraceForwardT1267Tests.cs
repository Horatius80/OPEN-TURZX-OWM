// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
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

// Fakes only: no real process, device or window.
[Collection("AppBootstrapStatics")]
public sealed class TraceForwardT1267Tests
{
    private sealed class FakeLauncher : IProcessLauncher { public void StartSelf(string args) { } }

    private sealed class FakeTray : ITrayHost { public void Start() { } public void Remove() { } }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task TraceWarning_ReachesTheAppLog_UntilExit()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ot-t1267-" + Guid.NewGuid().ToString("N"));
        string marker = "m" + Guid.NewGuid().ToString("N");
        var o = new BootstrapOverrides
        {
            InstanceSuffix = "." + Guid.NewGuid().ToString("N"),
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = _ => throw new InvalidOperationException("no window in this test"),
            DeviceRuntimeFactory = _ => new FakeDevice(),
            ProcessLauncher = new FakeLauncher(),
        };
        try
        {
            Assert.Equal(0, AppBootstrap.Run(new[] { "--settings-dir", dir, "--no-activate" }, o));
            var lifecycle = (AppLifecycle)typeof(AppBootstrap)
                .GetProperty("Lifecycle", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;

            Trace.TraceWarning(marker + " running");
            Assert.Equal("OK", await lifecycle.HandleCommandAsync("EXIT"));
            Trace.TraceWarning(marker + " stopped");

            string logs = Path.Combine(dir, "logs");
            string text = string.Concat(Directory.GetFiles(logs, "app-*.log").Select(File.ReadAllText));
            Assert.Contains(marker + " running", text);
            Assert.DoesNotContain(marker + " stopped", text);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
