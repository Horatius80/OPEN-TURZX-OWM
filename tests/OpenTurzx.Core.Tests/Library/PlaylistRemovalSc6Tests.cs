// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using System.Reflection;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S08 sec 4.5 SCOPE4 / S09 SC-6: no theme playlist. RED until the library surface loses ThemeOrder and loop/random/cycle members.
public sealed class PlaylistRemovalSc6Tests
{
    private static readonly string[] PlaylistWords = { "Loop", "Random", "Cycle", "Order" };

    [Fact]
    public void A45_ThemeLibrary_ExposesNoLoopRandomCycleOrOrderMembers()
    {
        MemberInfo[] members = typeof(OpenTurzx.Core.Library.ThemeLibrary).GetMembers(
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);
        Assert.NotEmpty(members);
        var offending = members.Select(m => m.Name)
            .Where(n => PlaylistWords.Any(w => n.Contains(w, System.StringComparison.Ordinal)))
            .Distinct().ToList();
        Assert.True(offending.Count == 0, "playlist members still present: " + string.Join(", ", offending));
    }
}
