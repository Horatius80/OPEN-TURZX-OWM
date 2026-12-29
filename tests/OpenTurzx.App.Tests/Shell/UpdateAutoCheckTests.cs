// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Reflection;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T12a RED: update.checkEnabled startup auto-check. Fake source only, no network.
// New seams are looked up at runtime (no compile-RED): UpdateCheckSeam.CheckAutoAsync(bool),
// UpdateCheckSeam.CheckLiveAsync(bool automatic).
public sealed class UpdateAutoCheckTests
{
    private sealed class NoThemesLocator : OpenTurzx.Core.Library.IManufacturerThemeLocator
    {
        public IReadOnlyList<string> Find() => Array.Empty<string>();
    }

    private const string ReleaseUrl = "https://github.com/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9";
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-25T10:00:00Z");

    private static UpdateResult Offer() => new(UpdateOutcome.Offer, "v9.9.9", new Uri(ReleaseUrl), "notes");

    private static Task CallAuto(UpdateCheckSeam seam, bool enabled)
    {
        MethodInfo? m = typeof(UpdateCheckSeam).GetMethod("CheckAutoAsync", new[] { typeof(bool) });
        Assert.True(m is not null, "UpdateCheckSeam.CheckAutoAsync(bool enabled) must exist (T12a)");
        return (Task)m!.Invoke(seam, new object[] { enabled })!;
    }

    private static (UpdateCheckSeam Seam, BannerViewModel Banners, Func<int> Calls) Make(Func<Task<UpdateResult>> body)
    {
        int calls = 0;
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(new FakeLauncher(), () => { calls++; return body(); }, banners);
        return (seam, banners, () => calls);
    }

    [Fact]
    public async Task Disabled_NeverCallsSource_NoBanner()
    {
        var (seam, banners, calls) = Make(() => Task.FromResult(Offer()));
        await CallAuto(seam, false);
        Assert.Equal(0, calls());
        Assert.Empty(banners.Banners);
    }

    [Fact]
    public async Task Enabled_Offer_CallsOnce_PostsUpdateBanner()
    {
        var (seam, banners, calls) = Make(() => Task.FromResult(Offer()));
        await CallAuto(seam, true);
        Assert.Equal(1, calls());
        Assert.Single(banners.Banners);
        Assert.Equal("Update", banners.Banners[0].Kind);
        Assert.Equal("banner.update.found", banners.Banners[0].TextKey);
    }

    [Theory]
    [InlineData(UpdateOutcome.Throttled)]
    [InlineData(UpdateOutcome.NoOffer)]
    [InlineData(UpdateOutcome.Silent)]
    public async Task Enabled_NoOffer_CallsOnce_NoBanner(UpdateOutcome outcome)
    {
        var (seam, banners, calls) = Make(() => Task.FromResult(new UpdateResult(outcome, null, null, null)));
        await CallAuto(seam, true);
        Assert.Equal(1, calls());
        Assert.Empty(banners.Banners);
    }

    [Fact]
    public async Task Enabled_SourceThrows_Silent_NoBanner()
    {
        var (seam, banners, calls) = Make(() => throw new InvalidOperationException("boom"));
        Exception? ex = await Record.ExceptionAsync(() => CallAuto(seam, true));
        Assert.Null(ex);
        Assert.Equal(1, calls());
        Assert.Empty(banners.Banners);
    }

    [Fact]
    public async Task ManualCheckNow_StillWorks_Independent_Of_Auto()
    {
        var (seam, banners, calls) = Make(() => Task.FromResult(Offer()));
        await seam.CheckNowAsync();
        Assert.Equal(1, calls());
        Assert.Single(banners.Banners);
    }

    [Fact]
    public void LivePath_TakesAutomaticFlag_ForThrottle()
    {
        // Live path must pass automatic:true for the 24 h throttle (UpdateChecker.CheckAsync(automatic)).
        MethodInfo? m = typeof(UpdateCheckSeam).GetMethod("CheckLiveAsync", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null);
        Assert.True(m is not null, "UpdateCheckSeam.CheckLiveAsync(bool automatic) must exist (T12a)");
        Assert.Equal(typeof(Task<UpdateResult>), m!.ReturnType);
    }

