// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Library;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S08 sec 4.5 SCOPE4 + test A44: devices[].randomThemeAtStart (default false).
// When true: once per app start at the first connect of that device, pick uniformly among valid library
// themes that fit the device buffer (canvas == buffer or transpose), excluding the current theme when more than
// one candidate; write the choice to activeThemeId. No candidate -> keep activeThemeId. Reconnect/hot-plug in the
// same run does not re-pick. A manual Apply after the pick is never overridden.
// RED: RandomThemeAtStartPicker / RandomThemeAtStartCoordinator are throwing stubs.
public sealed class RandomThemeAtStartTests
{
    private const int BufW = 960;
    private const int BufH = 320;
    private const int SeedCount = 200;

    private static StartThemeCandidate Theme(string id, int w, int h, bool valid = true) =>
        new(id, w, h, valid);

    // Valid fitting themes: "fitA" (same orientation), "fitB" (transposed), "fitC" (same orientation).
    // Misfit: "misfit" (640x480). Invalid: "broken" (fits size, but theme.json did not load).
    private static List<StartThemeCandidate> MixedLibrary() => new()
    {
        Theme("fitA", 960, 320),
        Theme("fitB", 320, 960),
        Theme("misfit", 640, 480),
        Theme("broken", 960, 320, valid: false),
        Theme("fitC", 960, 320),
    };

    private static readonly HashSet<string> FittingValidIds = new(StringComparer.Ordinal) { "fitA", "fitB", "fitC" };

    // A44 fit rule: canvas equal to buffer or to its transpose.
    [Fact]
    public void A44_fit_rule_is_canvas_equal_or_transposed_buffer()
    {
        Assert.True(RandomThemeAtStartPicker.Fits(960, 320, 960, 320));
        Assert.True(RandomThemeAtStartPicker.Fits(960, 320, 320, 960));
        Assert.False(RandomThemeAtStartPicker.Fits(640, 480, 960, 320));
        Assert.False(RandomThemeAtStartPicker.Fits(960, 321, 960, 320));
    }

    // A44 false: activeThemeId unchanged, nothing written.
    [Fact]
    public void A44_false_keeps_activeThemeId()
    {
        var writes = new List<(string Dev, string Theme)>();
        var coord = new RandomThemeAtStartCoordinator(
            new RandomThemeAtStartPicker(new Random(1)), (d, t) => writes.Add((d, t)));

        string? result = coord.OnDeviceConnected("DEV-1", false, "cur", MixedLibrary(), BufW, BufH);

        Assert.Equal("cur", result);
        Assert.Empty(writes);
    }

    // A44 true: only valid fitting themes (same or transposed orientation) are ever picked.
    [Fact]
    public void A44_true_picks_only_valid_fitting_themes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int seed = 1; seed <= SeedCount; seed++)
        {
            var picker = new RandomThemeAtStartPicker(new Random(seed));
            string? pick = picker.Pick("cur", MixedLibrary(), BufW, BufH);
            Assert.NotNull(pick);
            Assert.Contains(pick!, FittingValidIds);
            seen.Add(pick!);
        }
        Assert.True(seen.Count > 1, "expected more than one fitting theme over the seeds");
    }

    // A44 true: the current theme is excluded when more than one candidate exists.
    [Fact]
    public void A44_true_excludes_current_theme_when_more_than_one_candidate()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int seed = 1; seed <= SeedCount; seed++)
        {
            var picker = new RandomThemeAtStartPicker(new Random(seed));
            string? pick = picker.Pick("fitA", MixedLibrary(), BufW, BufH);
            Assert.NotNull(pick);
            Assert.NotEqual("fitA", pick);
            seen.Add(pick!);
        }
        Assert.Equal(new[] { "fitB", "fitC" }, seen.OrderBy(s => s, StringComparer.Ordinal).ToArray());
    }

    // A44 once per run: first connect picks; reconnect and hot-plug of the same device do not re-pick.
    // A second device still gets its own first-connect pick.
    [Fact]
    public void A44_once_per_run_reconnect_and_hotplug_do_not_repick()
    {
        var writes = new List<(string Dev, string Theme)>();
        var coord = new RandomThemeAtStartCoordinator(
            new RandomThemeAtStartPicker(new Random(7)), (d, t) => writes.Add((d, t)));

        string? first = coord.OnDeviceConnected("DEV-1", true, "cur", MixedLibrary(), BufW, BufH);
        Assert.NotNull(first);
        Assert.Single(writes);

        string? reconnect = coord.OnDeviceConnected("DEV-1", true, first, MixedLibrary(), BufW, BufH);
        string? hotplug = coord.OnDeviceConnected("DEV-1", true, first, MixedLibrary(), BufW, BufH);
        Assert.Equal(first, reconnect);
        Assert.Equal(first, hotplug);
        Assert.Single(writes);

        string? other = coord.OnDeviceConnected("DEV-2", true, "cur", MixedLibrary(), BufW, BufH);
        Assert.NotNull(other);
        Assert.Equal(2, writes.Count);
        Assert.Equal("DEV-2", writes[1].Dev);
    }

    // A44 no candidate: keep activeThemeId (picker returns current; coordinator writes nothing).
    [Fact]
    public void A44_no_candidate_keeps_current()
    {
        var none = new List<StartThemeCandidate>
        {
            Theme("misfit", 640, 480),
            Theme("broken", 960, 320, valid: false),
        };
        var writes = new List<(string Dev, string Theme)>();
        var picker = new RandomThemeAtStartPicker(new Random(3));
        var coord = new RandomThemeAtStartCoordinator(picker, (d, t) => writes.Add((d, t)));

        string? picked = picker.Pick("cur", none, BufW, BufH);
        string? result = coord.OnDeviceConnected("DEV-1", true, "cur", none, BufW, BufH);

        Assert.Equal("cur", picked);
        Assert.Equal("cur", result);
        Assert.Empty(writes);
    }

    // A44: a manual Apply made after the pick is never overridden by later connects.
    [Fact]
    public void A44_manual_apply_after_pick_is_not_overridden()
    {
        var writes = new List<(string Dev, string Theme)>();
        var coord = new RandomThemeAtStartCoordinator(
            new RandomThemeAtStartPicker(new Random(11)), (d, t) => writes.Add((d, t)));

        string? picked = coord.OnDeviceConnected("DEV-1", true, "cur", MixedLibrary(), BufW, BufH);
        Assert.NotNull(picked);
        Assert.Single(writes);

        coord.NotifyManualApply("DEV-1", "misfit");
        string? after = coord.OnDeviceConnected("DEV-1", true, "misfit", MixedLibrary(), BufW, BufH);

        Assert.Equal("misfit", after);
        Assert.Single(writes);
    }

    // A44: the choice is written to activeThemeId for that device and is the returned value.
    [Fact]
    public void A44_choice_is_written_to_activeThemeId()
    {
        var writes = new List<(string Dev, string Theme)>();
        var coord = new RandomThemeAtStartCoordinator(
            new RandomThemeAtStartPicker(new Random(5)), (d, t) => writes.Add((d, t)));

        string? result = coord.OnDeviceConnected("DEV-9", true, "cur", MixedLibrary(), BufW, BufH);

        Assert.Single(writes);
        Assert.Equal("DEV-9", writes[0].Dev);
        Assert.Contains(writes[0].Theme, FittingValidIds);
        Assert.Equal(writes[0].Theme, result);
    }
}
