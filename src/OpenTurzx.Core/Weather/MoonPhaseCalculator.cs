// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;

namespace OpenTurzx.Core.Weather;

public sealed record MoonPhaseInfo(
    double PhaseFraction,   // 0.0 (New) .. 0.5 (Full) .. <1.0
    double AgeDays,         // 0.0 .. 29.53
    int IlluminationPct,    // 0 .. 100
    int Phase8,             // 0..7 (8 standard phase names)
    int SpriteIndex,        // 0..30 (31-frame lunar cycle sprite index)
    string PhaseKey,        // e.g. "new", "waxing_crescent", ...
    string DefaultName);    // English fallback name

// Pure astronomical lunar phase calculation (synodic month = 29.53058867 days, 0 extra API calls, works offline).
public static class MoonPhaseCalculator
{
    public const double SynodicMonth = 29.53058867;
    // Reference known New Moon: 2000-01-06 18:14:00 UTC (J2000 lunar epoch).
    private static readonly DateTimeOffset RefNewMoonUtc = new(2000, 1, 6, 18, 14, 0, TimeSpan.Zero);

    private static readonly (string Key, string Name)[] PhaseNames =
    {
        ("new", "New Moon"),
        ("waxing_crescent", "Waxing Crescent"),
        ("first_quarter", "First Quarter"),
        ("waxing_gibbous", "Waxing Gibbous"),
        ("full", "Full Moon"),
        ("waning_gibbous", "Waning Gibbous"),
        ("last_quarter", "Last Quarter"),
        ("waning_crescent", "Waning Crescent"),
    };

    public static MoonPhaseInfo FromUtc(DateTimeOffset utcNow)
    {
        double days = (utcNow - RefNewMoonUtc).TotalDays;
        double age = days % SynodicMonth;
        if (age < 0) age += SynodicMonth;
        return FromAgeDays(age);
    }

    public static MoonPhaseInfo FromAgeDays(double ageDays)
    {
        double age = ageDays % SynodicMonth;
        if (age < 0) age += SynodicMonth;
        double frac = age / SynodicMonth; // [0, 1)
        int illum = Math.Clamp((int)Math.Round((1.0 - Math.Cos(2.0 * Math.PI * frac)) * 50.0, MidpointRounding.AwayFromZero), 0, 100);
        int p8 = ((int)Math.Floor((frac + 0.0625) * 8.0)) % 8;
        int sprite = Math.Clamp((int)Math.Round(frac * 30.0, MidpointRounding.AwayFromZero), 0, 30);
        var (key, name) = PhaseNames[p8];
        return new MoonPhaseInfo(frac, Math.Round(age, 1, MidpointRounding.AwayFromZero), illum, p8, sprite, key, name);
    }
}
