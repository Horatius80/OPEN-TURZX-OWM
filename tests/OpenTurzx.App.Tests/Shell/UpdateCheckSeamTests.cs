// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// A manual check answers the side bar only when there is nothing newer or the check failed; a newer
// version is shown by the side bar link. No network: the update source is a fake.
public sealed class UpdateCheckSeamTests
{
    private const string ReleaseUrl = "https://github.com/Horatius80/Open-TURZX-OWM/releases/tag/v9.9.9";
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-14T10:00:00Z");

    [Fact]
    public async Task ManualOffer_PostsNoBanner_DoesNotOpenUrl_AndKeepsTheOffer()
    {
        var launcher = new FakeLauncher();
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var offer = Offer();
        var seam = new UpdateCheckSeam(launcher, () => Task.FromResult(offer), banners);
        int finished = 0;
        seam.Checked += () => finished++;

        await seam.CheckNowAsync();

        Assert.Empty(banners.Banners);
        Assert.Empty(launcher.Urls);
        Assert.Same(offer, seam.LastOffer);
        Assert.Equal(1, finished);
    }

    [Theory]
    [InlineData(UpdateOutcome.NoOffer, "banner.update.latest")]
    [InlineData(UpdateOutcome.Silent, "banner.update.checkFailed")]
    public async Task ManualCheck_WithoutOffer_AnswersTheSideBar_WithoutABanner(UpdateOutcome outcome, string textKey)
    {
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(new FakeLauncher(), () => Task.FromResult(new UpdateResult(outcome, null, null, null)), banners);
        var answers = new List<string>();
        seam.ManualAnswered += answers.Add;

        await seam.CheckNowAsync();

        Assert.Equal(textKey, Assert.Single(answers));
        Assert.Empty(banners.Banners);
    }

    [Fact]
    public async Task ManualCheck_ThatThrows_AnswersCheckFailed()
    {
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(new FakeLauncher(), () => throw new InvalidOperationException("simulated failure"), banners);
        var answers = new List<string>();
        seam.ManualAnswered += answers.Add;

        await seam.CheckNowAsync();

        Assert.Equal("banner.update.checkFailed", Assert.Single(answers));
        Assert.Empty(banners.Banners);
    }

    [Theory]
    [InlineData(UpdateOutcome.NoOffer)]
    [InlineData(UpdateOutcome.Silent)]
    public async Task AutomaticCheck_StaysSilent(UpdateOutcome outcome)
    {
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var seam = new UpdateCheckSeam(new FakeLauncher(), () => Task.FromResult(new UpdateResult(outcome, null, null, null)), banners);
        var answers = new List<string>();
        seam.ManualAnswered += answers.Add;

        await seam.CheckAutoAsync(true);

        Assert.Empty(answers);
        Assert.Empty(banners.Banners);
    }

    [Fact]
    public async Task ManualCheck_WhileOneRuns_IsIgnored_UntilItEnds()
    {
        var banners = new BannerViewModel(new NullSink(), () => Now);
        var pending = new TaskCompletionSource<UpdateResult>();
        int calls = 0;
        var seam = new UpdateCheckSeam(new FakeLauncher(), () => { calls++; return pending.Task; }, banners);

        Task first = seam.CheckNowAsync();
        // Not awaited: without the guard it would wait for the pending source and hang the run.
        Task second = seam.CheckNowAsync();
        Assert.Equal(1, calls);
        Assert.True(second.IsCompletedSuccessfully);

        pending.SetResult(new UpdateResult(UpdateOutcome.NoOffer, "v0.0.1", null, null));
        await first;
        await seam.CheckNowAsync();
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Skip_ClearsTheOffer_StoresTheVersion_AndReportsIt()
    {
        string dir = Directory.CreateTempSubdirectory("otx-skip-").FullName;
        try
        {
            var seam = new UpdateCheckSeam(new FakeLauncher(), dir, null, new ReleaseHandler(), () => Now);
            await seam.CheckNowAsync();
            Assert.NotNull(seam.LastOffer);
            Assert.Equal("99.0.1", seam.AvailableVersion);
            var seen = new List<(UpdateResult? Offer, string? Version)>();
            seam.Checked += () => seen.Add((seam.LastOffer, seam.AvailableVersion));

            seam.Skip("99.0.1");

            Assert.Equal((null, null), Assert.Single(seen));
            Assert.Null(new UpdateCheckSeam(new FakeLauncher(), dir).AvailableVersion);
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ReleaseHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"tag_name\":\"v99.0.1\"}") });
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
