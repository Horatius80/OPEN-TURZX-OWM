// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;

namespace OpenTurzx.Core.Library;

// S08 sec 4.5 SCOPE4 / A44: devices[].randomThemeAtStart.
// RED: throwing stub. Compile-only seam so the A44 tests build and fail by exception.

public sealed record StartThemeCandidate(string ThemeId, int Width, int Height, bool IsValid);

public sealed class RandomThemeAtStartPicker
{
    private readonly Random _rng;

    public RandomThemeAtStartPicker(Random rng)
    {
        _rng = rng ?? throw new ArgumentNullException(nameof(rng));
    }

    // Fit rule (S09 Thm.Filter.Fits as cited by the task): canvas == buffer or canvas == transpose(buffer).
    public static bool Fits(int canvasWidth, int canvasHeight, int bufferWidth, int bufferHeight)
    {
        return (canvasWidth == bufferWidth && canvasHeight == bufferHeight)
            || (canvasWidth == bufferHeight && canvasHeight == bufferWidth);
    }

    // Uniform pick among valid fitting themes, excluding currentThemeId when more than one candidate.
    // No candidate -> returns currentThemeId.
    public string? Pick(string? currentThemeId, IReadOnlyList<StartThemeCandidate> themes, int bufferWidth, int bufferHeight)
    {
        var all = new List<string>();
        foreach (var t in themes)
            if (t.IsValid && Fits(t.Width, t.Height, bufferWidth, bufferHeight)) all.Add(t.ThemeId);
        if (all.Count == 0) return currentThemeId;
        var pool = all;
        if (all.Count > 1)
        {
            pool = all.FindAll(id => !string.Equals(id, currentThemeId, StringComparison.Ordinal));
            if (pool.Count == 0) pool = all;
        }
        return pool[_rng.Next(pool.Count)];
    }
}

// Once per app start per device, at its first connect. Manual Apply is never overridden.
public sealed class RandomThemeAtStartCoordinator
{
    private readonly RandomThemeAtStartPicker _picker;
    private readonly Action<string, string> _writeActiveThemeId;
    private readonly HashSet<string> _done = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public RandomThemeAtStartCoordinator(RandomThemeAtStartPicker picker, Action<string, string> writeActiveThemeId)
    {
        _picker = picker ?? throw new ArgumentNullException(nameof(picker));
        _writeActiveThemeId = writeActiveThemeId ?? throw new ArgumentNullException(nameof(writeActiveThemeId));
    }

    // Returns the activeThemeId that applies to the device after this connect.
    // randomThemeAtStart false -> returns activeThemeId unchanged, no write.
    public string? OnDeviceConnected(
        string deviceId,
        bool randomThemeAtStart,
        string? activeThemeId,
        IReadOnlyList<StartThemeCandidate> themes,
        int bufferWidth,
        int bufferHeight)
    {
        if (!randomThemeAtStart) return activeThemeId;
        lock (_gate)
        {
            if (!_done.Add(deviceId)) return activeThemeId;
        }
        string? pick = _picker.Pick(activeThemeId, themes, bufferWidth, bufferHeight);
        if (pick is null || string.Equals(pick, activeThemeId, StringComparison.Ordinal)) return activeThemeId;
        _writeActiveThemeId(deviceId, pick);
        return pick;
    }

    // A manual Apply after the pick: the coordinator must not override it.
    public void NotifyManualApply(string deviceId, string themeId)
    {
        lock (_gate) { _done.Add(deviceId); }
    }
}
