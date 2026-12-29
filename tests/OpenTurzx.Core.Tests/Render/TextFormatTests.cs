// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T38 (label value formatting, sec 3.8) and T39 (date patterns, sec 3.9).
// Pure text functions: no rendering, no pixels.
// Culture independence is proven by switching CultureInfo.CurrentCulture inside each test and restoring it.
public class TextFormatTests
{
    private static readonly string[] Cultures = { "cs-CZ", "en-US" };

    private static T WithCulture<T>(string cultureName, Func<T> body)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(cultureName);
            return body();
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    public static IEnumerable<object?[]> ValueCases()
    {
        // value, decimals, unit, showUnit, fahrenheit, expected
        var cases = new (double? Value, int Decimals, string? Unit, bool ShowUnit, bool Fahrenheit, string Expected)[]
        {
            (45.678, 1, "%", true, false, "45.7%"),   // rounding + unit appended without space
            (45.65, 1, null, false, false, "45.7"),   // half rounds away from zero
            (-0.5, 0, null, false, false, "-1"),      // negative half away from zero
            (7, 2, null, false, false, "7.00"),       // trailing zeros kept up to decimals
            (45.678, 1, "%", false, false, "45.7"),   // showUnit false drops unit
            (100, 0, null, false, true, "212"),       // fahrenheit conversion before rounding
        };
        foreach (var culture in Cultures)
        {
            foreach (var c in cases)
            {
                yield return new object?[] { culture, c.Value, c.Decimals, c.Unit, c.ShowUnit, c.Fahrenheit, c.Expected };
            }
        }
    }

    // T38: identical output under cs-CZ (decimal comma) and en-US.
    [Theory]
    [MemberData(nameof(ValueCases))]
    public void ValueFormatter_RoundsAndFormatsIdenticallyAcrossCultures(
        string culture, double value, int decimals, string unit, bool showUnit, bool fahrenheit, string expected)
    {
        var actual = WithCulture(culture, () => ValueFormatter.Format(value, decimals, unit, showUnit, fahrenheit));
        Assert.Equal(expected, actual);
    }

    // T38: missing value renders the placeholder "--" under both cultures.
    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("en-US")]
    public void ValueFormatter_MissingValueShowsPlaceholder(string culture)
    {
        var actual = WithCulture(culture, () => ValueFormatter.Format(null, 1, null, false, false));
        Assert.Equal("--", actual);
    }

    // T38 (sec 3.12 rulings): -0 prints "0", not "-0" (decimals 0, value -0.4 rounds to -0).
    [Fact]
    public void ValueFormatter_NegativeZeroAfterRoundingPrintsZero()
    {
        var actual = WithCulture("en-US", () => ValueFormatter.Format(-0.4, 0, null, false, false));
        Assert.Equal("0", actual);
    }

    // T38 (sec 3.12 rulings): fahrenheit with showUnit appends the "°F" suffix.
    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("en-US")]
    public void ValueFormatter_FahrenheitShowUnitAppendsDegreeF(string culture)
    {
        var actual = WithCulture(culture, () => ValueFormatter.Format(100, 0, null, true, true));
        Assert.Equal("212°F", actual);
    }

    // T38 (sec 3.12 rulings): decimals null means 0 decimals until S06 defines defaults.
    [Theory]
    [InlineData("cs-CZ")]
    [InlineData("en-US")]
    public void ValueFormatter_NullDecimalsMeansZeroDecimals(string culture)
    {
        var actual = WithCulture(culture, () => ValueFormatter.Format(45.678, null, null, false, false));
        Assert.Equal("46", actual);
    }

    // T39: date and time tokens for 2026-03-05 14:07:09 (a Thursday).
    // The weekday name follows the culture passed in (app language); en-US is used here.
    public static IEnumerable<object[]> DateCases()
    {
        yield return new object[] { "yyyy-MM-dd", "2026-03-05" };
        yield return new object[] { "HH:mm:ss", "14:07:09" };
        yield return new object[] { "hh:mm tt", "02:07 PM" };
        yield return new object[] { "d.M.", "5.3." };
        yield return new object[] { "'Day' dddd", "Day Thursday" };
        yield return new object[] { "dddd", "Thursday" };
    }

    [Theory]
    [MemberData(nameof(DateCases))]
    public void DateFormatter_FormatsPatternWithEnglishNamesRegardlessOfCurrentCulture(string pattern, string expected)
    {
        var t = new DateTime(2026, 3, 5, 14, 7, 9, DateTimeKind.Local);
        var enUs = new CultureInfo("en-US");

        var actual = WithCulture("cs-CZ", () => DateFormatter.Format(pattern, t, enUs));
        Assert.Equal(expected, actual);
    }
}
