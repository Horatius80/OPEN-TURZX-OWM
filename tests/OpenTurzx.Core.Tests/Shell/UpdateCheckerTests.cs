// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 7 A28 (update check, fake clock, recording transport). Headless, temp dir only.
public sealed class UpdateCheckerTests : IDisposable
{
    private static readonly Version Current = new(1, 0, 0);
    private static readonly DateTimeOffset T0 = new(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir;

    public UpdateCheckerTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-update-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData("v9.9.9")]
    [InlineData("v1.0.1")]
    public async Task A28_NewerTag_OffersUpdateWithoutDownload(string tag)
    {
        var rec = new RecordingHandler { Responder = _ => Release(tag) };
        var checker = NewChecker(rec, () => T0);

        var result = await checker.CheckAsync(automatic: true);

        Assert.Equal(UpdateOutcome.Offer, result.Outcome);
        Assert.Equal(tag, result.Tag);
        Assert.NotNull(result.ReleasePage);
        Assert.Single(rec.Requests);
        Assert.All(rec.Requests, r =>
        {
            Assert.Equal("GET", r.Method);
            Assert.Equal("api.github.com", r.Uri.Host);
        });
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("v0.9.0")]
    public async Task A28_SameOrOlderTag_NoOffer(string tag)
    {
        var rec = new RecordingHandler { Responder = _ => Release(tag) };
        var checker = NewChecker(rec, () => T0);

        var result = await checker.CheckAsync(automatic: true);

        Assert.Equal(UpdateOutcome.NoOffer, result.Outcome);
        Assert.Single(rec.Requests);
    }

    [Fact]
    public async Task A28_AutomaticCheckAtMostOncePerDayOnFakeClock()
    {
        var now = T0;
        var rec = new RecordingHandler { Responder = _ => Release("v1.0.0") };
        var checker = NewChecker(rec, () => now);

        await checker.CheckAsync(automatic: true);
        now = now.AddHours(1);
        var second = await checker.CheckAsync(automatic: true);
        Assert.Equal(UpdateOutcome.Throttled, second.Outcome);
        Assert.Single(rec.Requests);

        now = now.AddHours(24);
        await checker.CheckAsync(automatic: true);
        Assert.Equal(2, rec.Requests.Count);
    }

    [Fact]
    public async Task A28_HttpErrorIsSilentAndNotRetried()
    {
        var rec = new RecordingHandler { Responder = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError) };
        var checker = NewChecker(rec, () => T0);

        var result = await checker.CheckAsync(automatic: true);

