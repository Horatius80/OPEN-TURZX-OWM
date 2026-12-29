// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

public class T087WeatherKeysTests
{
    private static readonly string[] Keys =
    {
        "wx.refresh.every", "wx.key.test.ok", "wx.key.test.invalid", "wx.key.test.unverified", "wx.key.link"
    };

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "OpenTurzx.sln"))) d = d.Parent;
        return d!.FullName;
    }

    [Fact]
    public void WeatherKeys_InAllLangPacks_NonEmpty()
    {
        var packs = Directory.GetFiles(Path.Combine(RepoRoot(), "lang"), "*.json");
        Assert.Equal(13, packs.Length);
        foreach (string pack in packs)
        {
            var obj = JsonDocument.Parse(File.ReadAllText(pack)).RootElement;
            foreach (string k in Keys)
                Assert.True(obj.TryGetProperty(k, out var v) && !string.IsNullOrWhiteSpace(v.GetString()), $"{Path.GetFileName(pack)} lacks '{k}'");
        }
    }

    [Theory]
    [InlineData("Wx.Refresh.Every")]
    [InlineData("Wx.KeyLink")]
    public void WeatherUiIds_Registered(string id)
    {
        var ids = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenTurzx.App.ViewModels", "ui-ids.json")))
            .RootElement.EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains(id, ids);
    }
}
