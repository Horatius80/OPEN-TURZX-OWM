// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// "app stop" Info must be written and the log released on every exit path, incl. the pipe EXIT path
// (AppLifecycle.ExitAsync -> IDeviceRuntime.ReleaseAsync, which never calls Dispose on the composed devices).
public sealed class AppStopLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-appstop-" + Guid.NewGuid().ToString("N"));

    public AppStopLogTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class NoSched : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Nop();
        private sealed class Nop : IDisposable { public void Dispose() { } }
    }

    private sealed class Clock : ITimeSource { public long MonotonicMs => 0; }

    private ComposedDevices Fake(ComposeOptions o)
    {
        var rt = new DeviceRuntime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException(), new NoSched());
        var sm = new DeviceSessionManager(rt, _ => null, (_, _) => throw new InvalidOperationException(), new NoSched(), new Clock());
        return new ComposedDevices(rt, sm);
    }

    private string Logs() =>
        string.Concat(Directory.GetFiles(Path.Combine(_dir, "logs"), "app-*.log").Select(f => File.ReadAllText(f)));

    [Fact]
    public async Task PipeExitPath_ReleaseAsync_WritesAppStopOnce_AndLaterDisposeDoesNotDuplicate()
    {
        ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, Fake);

        await devices.ReleaseAsync(forceOff: false, CancellationToken.None);
        string afterRelease = Logs();
        devices.Dispose();

        Assert.Contains(" INFO app app stop", afterRelease);
        Assert.Equal(1, Logs().Split('\n').Count(l => l.Contains("app stop", StringComparison.Ordinal)));
    }

    [Fact]
    public void DisposePath_WritesAppStop()
    {
        ComposedDevices devices = DeviceRuntimeComposer.Create(_dir, Fake);
        devices.Dispose();
        Assert.Contains(" INFO app app stop", Logs());
    }
}
