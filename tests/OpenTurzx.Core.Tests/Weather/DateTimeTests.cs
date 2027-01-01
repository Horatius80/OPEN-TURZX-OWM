// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S07 sec 5 acceptance tests T24-T30. Fake clock, fake language packs, fixed instants. No system clock.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

public sealed class DateTimeTests
{
    // T24 fixed instant: Saturday 2026-03-07 15:04:05.123. Zone UTC so local == this value.
    private static readonly DateTimeOffset Instant = new(2026, 3, 7, 15, 4, 5, 123, TimeSpan.Zero);

    // ---- T24: pattern language at a fixed instant ----

    [Theory]
    [InlineData("yyyy-MM-dd", "2026-03-07")]
    [InlineData("d. M. yyyy", "7. 3. 2026")]
    [InlineData("HH:mm:ss", "15:04:05")]
    [InlineData("hh:mm tt", "03:04 PM")]
    [InlineData("h:m", "3:4")]
    [InlineData("yy", "26")]
    [InlineData("MMM", "Mar")]
    [InlineData("MMMM", "March")]
    [InlineData("ddd", "Sat")]
    [InlineData("dddd", "Saturday")]
    [InlineData("w", "6")]
    [InlineData("fff", "123")]
    [InlineData("'Day' dddd", "Day Saturday")]
    [InlineData("MM", "03")]
    [InlineData("mm", "04")]
    public void T24_FixedInstant_PatternTokens_MatchSpec(string pattern, string expected)
    {
        Assert.Equal(expected, new DateTimeService(new FakeClock(Instant), "UTC").Render(pattern, null));
    }

    // ---- T25: legacy rows (S07 sec 4 table) at the same instant match S06 T32 strings ----

    [Theory]
    [InlineData("yyyy-MM-dd", "2026-03-07")]   // DATE Y-M-D (default)
    [InlineData("dd.MM.yyyy", "07.03.2026")]   // DATE D.M.Y
    [InlineData("hh:mm tt", "03:04 PM")]       // TIME h:m_ap
    [InlineData("HH:mm:ss", "15:04:05")]       // TIME h:m:s (default)
    [InlineData("w", "6")]                     // DAY Num
    [InlineData("ddd", "Sat")]                 // DAY Day_en
    [InlineData("MMM", "Mar")]                 // DATE M_en
    public void T25_LegacyRows_MatchS06T32Strings(string pattern, string expected)
    {
        Assert.Equal(expected, new DateTimeService(new FakeClock(Instant), "UTC").Render(pattern, null));
    }

    // ---- T26: UI language names from a fake pack ----

    [Theory]
    [InlineData("cs", "sobota", "březen")]
    [InlineData("de", "Samstag", "März")]
    [InlineData("fr", "samedi", "mars")]
    [InlineData("ja", "土曜日", "3月")]
    [InlineData("zh", "星期六", "三月")]
    public void T26_UiLanguagePack_SuppliesDddddAndMmmm(string lang, string dayName, string monthName)
    {
        var pack = new FakeLanguagePack(lang, dayName, monthName);
        var service = new DateTimeService(new FakeClock(Instant), "UTC");

        Assert.Equal(dayName, service.Render("dddd", pack));
        Assert.Equal(monthName, service.Render("MMMM", pack));
    }

    [Fact]
    public void T26_NoPack_UsesInvariantEnglishNames()
    {
        var service = new DateTimeService(new FakeClock(Instant), "UTC");

        Assert.Equal("Saturday", service.Render("dddd", null));
        Assert.Equal("March", service.Render("MMMM", null));
    }

    [Fact]
    public void T26_EnglishSub_StaysEnglish_WhenPackIsPresent()
    {
        // *_en subs map to ddd/MMM under invariant English; a UI pack must not change them.
        var pack = new FakeLanguagePack("cs", "sobota", "březen");
        var service = new DateTimeService(new FakeClock(Instant), "UTC");

        Assert.Equal("Sat", service.Render("ddd", null));
        Assert.Equal("Mar", service.Render("MMM", null));
        Assert.Equal("Saturday", service.Render("dddd", null));
    }

