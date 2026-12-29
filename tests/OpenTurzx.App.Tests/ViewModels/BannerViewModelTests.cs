// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 2.5 (background events -> Banner.<kind>, optional non-activating balloon, max 1 per 30 s per kind,
// dedup, no secrets/user paths) and 4.6 (Banner.Update). Acceptance A16.
public class BannerViewModelTests
{
    private static readonly TimeSpan BalloonInterval = TimeSpan.FromSeconds(30);

    [Fact]
    public void Post_SameKindTwice_KeepsOneBannerWithNewestText()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var vm = new BannerViewModel(new RecordingBalloonSink(), clock.Now);

        vm.Post("Update", "banner.update.found", null);
        vm.Post("Update", "banner.update.found.v2", null);

        var banners = vm.Banners.Where(b => b.Kind == "Update").ToList();
        var single = Assert.Single(banners);
        Assert.Equal("banner.update.found.v2", single.TextKey);
    }

    [Fact]
    public void Balloon_AtMostOncePerThirtySecondsPerKind()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var sink = new RecordingBalloonSink();
        var vm = new BannerViewModel(sink, clock.Now);

        vm.Post("Weather", "banner.weather.error", null);
        Assert.Single(sink.Messages);

        clock.Advance(TimeSpan.FromSeconds(10));
        vm.Post("Weather", "banner.weather.error", null);
        Assert.Single(sink.Messages);

        clock.Advance(BalloonInterval);
        vm.Post("Weather", "banner.weather.error", null);
        Assert.Equal(2, sink.Messages.Count);
    }

    [Fact]
    public void Balloon_DifferentKindsAreIndependent()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var sink = new RecordingBalloonSink();
        var vm = new BannerViewModel(sink, clock.Now);

        vm.Post("Weather", "banner.weather.error", null);
        clock.Advance(TimeSpan.FromSeconds(5));
        vm.Post("Device", "banner.device.connected", null);

        Assert.Equal(2, sink.Messages.Count);
        Assert.Contains(sink.Messages, m => m.Kind == "Weather");
        Assert.Contains(sink.Messages, m => m.Kind == "Device");
    }

    [Fact]
    public void Balloon_TextCarriesNoAbsolutePathOrSecret()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var sink = new RecordingBalloonSink();
        var vm = new BannerViewModel(sink, clock.Now);

        vm.Post("Import", "banner.import.done", @"C:\Users\x\a.json");
        vm.Post("Weather", "banner.weather.error", "apikey=SECRET-KEY-123456");

        Assert.Equal(2, sink.Messages.Count);
        foreach (var message in sink.Messages)
        {
            Assert.False(string.IsNullOrWhiteSpace(message.Text), "Balloon text must not be empty.");
            Assert.DoesNotContain(@"C:\Users", message.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("a.json", message.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("apikey", message.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SECRET-KEY-123456", message.Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Dismiss_RemovesBannerOfThatKindOnly()
    {
        var clock = new FakeClock(DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var vm = new BannerViewModel(new RecordingBalloonSink(), clock.Now);
        vm.Post("Update", "banner.update.found", null);
        vm.Post("Device", "banner.device.connected", null);

        vm.Dismiss("Update");

        Assert.DoesNotContain(vm.Banners, b => b.Kind == "Update");
        Assert.Contains(vm.Banners, b => b.Kind == "Device");
    }

    private sealed record SentBalloon(string Kind, string Text);

    private sealed class RecordingBalloonSink : IBalloonSink
    {
        public List<SentBalloon> Messages { get; } = new();

        public void Show(string kind, string text) => Messages.Add(new SentBalloon(kind, text));
    }

    private sealed class FakeClock
    {
        private DateTimeOffset _now;

        public FakeClock(DateTimeOffset start) => _now = start;

        public DateTimeOffset Now() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}
