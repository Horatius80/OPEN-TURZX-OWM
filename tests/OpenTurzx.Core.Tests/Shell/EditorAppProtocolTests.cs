// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

public sealed class EditorAppProtocolTests
{
    [Fact]
    public void D2_EditorInstanceKey_SanitizesAndScopesPerDevice()
    {
        Assert.Equal("default", EditorInstanceKey.SanitizeDevice(null));
        Assert.Equal("dev_A-1_B", EditorInstanceKey.SanitizeDevice("dev/A-1:B"));
        Assert.NotEqual(EditorInstanceKey.MutexName("dev1"), EditorInstanceKey.MutexName("dev2"));
        Assert.NotEqual(EditorInstanceKey.PipeName("dev1"), EditorInstanceKey.PipeName("dev2"));
    }

    [Fact]
    public void D3_EditorDeviceList_RoundTripsAndFindsTarget()
    {
        var list = new[]
        {
            new EditorDeviceEntry("usb-1", "Screen 1", 480, 320),
            new EditorDeviceEntry("usb-2", "Screen 2", 800, 480),
        };
        var parsed = EditorDeviceList.Parse(EditorDeviceList.Serialize(list));
        Assert.Equal(2, parsed.Count);
        Assert.Equal("usb-2", EditorDeviceList.FindTarget(parsed, "USB-2")!.Id);
        Assert.Equal("usb-1", EditorDeviceList.FindTarget(parsed, "missing")!.Id);
        Assert.Empty(EditorDeviceList.Parse("{bad"));
    }

    [Fact]
    public async Task D4_HandleCommandAsync_RoutesApplyAndSaved()
    {
        var host = new FakeHost();
        var lc = new AppLifecycle(new FakeGate(), new FakeSettings(), new FakeTray(), new FakeDevice(), host, new FakeHelper());
        Assert.Equal("OK", await lc.HandleCommandAsync(@"APPLY:C:	hemes\demo.opentheme"));
        Assert.Equal(@"C:	hemes\demo.opentheme", host.AppliedPath);
        Assert.Equal("ERR", await lc.HandleCommandAsync("APPLY:"));
        Assert.Equal("OK", await lc.HandleCommandAsync(@"SAVED:C:	hemes\demo.opentheme"));
        Assert.Equal(@"C:	hemes\demo.opentheme", host.SavedPath);
        Assert.Equal("ERR", await lc.HandleCommandAsync("SAVED:"));
    }

    [Fact]
    public async Task D6_ParentProcessMonitor_FiresWhenParentExits()
    {
        var alive = true;
        var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var mon = new ParentProcessMonitor(4242, () => exited.TrySetResult(true), _ => alive, TimeSpan.FromMilliseconds(20));
        await Task.Delay(50);
        Assert.False(exited.Task.IsCompleted);
        alive = false;
        Assert.True(await exited.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    private sealed class FakeHost : IMainWindowHost
    {
        public string? AppliedPath { get; private set; }
        public string? SavedPath { get; private set; }
        public void Show() { }
        public void Hide() { }
        public void OpenEditor() { }
        public void ShowSettings() { }
        public bool ApplyTheme(string path) { AppliedPath = path; return true; }
        public void NotifyThemeSaved(string path) => SavedPath = path;
    }

    private sealed class FakeGate : IInstanceGate
    {
        public bool TryAcquire() => true;
        public SendResult Send(string command) => new(0, "OK");
        public void RunServer(Func<string, string> handler) { }
        public void Release() { }
    }

    private sealed class FakeSettings : ISettingsBootstrap { public bool Load(string? dir) => true; }
    private sealed class FakeTray : ITrayHost { public void Start() { } public void Remove() { } }
    private sealed class FakeHelper : IHelperHost { public void Stop() { } }
    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }
}