    [Fact]
    public void T26_DigitsAreAscii_UnderArabicCulture()
    {
        WithCulture("ar-SA", () =>
            Assert.Equal("2026-03-07 15:04:05", new DateTimeService(new FakeClock(Instant), "UTC").Render("yyyy-MM-dd HH:mm:ss", null)));
    }

    [Fact]
    public void T26_Tt_IsEnglishAmPm_WithoutPackMarkers()
    {
        Assert.Equal("PM", new DateTimeService(new FakeClock(Instant), "UTC").Render("tt", null));
    }

    [Fact]
    public void T26_UnknownChars_AreLiteral()
    {
        Assert.Equal("2026/xq#", new DateTimeService(new FakeClock(Instant), "UTC").Render("yyyy/xq#", null));
    }

    [Fact]
    public void T26_UnterminatedQuote_RunsToEnd()
    {
        Assert.Equal("15abc", new DateTimeService(new FakeClock(Instant), "UTC").Render("HH'abc", null));
    }

    // ---- T27: 12 h tokens, independent of system 12/24 h setting ----

    [Theory]
    [InlineData(0, 30, "12 AM")]
    [InlineData(12, 0, "12 PM")]
    [InlineData(23, 59, "11 PM")]
    public void T27_TwelveHour_MidnightNoonAndLateEvening(int hour, int minute, string expected)
    {
        var now = new DateTimeOffset(2026, 3, 7, hour, minute, 0, TimeSpan.Zero);

        Assert.Equal(expected, new DateTimeService(new FakeClock(now), "UTC").Render("hh tt", null));
    }

    [Fact]
    public void T27_TokenSetDecidesHourFormat_NotSystemCulture()
    {
        var now = new DateTimeOffset(2026, 3, 7, 0, 30, 0, TimeSpan.Zero);
        var service = new DateTimeService(new FakeClock(now), "UTC");

        // de-DE uses a 24 h short time, en-US a 12 h one. Output must be identical under both.
        WithCulture("de-DE", () =>
        {
            Assert.Equal("12:30 AM", service.Render("hh:mm tt", null));
            Assert.Equal("00:30", service.Render("HH:mm", null));
        });
        WithCulture("en-US", () =>
        {
            Assert.Equal("12:30 AM", service.Render("hh:mm tt", null));
            Assert.Equal("00:30", service.Render("HH:mm", null));
        });
    }

    // ---- T28: fake clock timing, zones, DST ----