        Assert.Equal(UpdateOutcome.Silent, result.Outcome);
        Assert.Null(result.Tag);
        Assert.Single(rec.Requests);
    }

    [Theory]
    [InlineData("0.1.3", "v0.1.3.1", UpdateOutcome.Offer)]
    [InlineData("0.1.3.1", "v0.2.0", UpdateOutcome.Offer)]
    [InlineData("0.1.3.1", "v0.1.3", UpdateOutcome.NoOffer)]
    [InlineData("0.2.0", "v0.1.3.1", UpdateOutcome.NoOffer)]
    [InlineData("0.1.3", "v0.1.3.0", UpdateOutcome.NoOffer)]
    [InlineData("0.2.0", "v0.2.0.1", UpdateOutcome.Offer)]
    [InlineData("0.2.0.1", "v0.2.0.1", UpdateOutcome.NoOffer)]
    [InlineData("0.2.0.1", "v0.2.0.2", UpdateOutcome.Offer)]
    [InlineData("0.2.0.2", "v0.2.0.2", UpdateOutcome.NoOffer)]
    public async Task FourPartVersionsAreCompared(string running, string tag, UpdateOutcome expected)
    {
        var rec = new RecordingHandler { Responder = _ => Release(tag) };

        var result = await NewChecker(rec, () => T0, running).CheckAsync(automatic: false);

        Assert.Equal(expected, result.Outcome);
        AssertSingleGet(rec);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("garbage")]
    [InlineData("[]")]
    [InlineData("{\"availableVersion\":5,\"skippedVersion\":7,\"lastCheckUtc\":1}")]
    [InlineData("{\"availableVersion\":\"abc\",\"skippedVersion\":\"abc\"}")]
    [InlineData("{\"availableVersion\":\"\\ud800\"}")]
    public async Task MissingOrDamagedStateCountsAsEmpty(string? content)
    {
        if (content is not null) File.WriteAllText(StatePath, content);
        var rec = new RecordingHandler { Responder = _ => Release("v9.9.9") };
        var checker = NewChecker(rec, () => T0);

        Assert.Null(checker.AvailableVersion);
        var result = await checker.CheckAsync(automatic: true);

        Assert.Equal(UpdateOutcome.Offer, result.Outcome);
        Assert.Equal("9.9.9", checker.AvailableVersion);
        AssertSingleGet(rec);
    }

    [Fact]
    public async Task OldStateFileStillThrottles()
    {
        File.WriteAllText(StatePath, $"{{\"lastCheckUtc\":\"{T0.UtcDateTime:o}\"}}");
        var rec = new RecordingHandler { Responder = _ => Release("v9.9.9") };
        var checker = NewChecker(rec, () => T0.AddHours(1));

        Assert.Null(checker.AvailableVersion);
        Assert.Equal(UpdateOutcome.Throttled, (await checker.CheckAsync(automatic: true)).Outcome);
        Assert.Empty(rec.Requests);
    }

    [Fact]
    public async Task SkippedVersionIsOfferedOnlyByManualCheckOrWhenNewer()
    {
        var now = T0;
        string tag = "v1.1.0";
        var rec = new RecordingHandler { Responder = _ => Release(tag) };
        var checker = NewChecker(rec, () => now);
        await checker.CheckAsync(automatic: false);

        checker.SkipVersion("v1.1.0.0");
        Assert.Null(checker.AvailableVersion);

        for (int day = 1; day <= 2; day++)
        {
            now = T0.AddDays(day);
            var silent = await checker.CheckAsync(automatic: true);
            Assert.Equal(new UpdateResult(UpdateOutcome.NoOffer, tag, null, null), silent);
            Assert.Null(checker.AvailableVersion);
        }

        Assert.Equal(UpdateOutcome.Offer, (await checker.CheckAsync(automatic: false)).Outcome);
        Assert.Equal("1.1.0", checker.AvailableVersion);

        tag = "v1.1.0.1";
        now = T0.AddDays(3);
        Assert.Equal(UpdateOutcome.Offer, (await checker.CheckAsync(automatic: true)).Outcome);
        Assert.Equal("1.1.0.1", checker.AvailableVersion);
        Assert.Equal(5, rec.Requests.Count);
        Assert.All(rec.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Fact]
    public async Task SkipDuringRunningCheckIsKept()
    {
        UpdateChecker? checker = null;
        var rec = new RecordingHandler { Responder = _ => { checker!.SkipVersion("1.1.0"); return Release("v1.1.0"); } };
        checker = NewChecker(rec, () => T0);

        var result = await checker.CheckAsync(automatic: true);

        Assert.Equal(UpdateOutcome.NoOffer, result.Outcome);
        Assert.Null(checker.AvailableVersion);
        Assert.Contains("\"skippedVersion\":\"1.1.0\"", File.ReadAllText(StatePath));
    }

    [Fact]
    public void SkipVersionRejectsNullAndIgnoresUnparsableText()
    {
        var checker = NewChecker(new RecordingHandler(), () => T0);

        Assert.Throws<ArgumentNullException>(() => checker.SkipVersion(null!));
        checker.SkipVersion("abc");

        Assert.False(File.Exists(StatePath));
    }

    [Fact]
    public async Task AvailableVersionIsStoredUntilRunningVersionCatchesUp()
    {
        var first = new RecordingHandler { Responder = _ => Release("v1.2.0-x") };
        await NewChecker(first, () => T0).CheckAsync(automatic: false);

        bool fail = true;
        var rec = new RecordingHandler { Responder = _ => fail ? new HttpResponseMessage(HttpStatusCode.InternalServerError) : Release("v1.0.0") };
        var restarted = NewChecker(rec, () => T0);
        Assert.Equal("1.2.0", restarted.AvailableVersion);
        Assert.Null(NewChecker(rec, () => T0, "1.2.0").AvailableVersion);
        Assert.Null(NewChecker(rec, () => T0, "1.3.0").AvailableVersion);
        Assert.Empty(rec.Requests);

        Assert.Equal(UpdateOutcome.Silent, (await restarted.CheckAsync(automatic: false)).Outcome);
        Assert.Equal("1.2.0", restarted.AvailableVersion);

        fail = false;
        Assert.Equal(UpdateOutcome.NoOffer, (await restarted.CheckAsync(automatic: false)).Outcome);
        Assert.Null(restarted.AvailableVersion);
    }

    [Fact]
    public async Task OfferCarriesPackageAndChangelogAssets()
    {
        string hex = new('A', 64);
        string assets = "["
            + AssetJson("OpenTURZX-1.1.0-win-x64.zip", "https://example.com/p.zip", long.MaxValue.ToString(), "sha256:" + hex) + ","
            + AssetJson("CHANGELOG.md", "https://example.com/c.md", "12", null) + "]";
        var rec = new RecordingHandler { Responder = _ => Release("v1.1.0", assets) };

        var result = await NewChecker(rec, () => T0).CheckAsync(automatic: true);

        Assert.Equal(new UpdateAsset("OpenTURZX-1.1.0-win-x64.zip", new Uri("https://example.com/p.zip"), long.MaxValue, new string('a', 64)), result.Package);
        Assert.Equal(new UpdateAsset("CHANGELOG.md", new Uri("https://example.com/c.md"), 12, null), result.Changelog);
        AssertSingleGet(rec);
    }

    [Theory]
    [InlineData("sha1:aaaa")]
    [InlineData("sha256:abcd")]
    [InlineData("sha256:gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    public async Task UnusableDigestKeepsAsset(string digest)
    {
        string assets = "[" + AssetJson("CHANGELOG.md", "https://example.com/c.md", "1", digest) + "]";
        var rec = new RecordingHandler { Responder = _ => Release("v1.1.0", assets) };

        var result = await NewChecker(rec, () => T0).CheckAsync(automatic: false);

        Assert.NotNull(result.Changelog);
        Assert.Null(result.Changelog.Sha256);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("[5,null,\"x\"]")]
    [InlineData("[{\"name\":\"other.zip\",\"browser_download_url\":\"https://example.com/o\",\"size\":1}]")]
    [InlineData("[{\"name\":\"changelog.md\",\"browser_download_url\":\"https://example.com/c\",\"size\":1}]")]
    [InlineData("[{\"name\":\"CHANGELOG.md\",\"browser_download_url\":\"http://example.com/c\",\"size\":1}]")]
    [InlineData("[{\"name\":\"CHANGELOG.md\",\"browser_download_url\":\"https://example.com/c\",\"size\":0}]")]
    [InlineData("[{\"name\":\"CHANGELOG.md\",\"browser_download_url\":\"https://example.com/c\",\"size\":-1}]")]
    [InlineData("[{\"name\":\"CHANGELOG.md\",\"browser_download_url\":\"https://example.com/c\",\"size\":\"1\"}]")]
    public async Task UnusableAssetsAreIgnoredAndStillOffered(string assets)
    {
        var rec = new RecordingHandler { Responder = _ => Release("v1.1.0", assets) };

        var result = await NewChecker(rec, () => T0).CheckAsync(automatic: false);

        Assert.Equal(UpdateOutcome.Offer, result.Outcome);
        Assert.Null(result.Package);
        Assert.Null(result.Changelog);
        AssertSingleGet(rec);
    }

    private string StatePath => Path.Combine(_dir, "update-state.json");

    private static string AssetJson(string name, string url, string size, string? digest) =>
        $"{{\"name\":\"{name}\",\"browser_download_url\":\"{url}\",\"size\":{size}"
        + (digest is null ? "}" : $",\"digest\":\"{digest}\"}}");

    private static void AssertSingleGet(RecordingHandler rec) => Assert.Equal("GET", Assert.Single(rec.Requests).Method);

    private UpdateChecker NewChecker(RecordingHandler rec, Func<DateTimeOffset> clock) =>
        new(NetworkPolicy.CreateClient(rec, Current, updateChecksEnabled: true), clock, Current, _dir);

    private UpdateChecker NewChecker(RecordingHandler rec, Func<DateTimeOffset> clock, string running) =>
        new(NetworkPolicy.CreateClient(rec, Current, updateChecksEnabled: true), clock, Version.Parse(running), _dir);

    private static HttpResponseMessage Release(string tag, string assets = "[]") => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $"{{\"tag_name\":\"{tag}\",\"html_url\":\"https://github.com/example/project/releases/tag/{tag}\",\"body\":\"plain notes\",\"assets\":{assets}}}",
            Encoding.UTF8,
            "application/json"),
    };
}
