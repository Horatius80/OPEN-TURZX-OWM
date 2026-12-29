// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;

namespace OpenTurzx.Core.Video;

public sealed class FfmpegProgressParser
{
    private const string DurationKey = "Duration:";
    private const string TimeKey = "time=";

    private bool _durationSeen;
    private long _durationTicks;
    private bool _hasLast;
    private double _last;

    public bool HasDuration => _durationTicks > 0;

    public bool TryFeed(string? text, out double percent)
    {
        bool reported = false;
        if (!string.IsNullOrEmpty(text))
        {
            foreach (var segment in text.Split('\r', '\n'))
                if (FeedSegment(segment)) reported = true;
        }
        percent = _hasLast ? _last : 0;
        return reported;
    }

    private bool FeedSegment(string segment)
    {
        if (!_durationSeen)
        {
            var trimmed = segment.TrimStart();
            if (trimmed.StartsWith(DurationKey, StringComparison.Ordinal))
            {
                _durationSeen = true;
                if (TryParseClock(Token(trimmed, DurationKey.Length), out var d)) _durationTicks = d.Ticks;
                return false;
            }
        }
        if (_durationTicks <= 0) return false;
        int at = LastTimeToken(segment);
        if (at < 0) return false;
        if (!TryParseClock(Token(segment, at + TimeKey.Length), out var elapsed)) return false;
        double pct = (double)elapsed.Ticks / _durationTicks * 100.0;
        if (pct > 100.0) pct = 100.0;
        if (_hasLast && pct <= _last) return false;
        _hasLast = true;
        _last = pct;
        return true;
    }

    private static int LastTimeToken(string s)
    {
        for (int i = s.Length - TimeKey.Length; i >= 0; i--)
        {
            if (string.CompareOrdinal(s, i, TimeKey, 0, TimeKey.Length) == 0
                && (i == 0 || char.IsWhiteSpace(s[i - 1]))) return i;
        }
        return -1;
    }

    private static string Token(string s, int start)
    {
        while (start < s.Length && char.IsWhiteSpace(s[start])) start++;
        int end = start;
        while (end < s.Length && !char.IsWhiteSpace(s[end]) && s[end] != ',') end++;
        return s.Substring(start, end - start);
    }

    public static bool TryParseClock(string? value, out TimeSpan clock)
    {
        clock = TimeSpan.Zero;
        if (string.IsNullOrEmpty(value)) return false;
        int c1 = value.IndexOf(':');
        if (c1 < 1) return false;
        int c2 = value.IndexOf(':', c1 + 1);
        if (c2 != c1 + 3) return false;
        if (!Digits(value, 0, c1, out long h)) return false;
        if (!Digits(value, c1 + 1, 2, out long m) || m > 59) return false;
        int sStart = c2 + 1;
        if (!Digits(value, sStart, 2, out long s) || s > 59) return false;
        long fracTicks = 0;
        int end = sStart + 2;
        if (end < value.Length)
        {
            if (value[end] != '.') return false;
            int fl = value.Length - end - 1;
            if (fl < 1 || fl > 9) return false;
            for (int i = 0; i < 7; i++)
            {
                int d = i < fl ? value[end + 1 + i] - '0' : 0;
                if (d < 0 || d > 9) return false;
                fracTicks = fracTicks * 10 + d;
            }
            for (int i = 7; i < fl; i++)
                if (value[end + 1 + i] < '0' || value[end + 1 + i] > '9') return false;
        }
        clock = new TimeSpan(((h * 60 + m) * 60 + s) * TimeSpan.TicksPerSecond + fracTicks);
        return true;
    }

    private static bool Digits(string v, int start, int len, out long result)
    {
        result = 0;
        if (len < 1 || start + len > v.Length) return false;
        for (int i = start; i < start + len; i++)
        {
            char ch = v[i];
            if (ch < '0' || ch > '9') return false;
            result = result * 10 + (ch - '0');
        }
        return true;
    }
}
