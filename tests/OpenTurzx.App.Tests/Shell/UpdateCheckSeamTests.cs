// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 2.5 / S09 4.6: update offer -> Banner.Update (no auto-open); user click on the banner opens the release page.
// No network: the update source is a fake.
public sealed class UpdateCheckSeamTests
{
    private const string ReleaseUrl = "https://github.com/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9";
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-14T10:00:00Z");

    [Fact]
    public async Task Offer_PostsSingleUpdateBanner_AndDoesNotOpenUrl()
    {
        var launcher = new FakeLauncher();
        var banners = new BannerViewModel(new NullSink(), () => Now);
        int changes = 0;
        banners.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BannerViewModel.Banners)) changes++;
        };
        var seam = new UpdateCheckSeam(launcher, () => Task.FromResult(Offer()), banners);

        await seam.CheckNowAsync();

        Assert.Equal(1, changes);
        Assert.Single(banners.Banners);
        Assert.Equal("Update", banners.Banners[0].Kind);
        Assert.Equal("banner.update.found", banners.Banners[0].TextKey);
        Assert.Empty(launcher.Urls);
    }

    [Theory]
    [InlineData(UpdateOutcome.NoOffer)]
    [InlineData(UpdateOutcome.Silent)]
    [InlineData(UpdateOutcome.Throttled)]
    public async Task NoUpdate_ShowsNoBanner_AndDoesNotOpenUrl(UpdateOutcome outcome)
    {
        var launcher = new FakeLauncher();
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(launcher, () => Task.FromResult(new UpdateResult(outcome, null, null, null)), banners);

        await seam.CheckNowAsync();

        Assert.Empty(banners.Banners);
        Assert.Empty(launcher.Urls);
    }

    [Fact]
    public async Task Error_IsSilent_ShowsNoBanner_AndDoesNotOpenUrl()
    {
        var launcher = new FakeLauncher();
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(launcher, () => throw new InvalidOperationException("simulated failure"), banners);

        await seam.CheckNowAsync();

        Assert.Empty(banners.Banners);
        Assert.Empty(launcher.Urls);
    }

    [Fact]
    public void BannerUpdateOpen_IsRegisteredInUiIdRegistry()
    {
        var ids = UiIdRegistry.LoadAll();

        Assert.Contains("Banner.Update.Open", ids);
    }

    [Fact]
    public async Task BannerUpdateOpen_OpensReleasePageExactlyOnce()
    {
        var launcher = new FakeLauncher();
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(launcher, () => Task.FromResult(Offer()), banners);
        await seam.CheckNowAsync();
        launcher.Urls.Clear(); // isolate the user-click action from the offer path

        seam.OnBannerAction("Banner.Update.Open");

        Assert.Equal(new[] { ReleaseUrl }, launcher.Urls);
    }

    private static UpdateResult Offer() =>
        new(UpdateOutcome.Offer, "v9.9.9", new Uri(ReleaseUrl), "notes");

    private sealed class FakeLauncher : IExternalLauncher
    {
        public List<string> Folders { get; } = new();
        public List<string> Urls { get; } = new();

        public void OpenFolder(string path) => Folders.Add(path);
        public void OpenUrl(string url) => Urls.Add(url);
    }

    private sealed class NullSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }
}