    [Fact]
    public void T28_SecondsPattern_ChangesWithin50msAfterEachSecond()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 3, 7, 15, 4, 59, 990, TimeSpan.Zero));
        var service = new DateTimeService(clock, "UTC");
        Assert.Equal("15:04:59", service.Render("HH:mm:ss", null));

        clock.Now = clock.Now.AddMilliseconds(50); // 15:05:00.040
        Assert.Equal("15:05:00", service.Render("HH:mm:ss", null));
    }

    [Fact]
    public void T28_MinutePattern_UnchangedUntilMinuteBoundary()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 3, 7, 15, 4, 59, 0, TimeSpan.Zero));
        var service = new DateTimeService(clock, "UTC");
        Assert.Equal("15:04", service.Render("HH:mm", null));

        clock.Now = new DateTimeOffset(2026, 3, 7, 15, 4, 59, 900, TimeSpan.Zero);
        Assert.Equal("15:04", service.Render("HH:mm", null));

        clock.Now = new DateTimeOffset(2026, 3, 7, 15, 5, 0, 0, TimeSpan.Zero);
        Assert.Equal("15:05", service.Render("HH:mm", null));
    }

    [Fact]
    public void T28_DatePattern_ChangesAtLocalMidnight()
    {
        // Europe/Prague is UTC+1 on 2026-03-07: 23:00Z is local 00:00 on 03-08.
        var clock = new FakeClock(new DateTimeOffset(2026, 3, 7, 22, 59, 59, 999, TimeSpan.Zero));
        var service = new DateTimeService(clock, "Europe/Prague");
        Assert.Equal("07", service.Render("dd", null));

        clock.Now = new DateTimeOffset(2026, 3, 7, 23, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("08", service.Render("dd", null));
    }

    [Fact]
    public void T28_DstSpringForward_ShowsNewHourOnNextFrame()
    {
        // Europe/Prague 2026-03-29: 01:00Z is the jump from 02:00 CET to 03:00 CEST.
        var clock = new FakeClock(new DateTimeOffset(2026, 3, 29, 0, 59, 59, 990, TimeSpan.Zero));
        var service = new DateTimeService(clock, "Europe/Prague");
        Assert.Equal("01:59:59", service.Render("HH:mm:ss", null));

        clock.Now = new DateTimeOffset(2026, 3, 29, 1, 0, 0, 40, TimeSpan.Zero);
        Assert.Equal("03:00:00", service.Render("HH:mm:ss", null));
    }

    [Fact]
    public void T28_InvalidTimeZone_FallsBackToLocal()
    {
        var now = new DateTimeOffset(2026, 3, 7, 15, 4, 5, 0, TimeSpan.Zero);
        string expectedLocal = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local)
            .ToString("HH:mm:ss", CultureInfo.InvariantCulture);

        string invalid = new DateTimeService(new FakeClock(now), "Not/A_Zone").Render("HH:mm:ss", null);
        string nullZone = new DateTimeService(new FakeClock(now), null).Render("HH:mm:ss", null);

        Assert.Equal(expectedLocal, invalid);
        Assert.Equal(expectedLocal, nullZone);
    }

    // ---- T29: empty pattern ----

    [Fact]
    public void T29_EmptyPattern_IsHhMmSs()
    {
        Assert.Equal("15:04:05", new DateTimeService(new FakeClock(Instant), "UTC").Render(string.Empty, null));
    }

    // ---- T30: weather temperature units and placeholder ----

    [Fact]
    public void T30_FahrenheitValue_ConvertsAndSwapsUnit()
    {
        // 21 C -> 69.8 F, unit swapped to degree F.
        Assert.Equal("69.8°F", ValueFormatter.Format(21.0, 1, "°C", true, fahrenheit: true));
    }

    [Fact]
    public void T30_ElementFahrenheit_WithMetricGlobal_ShowsFahrenheit()
    {
        // 21 C reading + element Fahrenheit flag + global metric (fahrenheit: false) -> element flag wins.
        var reading = new WeatherReading(WeatherState.Ok, 21.0, 20.0, 18.0, 24.0, 55, 4.0, "SW", 3, 802, "Fog", "03d", "Prague");
        var element = new OpenWeatherElement { Id = "w1", Field = "temperature", Unit = "°F", Fahrenheit = true, Font = new OpenFont() };
        Assert.Equal("69.8°F", WeatherText.For(element, new FakeRenderData(reading), fahrenheit: false));
    }

    [Fact]
    public void T30_MissingWeatherValue_ShowsPlaceholder()
    {
        Assert.Equal("--", ValueFormatter.Format(null, 1, "°C", true, fahrenheit: true));
        Assert.Equal("--", ValueFormatter.Format(null, 1, "°C", true, fahrenheit: false));
    }

    // ---- helpers ----

    private static void WithCulture(string name, Action act)
    {
        CultureInfo previous = Thread.CurrentThread.CurrentCulture;
        Thread.CurrentThread.CurrentCulture = new CultureInfo(name);
        try
        {
            act();
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previous;
        }
    }

    private sealed class FakeClock : IWallClock
    {
        public FakeClock(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }
    }

    private sealed class FakeWeather(WeatherReading? r) : IWeatherRenderData
    {
        public WeatherReading? Current => r;
    }

    private sealed class FakeRenderData(WeatherReading? r) : IRenderData
    {
        public double? GetValue(string key) => null;
        public string? GetText(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
        public IWeatherRenderData? Weather => new FakeWeather(r);
    }

    private sealed class FakeLanguagePack : ILanguagePack
    {
        private readonly string _day;
        private readonly string _month;

        public FakeLanguagePack(string code, string day, string month)
        {
            Code = code;
            _day = day;
            _month = month;
        }

        public string Code { get; }

        // Fake: a single name per field, used for Saturday (6) and March (3) only.
        public string DayName(int dayOfWeek) => dayOfWeek == 6 ? _day : "?";

        public string MonthName(int month) => month == 3 ? _month : "?";
    }
}
