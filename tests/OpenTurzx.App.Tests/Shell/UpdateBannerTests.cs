// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// A start after an update, or after a failed one, tells the user about it in one banner row.
[Collection("Views")]
public sealed class UpdateBannerTests : IDisposable
{
    private const string Version = "1.2.3.4";
    private const string UpdatedText = "Updated to version 1.2.3.4.";
    private const string FailedText = "The update failed. The previous version was restored.";
    private readonly string _suffix = "." + Guid.NewGuid().ToString("N");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-banner-" + Guid.NewGuid().ToString("N"));
    private readonly List<MainWindowHost> _hosts = new();

    public void Dispose()
    {
        // Best effort: the pipe is absent when the run never started, and Send then returns exit code 3.
        using (var client = new SingleInstance(SingleInstance.DefaultMutexName + _suffix, SingleInstance.BuildPipeName() + _suffix))
            client.Send("EXIT");
        foreach (var host in _hosts) Close(host);
        // Async exit may still hold settings.json for a moment; temp folder cleanup is best effort.
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Theory]
    [InlineData]
    [InlineData("--updated")]
    [InlineData("--updated", "")]
    [InlineData("--updated", "  ")]
    public void StartWithoutAnUpdateResult_HasNoBanner(params string[] args) =>
        Assert.Null(AppBootstrap.StartupBanner(LaunchArgs.Parse(args)));

    [Fact]
    public void UpdatedStart_HasABannerWithTheVersion() =>
        Assert.Equal(new BannerItem("Updated", "banner.updated.msg", Version),
            AppBootstrap.StartupBanner(LaunchArgs.Parse(new[] { "--updated", Version })));

    [Fact]
    public void FailedUpdate_WinsOverTheUpdatedVersion() =>
        Assert.Equal(new BannerItem("UpdateFailed", "banner.update.failed.msg", null),
            AppBootstrap.StartupBanner(LaunchArgs.Parse(new[] { "--update-failed", "--updated", Version })));

    [Fact]
    public void UpdatedStart_ShowsOneRowWithTheVersion()
    {
        using var ui = UiSession.OnApplicationThread();

        Run("--updated", Version);
        Flush();

        var row = Assert.Single(Rows(Assert.Single(_hosts)));
        Assert.Equal("Updated", row.Kind);
        Assert.Contains(UpdatedText, row.Text);
    }

    [Fact]
    public void FailedUpdateStart_OpensTheWindowWithOneRow_AndReportsNoSuccess()
    {
        using var ui = UiSession.OnApplicationThread();
        using var success = new EventWaitHandle(false, EventResetMode.ManualReset, ApplyUpdateCommand.SuccessEventName(_suffix));

        Run("--update-failed");
        Flush();

        var host = Assert.Single(_hosts);
        Assert.NotNull(WindowOf(host));
        var row = Assert.Single(Rows(host));
        Assert.Equal("UpdateFailed", row.Kind);
        Assert.Contains(FailedText, row.Text);
        Assert.False(success.WaitOne(0));
    }

    [Fact]
    public void NormalStart_OpensNoWindow_AndALaterShowHasNoUpdateRow()
    {
        using var ui = UiSession.OnApplicationThread();

        Run();
        Flush();
        Assert.All(_hosts, h => Assert.Null(WindowOf(h)));

        AppBootstrap.ShowMainWindow!();
        Flush();

        Assert.DoesNotContain(Rows(Assert.Single(_hosts)), r => r.Kind is "Updated" or "UpdateFailed");
    }

    [Fact]
    public void ShowingAgain_KeepsOneRow_AndADismissedRowStaysGone()
    {
        using var ui = UiSession.OnApplicationThread();
        Run("--updated", Version);
        Flush();
        var host = Assert.Single(_hosts);

        host.Show();
        Flush();
        Assert.Single(Rows(host));

        Application.Current.Dispatcher.Invoke(() => ((ShellModel)WindowOf(host)!.DataContext).Banners.Dismiss("Updated"));
        host.Show();
        Flush();

        Assert.Empty(Rows(host));
    }

    [Fact]
    public void FailedUpdateStart_WithAnotherWindowHost_OpensItOnce()
    {
        var window = new FakeWindow();

        int code = Run(_ => window, "--update-failed");

        Assert.Equal(0, code);
        Assert.Equal(1, window.ShowCount);
    }

    private int Run(params string[] extra) => Run(_ =>
    {
        var host = MainWindowHost.Compose(_dir, "en", noActivate: true, autostart: null, devices: null, useRealLibrary: false);
        _hosts.Add(host);
        return host;
    }, extra);

    private int Run(Func<LaunchArgs, IMainWindowHost> windows, params string[] extra)
    {
        var args = new List<string> { "--settings-dir", _dir, "--no-activate" };
        args.AddRange(extra);
        return AppBootstrap.Run(args.ToArray(), new BootstrapOverrides
        {
            InstanceSuffix = _suffix,
            TrayFactory = _ => new FakeTray(),
            WindowHostFactory = windows,
            DeviceRuntimeFactory = _ => new FakeDevice(),
        });
    }

    // Show() from this thread only queues on the application thread, so wait until the queue has drained.
    private static void Flush() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static Window? WindowOf(MainWindowHost host) =>
        (Window?)typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host);

    private static List<BannerRow> Rows(MainWindowHost host) => Application.Current.Dispatcher.Invoke(
        () => ((ShellModel)WindowOf(host)!.DataContext).BannerItems.ToList());

    // The main window only hides on Close(), so raise Closed directly to release what it holds.
    private static void Close(MainWindowHost host)
    {
        if (WindowOf(host) is not { } window) return;
        window.Dispatcher.Invoke(() => typeof(Window).GetMethod("OnClosed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { EventArgs.Empty }));
    }

    private sealed class FakeTray : ITrayHost
    {
        public void Start() { }
        public void Remove() { }
    }

    private sealed class FakeWindow : IMainWindowHost
    {
        public int ShowCount;
        public void Show() => Interlocked.Increment(ref ShowCount);
        public void Hide() { }
    }

    private sealed class FakeDevice : IDeviceRuntime
    {
        public void StartDiscovery() { }
        public void StopPipeline() { }
        public Task ReleaseAsync(bool forceOff, CancellationToken ct) => Task.CompletedTask;
    }
}
