// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Linq;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// T1266 (R4-A7, R4-A8, R4-A9): the loader clamps out-of-range timing values and warns about bad layer entries.
public class OpenThemeRangeT1266Tests
{
    private static OpenThemeDocument Load(string extra)
    {
        string json = """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[],""" + extra + "}";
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
    [InlineData("refreshMs", 0, 100)]
    [InlineData("refreshMs", 99, 100)]
    [InlineData("refreshMs", 60001, 60000)]
    [InlineData("refreshMs", int.MaxValue, 60000)]
    [InlineData("videoFrameRate", -1, 0)]
    [InlineData("videoFrameRate", 61, 60)]
    public void Load_ValueOutsideRange_IsClampedWithWarning(string name, int value, int expected)
    {
        OpenThemeDocument theme = Load("\"" + name + "\":" + value);

        Assert.Equal(expected, name == "refreshMs" ? theme.RefreshMs : theme.VideoFrameRate);
        OpenThemeWarning warning = Assert.Single(theme.Warnings, w => w.Code == "W-RANGE");
        Assert.Equal("$." + name, warning.Path);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(60000, 60)]
    public void Load_ValuesOnTheLimits_AreKeptWithoutWarning(int refresh, int rate)
    {
        OpenThemeDocument theme = Load("\"refreshMs\":" + refresh + ",\"videoFrameRate\":" + rate);

        Assert.Equal(refresh, theme.RefreshMs);
        Assert.Equal(rate, theme.VideoFrameRate);
        Assert.DoesNotContain(theme.Warnings, w => w.Code == "W-RANGE");
    }

    [Fact]
    public void Load_BadLayerEntries_AreWarnedAndIdsStayUnique()
    {
        OpenThemeDocument theme = Load("""
            "layers":[5,{"id":"a","name":"first"},{"id":"a","name":"second"},{"id":"a-2","name":"third"}]
            """);

        Assert.Equal(new[] { "a", "a-3", "a-2" }, theme.Layers.Select(l => l.Id).ToArray());
        Assert.Equal(new[] { "first", "second", "third" }, theme.Layers.Select(l => l.Name).ToArray());
        Assert.Equal(new[] { "$.layers[0]", "$.layers[2].id" },
            theme.Warnings.Where(w => w.Code == "W-LAYER").Select(w => w.Path!).ToArray());
    }
}
