// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T318: opacity boxes show/accept 0..100 percent, stored as 0..255 byte (R4c A-126..129).
public class PropertyFieldSpecOpacityTests
{
    [Theory]
    [InlineData("0", "0")]
    [InlineData("255", "100")]
    [InlineData("128", "50")]
    [InlineData("127", "50")]
    [InlineData("1", "0")]
    [InlineData("3", "1")]
    [InlineData("", "")]
    [InlineData("abc", "abc")]
    public void ToPercent_maps_byte_to_percent(string stored, string expected)
        => Assert.Equal(expected, PropertyFieldSpec.ToPercent(stored));

    [Theory]
    [InlineData("0", "0")]
    [InlineData("100", "255")]
    [InlineData("50", "128")]
    [InlineData("1", "3")]
    [InlineData("150", "255")]
    [InlineData("-5", "0")]
    public void OpacityFromPercent_maps_percent_to_byte(string text, string expected)
        => Assert.Equal(expected, PropertyFieldSpec.OpacityFromPercent(text));

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    public void OpacityFromPercent_invalid_is_null(string text)
        => Assert.Null(PropertyFieldSpec.OpacityFromPercent(text));

    [Fact]
    public void Percent_roundtrip_has_no_drift()
    {
        for (int p = 0; p <= 100; p++)
            Assert.Equal(p.ToString(), PropertyFieldSpec.ToPercent(PropertyFieldSpec.OpacityFromPercent(p.ToString())!));
    }

    [Fact]
    public void Stored_byte_is_stable_after_one_edit()
    {
        for (int s = 0; s <= 255; s++)
        {
            string s1 = PropertyFieldSpec.OpacityFromPercent(PropertyFieldSpec.ToPercent(s.ToString()))!;
            string s2 = PropertyFieldSpec.OpacityFromPercent(PropertyFieldSpec.ToPercent(s1))!;
            Assert.Equal(s1, s2);
        }
    }

    [Theory]
    [InlineData("alpha", true)]
    [InlineData("fillAlpha", true)]
    [InlineData("trackAlpha", true)]
    [InlineData("x", false)]
    [InlineData("rotation", false)]
    [InlineData("borderWidth", false)]
    public void IsOpacity_names(string name, bool expected)
        => Assert.Equal(expected, PropertyFieldSpec.IsOpacity(name));
}
