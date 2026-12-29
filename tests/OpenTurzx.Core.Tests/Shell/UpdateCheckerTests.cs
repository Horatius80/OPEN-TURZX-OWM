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

    private UpdateChecker NewChecker(RecordingHandler rec, Func<DateTimeOffset> clock) =>
        new(NetworkPolicy.CreateClient(rec, Current, updateChecksEnabled: true), clock, Current, _dir);

    private static HttpResponseMessage Release(string tag) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            $"{{\"tag_name\":\"{tag}\",\"html_url\":\"https://github.com/example/project/releases/tag/{tag}\",\"body\":\"plain notes\"}}",
            Encoding.UTF8,
            "application/json"),
    };
}
