// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using Xunit;

namespace OpenTurzx.Editor.Tests;

// A26 (E32) S11 4.3 time scrub: hands per S03 3.10, text per pattern, override never saved, Now resets. RED in E4a.
public sealed class TimeScrubTests
{
    [Fact]
    public void A26_Scrub_SetsOverrideAndResolvesPreviewClock()
    {
        var scrub = new TimeScrub();

        scrub.Set(PreviewTestKit.Scrubbed);

        Assert.True(scrub.IsOverridden);
        Assert.Equal(PreviewTestKit.Scrubbed, scrub.Override);
        Assert.Equal(PreviewTestKit.Scrubbed, scrub.Resolve(PreviewTestKit.Now));
    }

    [Fact]
    public void A26_Hands_At0307_MatchS03Section310()
    {
        var scrub = new TimeScrub();
        scrub.Set(PreviewTestKit.Scrubbed);
        DateTime scrubbed = scrub.Resolve(PreviewTestKit.Now);

        // Oracle = S03 3.10 written out here (Core HandRenderer is internal): angle = startAngle + rate x sweep,
        // startAngle 0, sweep 360. Integer fields when smooth is false; smooth adds sub-unit fractions.
        Assert.Equal(90.0, SpecHandAngle("hour", scrubbed, smooth: false), 6);
        Assert.Equal(42.0, SpecHandAngle("minute", scrubbed, smooth: true), 6);
        Assert.Equal(0.0, SpecHandAngle("second", scrubbed, smooth: false), 6);
    }

    private static double SpecHandAngle(string part, DateTime t, bool smooth)
    {
        double s = t.Second;
        double m = t.Minute + (smooth ? s / 60.0 : 0);
        double h = (t.Hour % 12) + (smooth ? m / 60.0 : 0);
        double rate = part switch
        {
            "second" => s / 60.0,
            "minute" => m / 60.0,
            _ => h / 12.0,
        };
        return 0 + rate * 360;
    }

    [Fact]
    public void A26_DatetimeText_RendersScrubbedPattern()
    {
        var scrub = new TimeScrub();
        scrub.Set(PreviewTestKit.Scrubbed);
        var text = new PreviewTextRasterizer();
        var renderer = new PreviewRenderer(new PreviewImageDecoder(), text);
        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake);

        renderer.Render(PreviewTestKit.Fixture(0), data, scrub.Resolve(PreviewTestKit.Now));

        Assert.Contains("03:07:00", text.Texts);
        Assert.DoesNotContain("10:00:00", text.Texts);
    }

    [Fact]
    public void A26_Override_AbsentFromSavedFile()
    {
        var scrub = new TimeScrub();
        var doc = PreviewTestKit.Fixture(0);
        string before = PreviewTestKit.ThemeJson(doc);
        var renderer = new PreviewRenderer(new PreviewImageDecoder(), new PreviewTextRasterizer());
        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake);

        scrub.Set(PreviewTestKit.Scrubbed);
        renderer.Render(doc, data, scrub.Resolve(PreviewTestKit.Now));
        string after = PreviewTestKit.ThemeJson(doc);

        Assert.Contains("\"elements\"", after);
        Assert.Equal(before, after);
        Assert.DoesNotContain("03:07", after);
        Assert.DoesNotContain("override", after, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A26_Now_ResetsOverrideToRealTime()
    {
        var scrub = new TimeScrub();
        scrub.Set(PreviewTestKit.Scrubbed);
        Assert.True(scrub.IsOverridden);

        scrub.Now();

        Assert.False(scrub.IsOverridden);
        Assert.Null(scrub.Override);
        Assert.Equal(PreviewTestKit.Now, scrub.Resolve(PreviewTestKit.Now));
    }
}
