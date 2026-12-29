// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S07 sec 4 (date/time) and sec 2/5 T30 (weather units) seams.

using System;
using System.Globalization;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Weather;

// Clock seam. Tests use a fake clock; the app uses the system clock.
public interface IWallClock
{
    DateTimeOffset Now { get; }
}

// UI language names (S10). Fake packs in tests.
public interface ILanguagePack
{
    // dayOfWeek 0..6, Sunday = 0 (S07 sec 4 `w`).
    string DayName(int dayOfWeek);

    // month 1..12.
    string MonthName(int month);
}

public sealed class DateTimeService
{
    private readonly IWallClock _clock;
    private readonly TimeZoneInfo _zone;

    // timeZone: IANA or Windows id; null, empty or invalid = system local zone.
    public DateTimeService(IWallClock clock, string? timeZone)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _zone = TimeZoneInfo.Local;
        if (!string.IsNullOrWhiteSpace(timeZone))
        {
            try { _zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone.Trim()); }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException) { }
        }
    }

    // One frame: formats clock.Now in the configured zone. Empty pattern = HH:mm:ss.
    // pack null = invariant English names.
    public string Render(string pattern, ILanguagePack? pack)
    {
        if (string.IsNullOrEmpty(pattern)) pattern = "HH:mm:ss";
        DateTime local = TimeZoneInfo.ConvertTime(_clock.Now, _zone).DateTime;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        if (pack is not null)
        {
            var months = new string[13];
            for (int m = 1; m <= 12; m++) months[m - 1] = pack.MonthName(m);
            months[12] = string.Empty;
            var days = new string[7];
            for (int d = 0; d < 7; d++) days[d] = pack.DayName(d);
            culture.DateTimeFormat.MonthNames = months;
            culture.DateTimeFormat.DayNames = days;
        }
        return DateFormatter.Format(pattern, local, culture);
    }
}

// S07 sec 5 T30: element flag wins over the global units setting for weather temperature.
public static class WeatherDisplayUnits
{
    public static bool UseFahrenheit(bool elementFahrenheit, string globalUnits) =>
        elementFahrenheit || string.Equals(globalUnits, "imperial", StringComparison.OrdinalIgnoreCase);
}
