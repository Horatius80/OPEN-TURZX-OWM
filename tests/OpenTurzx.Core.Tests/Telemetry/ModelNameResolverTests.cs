// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S24 (docs/specs/S24-model-name-source.md) rules 1-2, Core part only.
// Under test: OpenTurzx.Core.Telemetry.ModelNameResolver.Resolve(string? detected, string? overrideText, bool shortNames) -> string?
// Rules: non-blank override -> override.Trim() (never shortened);
// else shortNames ? ModelNameShortener.Shorten(detected) : detected;
// null/blank detected with no override -> detected as-is.
public sealed class ModelNameResolverTests
{
    private const string DetectedCpu = "12th Gen Intel(R) Core(TM) i5-12400";

    [Fact]
    public void Resolve_OverrideWins_TrimmedAndNotShortened_WhenShortNamesOff()
    {
        var actual = ModelNameResolver.Resolve(DetectedCpu, "My CPU  ", false);

        Assert.Equal("My CPU", actual);
    }

    [Fact]
    public void Resolve_OverrideWins_TrimmedAndNotShortened_WhenShortNamesOn()
    {
        var actual = ModelNameResolver.Resolve(DetectedCpu, "My CPU  ", true);

        Assert.Equal("My CPU", actual);
    }

    [Fact]
    public void Resolve_OverrideWithShortNamesOn_StaysAsTyped()
    {
        const string typed = "Intel(R) Core(TM) i5 custom";

        var actual = ModelNameResolver.Resolve(DetectedCpu, typed, true);

        Assert.Equal(typed, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void Resolve_BlankOverride_FallsBackToAuto(string blank)
    {
        var actual = ModelNameResolver.Resolve(DetectedCpu, blank, true);

        Assert.Equal("Intel i5 12400", actual);
    }

    [Fact]
    public void Resolve_NoOverride_ShortNamesOn_ReturnsShortened()
    {
        var actual = ModelNameResolver.Resolve(DetectedCpu, null, true);

        Assert.Equal("Intel i5 12400", actual);
    }

    [Fact]
    public void Resolve_NoOverride_ShortNamesOff_ReturnsRawDetected()
    {
        var actual = ModelNameResolver.Resolve(DetectedCpu, null, false);

        Assert.Equal(DetectedCpu, actual);
    }

    [Fact]
    public void Resolve_NullDetected_NoOverride_ReturnsNull()
    {
        var actualOff = ModelNameResolver.Resolve(null, null, false);
        var actualOn = ModelNameResolver.Resolve(null, null, true);

        Assert.Null(actualOff);
        Assert.Null(actualOn);
    }
}
