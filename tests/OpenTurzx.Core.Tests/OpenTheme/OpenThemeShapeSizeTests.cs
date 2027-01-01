// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// T1322 (R5-A2): bar and chart sizes below 0 or above 8192 are E-RANGE; 0 still loads and draws nothing.
public class OpenThemeShapeSizeTests
{
    private static OpenThemeDocument Load(string kind, string name, int value)
    {
        string json = "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[{\"kind\":\""
            + kind + "\",\"binding\":{\"key\":\"k.test\"},\"" + name + "\":" + value + "}]}";
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream s = zip.CreateEntry("theme.json").Open();
            s.Write(Encoding.UTF8.GetBytes(json));
        }
        ms.Position = 0;
        return OpenThemeLoader.Load(ms);
    }

    [Theory]
    [InlineData("bar", "length", -1)]
    [InlineData("bar", "length", 8193)]
    [InlineData("bar", "length", int.MaxValue)]
    [InlineData("bar", "thickness", -1)]
    [InlineData("bar", "thickness", 8193)]
    [InlineData("chart", "width", -1)]
    [InlineData("chart", "width", 8193)]
    [InlineData("chart", "height", -1)]
    [InlineData("chart", "height", int.MaxValue)]
    public void Load_SizeOutsideRange_IsRefused(string kind, string name, int value)
    {
        OpenThemeLoadException ex = Assert.Throws<OpenThemeLoadException>(() => Load(kind, name, value));

        Assert.Equal("E-RANGE", ex.Code);
        Assert.Equal("$.elements[0]." + name, ex.Path);
    }

    [Theory]
    [InlineData("bar", "length", 0)]
    [InlineData("bar", "length", 8192)]
    [InlineData("bar", "thickness", 0)]
    [InlineData("bar", "thickness", 8192)]
    [InlineData("chart", "width", 0)]
    [InlineData("chart", "width", 8192)]
    [InlineData("chart", "height", 0)]
    [InlineData("chart", "height", 8192)]
    public void Load_SizeOnTheLimits_IsKept(string kind, string name, int value)
    {
        OpenElement element = Load(kind, name, value).Elements[0];

        int actual = element switch
        {
            OpenBarElement bar => name == "length" ? bar.Length : bar.Thickness,
            OpenChartElement chart => name == "width" ? chart.Width : chart.Height,
            _ => -1,
        };
        Assert.Equal(value, actual);
    }
}
