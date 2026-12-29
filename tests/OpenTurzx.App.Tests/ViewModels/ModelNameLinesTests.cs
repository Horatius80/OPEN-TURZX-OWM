// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

public class ModelNameLinesTests
{
    [Theory]
    [InlineData("AMD Ryzen 9 9950X 16-Core Processor", "AMD Ryzen 9 9950X", "16-Core Processor")]
    [InlineData("AMD Ryzen 7 7700", "AMD Ryzen 7", "7700")]
    [InlineData("Intel(R) Core(TM) i7-12700K CPU @ 3.60GHz", "Intel Core i7-12700K", "CPU @ 3.60GHz")]
    [InlineData("Intel(R) Core(TM) Ultra 9 285K", "Intel Core Ultra 9", "285K")]
    [InlineData("NVIDIA GeForce RTX 4080 SUPER 16GiB", "NVIDIA GeForce", "RTX 4080 SUPER 16GiB")]
    [InlineData("NVIDIA GeForce RTX 4080 SUPER", "NVIDIA GeForce", "RTX 4080 SUPER")]
    [InlineData("Nvidia RTX 4080 SUPER", "Nvidia", "RTX 4080 SUPER")]
    [InlineData("AMD Radeon RX 7900 XTX 24GiB", "AMD Radeon", "RX 7900 XTX 24GiB")]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "Intel Arc", "A770 Graphics")]
    [InlineData("Ryzen 7 5800X", "Ryzen 7", "5800X")]
    [InlineData("Foo", "Foo", "")]
    [InlineData("Some Unknown Thing", "Some Unknown Thing", "")]
    [InlineData("", "", "")]
    [InlineData(null, "", "")]
    public void Split_ReturnsVendorFamilyAndModel(string? input, string l1, string l2)
    {
        Assert.Equal((l1, l2), ModelNameLines.Split(input));
    }
}
