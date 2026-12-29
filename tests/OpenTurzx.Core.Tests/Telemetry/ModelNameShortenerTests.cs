// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S22 (docs/specs/S22-short-component-names.md) sec 4: pure shortener under test is
// OpenTurzx.Core.Telemetry.ModelNameShortener.Shorten(string) -> string (Short names mode, info.shortNames=true).
// Rules: drop Core, GeForce, Radeon, Processor, Graphics, (R), (TM), "<n>-Core", "@ <x>GHz"; '-' between series and number -> space.
// Keep vendor, series and model ("Ryzen 7" stays, "Arc" stays).
public sealed class ModelNameShortenerTests
{
    [Theory]
    [InlineData("Intel Core i5-12400", "Intel i5 12400")]
    [InlineData("Intel Core i9-14900K", "Intel i9 14900K")]
    [InlineData("AMD Ryzen 7 7700", "AMD Ryzen 7 7700")]
    [InlineData("AMD Ryzen 9 9950X 16-Core Processor", "AMD Ryzen 9 9950X")]
    [InlineData("AMD Radeon RX 7600", "AMD RX 7600")]
    [InlineData("NVIDIA GeForce RTX 4080 SUPER", "NVIDIA RTX 4080 SUPER")]
    [InlineData("Intel Arc A770", "Intel Arc A770")]
    [InlineData("Intel(R) UHD Graphics 770", "Intel UHD 770")]
    [InlineData("AMD Radeon(TM) Graphics", "AMD Radeon Graphics")]
    [InlineData("Intel Core Ultra 7 155H", "Intel Ultra 7 155H")]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400", "Intel i5 12400")]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13900K", "Intel i9 13900K")]
    [InlineData("11th Gen Intel(R) Core(TM) i7-11700K @ 3.60GHz", "Intel i7 11700K")]
    public void Shorten_RealNames_MatchSpecTable(string longName, string expected)
    {
        var actual = ModelNameShortener.Shorten(longName);

        Assert.NotNull(actual);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Intel Core i5-12400")]
    [InlineData("NVIDIA GeForce RTX 4080 SUPER")]
    [InlineData("AMD Ryzen 9 9950X 16-Core Processor")]
    public void Shorten_Output_HasNoDroppedWords_AndNoLineBreak(string longName)
    {
        var actual = ModelNameShortener.Shorten(longName);

        Assert.DoesNotContain('\n', actual);
        Assert.DoesNotContain("Core ", actual + " ");
        Assert.DoesNotContain("GeForce", actual);
        Assert.DoesNotContain("Processor", actual);
        Assert.DoesNotContain("(R)", actual);
        Assert.DoesNotContain("(TM)", actual);
    }
}