    // Seam Vulcan must add: internal UpdateCheckSeam(IExternalLauncher, string settingsDir, BannerViewModel?, HttpMessageHandler handler, Func<DateTimeOffset> clock)
    // used by CheckLiveAsync (handler replaces the default transport, clock replaces UtcNow).
    [Fact]
    public async Task LivePath_TwoAutomaticChecks_SecondIsThrottled_ThroughRealChecker()
    {
        ConstructorInfo? ctor = typeof(UpdateCheckSeam).GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
            new[] { typeof(IExternalLauncher), typeof(string), typeof(BannerViewModel), typeof(HttpMessageHandler), typeof(Func<DateTimeOffset>) }, null);
        Assert.True(ctor is not null, "internal UpdateCheckSeam(IExternalLauncher, string, BannerViewModel?, HttpMessageHandler, Func<DateTimeOffset>) must exist (T12a)");
        string dir = Path.Combine(Path.GetTempPath(), "otx-t12a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var handler = new CountingHandler();
            var banners = new BannerViewModel(new NullSink(), () => Now);
            var seam = (UpdateCheckSeam)ctor!.Invoke(new object?[] { new FakeLauncher(), dir, banners, handler, (Func<DateTimeOffset>)(() => Now) });
            await seam.CheckAutoAsync(true);
            Assert.Equal(1, handler.Requests);
            await seam.CheckAutoAsync(true);
            Assert.Equal(1, handler.Requests); // second automatic check throttled (24 h) -> no HTTP
            await seam.CheckNowAsync();
            Assert.Equal(2, handler.Requests); // manual check ignores throttle
        }
        finally { Directory.Delete(dir, true); }
    }

    // Seam Vulcan must add on MainWindowHost: internal Func<bool, Task> AutoUpdateCheck { get; set; } (default = real seam.CheckAutoAsync)
    // and internal void RunAutoUpdateCheck() (reads update.checkEnabled from settings.json in the settings dir; guarded by _useRealLibrary),
    // called from Show() on every show, not only Create().
    private static (object Host, Func<int> Calls, List<bool> Args, string Dir) MakeHost(string? settingsJson)
    {
        string dir = Path.Combine(Path.GetTempPath(), "otx-t12a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (settingsJson is not null) File.WriteAllText(Path.Combine(dir, "settings.json"), settingsJson);
        var host = new MainWindowHost(dir, "en", true, useRealLibrary: true);
        host.LocatorFactory = () => new NoThemesLocator();
        var args = new List<bool>();
        PropertyInfo? p = typeof(MainWindowHost).GetProperty("AutoUpdateCheck", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(p is not null, "MainWindowHost.AutoUpdateCheck (Func<bool,Task>) seam must exist (T12a)");
        p!.SetValue(host, (Func<bool, Task>)(e => { args.Add(e); return Task.CompletedTask; }));
        return (host, () => args.Count, args, dir);
    }

    private static void RunAuto(object host)
    {
        MethodInfo? m = typeof(MainWindowHost).GetMethod("RunAutoUpdateCheck", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        Assert.True(m is not null, "MainWindowHost.RunAutoUpdateCheck() seam must exist (T12a)");
        m!.Invoke(host, null);
    }

    [Fact]
    public void Host_EveryShow_TriggersAutoCheck_WhenEnabledJsonBool()
    {
        var (host, calls, args, dir) = MakeHost("{\"update\":{\"checkEnabled\":true}}");
        try
        {
            RunAuto(host);
            RunAuto(host);
            Assert.Equal(2, calls());
            Assert.All(args, a => Assert.True(a));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"update\":{\"checkEnabled\":false}}")]
    [InlineData("{\"update\":{\"checkEnabled\":\"false\"}}")]
    public void Host_AbsentOrFalse_PassesDisabled(string? json)
    {
        var (host, calls, args, dir) = MakeHost(json);
        try
        {
            RunAuto(host);
            Assert.Equal(1, calls());
            Assert.False(args[0]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Host_LockedSettings_IOException_NoEscape_PassesDisabled()
    {
        var (host, calls, args, dir) = MakeHost("{\"update\":{\"checkEnabled\":true}}");
        try
        {
            using var lk = new FileStream(Path.Combine(dir, "settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Exception? ex = Record.Exception(() => RunAuto(host));
            Assert.Null(ex is TargetInvocationException t ? t.InnerException : ex);
            Assert.Equal(1, calls());
            Assert.False(args[0]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Host_SettingsJsonIsDirectory_UnauthorizedAccess_NoEscape_PassesDisabled()
    {
        var (host, calls, args, dir) = MakeHost(null);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "settings.json")); // ReadAllText -> UnauthorizedAccessException
            Exception? ex = Record.Exception(() => RunAuto(host));
            Assert.Null(ex is TargetInvocationException t ? t.InnerException : ex);
            Assert.Equal(1, calls());
            Assert.False(args[0]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("")]
    [InlineData("{\"update\":")]
    public void Host_MalformedJson_NoEscape_PassesDisabled(string json)
    {
        var (host, calls, args, dir) = MakeHost(json);
        try
        {
            Exception? ex = Record.Exception(() => RunAuto(host));
            Assert.Null(ex is TargetInvocationException t ? t.InnerException : ex);
            Assert.Equal(1, calls());
            Assert.False(args[0]);
        }
        finally { Directory.Delete(dir, true); }
    }

    // Banner collection is owned by a Dispatcher thread; the automatic check continues on the pool
    // (ConfigureAwait(false)), so Post must be marshalled to the UI thread.
    [Fact]
    public async Task AutoCheck_Offer_ThroughRealSeam_BannerPostedOnOwningDispatcherThread()
    {
        ConstructorInfo? ctor = typeof(UpdateCheckSeam).GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
            new[] { typeof(IExternalLauncher), typeof(string), typeof(BannerViewModel), typeof(HttpMessageHandler), typeof(Func<DateTimeOffset>) }, null);
        Assert.True(ctor is not null, "internal UpdateCheckSeam(IExternalLauncher, string, BannerViewModel?, HttpMessageHandler, Func<DateTimeOffset>) must exist (T12a)");
        string dir = Path.Combine(Path.GetTempPath(), "otx-t12a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        System.Windows.Threading.Dispatcher? disp = null;
        var ready = new ManualResetEventSlim();
        var uiThread = new Thread(() =>
        {
            disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            ready.Set();
            System.Windows.Threading.Dispatcher.Run();
        }) { IsBackground = true };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        Assert.True(ready.Wait(5000));
        try
        {
            var offThread = new List<string>();
            int changes = 0;
            BannerViewModel? banners = null;
            UpdateCheckSeam? seam = null;
            await disp!.InvokeAsync(() =>
            {
                banners = new BannerViewModel(new NullSink(), () => Now);
                var inc = (System.Collections.Specialized.INotifyCollectionChanged)banners.Banners;
                inc.CollectionChanged += (_, _) => { Interlocked.Increment(ref changes); if (!disp.CheckAccess()) lock (offThread) offThread.Add("CollectionChanged on thread " + Environment.CurrentManagedThreadId); };
                banners.PropertyChanged += (_, _) => { if (!disp.CheckAccess()) lock (offThread) offThread.Add("PropertyChanged on thread " + Environment.CurrentManagedThreadId); };
                seam = (UpdateCheckSeam)ctor!.Invoke(new object?[] { new FakeLauncher(), dir, banners, new DelayedHandler(), (Func<DateTimeOffset>)(() => Now) });
            });
            await await disp.InvokeAsync(() => seam!.CheckAutoAsync(true));
            // let any marshalled Post drain
            await disp.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(1, Volatile.Read(ref changes));
            Assert.Empty(offThread);
            int count = await disp.InvokeAsync(() => banners!.Banners.Count);
            Assert.Equal(1, count);
        }
        finally
        {
            disp!.InvokeShutdown();
            Directory.Delete(dir, true);
        }
    }

    private sealed class DelayedHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(30, ct).ConfigureAwait(false);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"tag_name\":\"v9.9.9\",\"html_url\":\"" + ReleaseUrl + "\"}")
            };
        }
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"tag_name\":\"v0.0.1\",\"html_url\":\"" + ReleaseUrl + "\"}")
            });
        }
    }

    private sealed class FakeLauncher : IExternalLauncher
    {
        public void OpenFolder(string path) { }
        public void OpenUrl(string url) { }
    }

    private sealed class NullSink : IBalloonSink
    {
        public void Show(string kind, string text) { }
    }
}
