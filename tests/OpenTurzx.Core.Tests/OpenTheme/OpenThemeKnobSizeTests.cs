// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// T62a RED: bar.knobSize (S03 2.4 row, 0..8192, default 0, writer omits 0). Runtime lookup: RED without compile error.
public class OpenThemeKnobSizeTests
{
    private static string Json(string extra) =>
        "{\"schemaVersion\":\"1.0\",\"name\":\"t\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":["
        + "{\"kind\":\"bar\",\"id\":\"b1\",\"binding\":{\"key\":\"k.test\"}" + extra + "}]}";

    private static byte[] Zip(string json)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream s = zip.CreateEntry("theme.json").Open();
            byte[] d = Encoding.UTF8.GetBytes(json);
            s.Write(d, 0, d.Length);
        }
        return ms.ToArray();
    }

    private static OpenThemeDocument Load(string extra) => OpenThemeLoader.Load(new MemoryStream(Zip(Json(extra))));

    private static int Knob(OpenThemeDocument doc)
    {
        var p = typeof(OpenBarElement).GetProperty("KnobSize");
        Assert.True(p is not null, "OpenBarElement.KnobSize (int) does not exist yet");
        Assert.Equal(typeof(int), p!.PropertyType);
        return (int)p.GetValue(doc.Elements[0])!;
    }

    private static string SavedThemeJson(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        using var zip = new ZipArchive(new MemoryStream(ms.ToArray()), ZipArchiveMode.Read);
        using var r = new StreamReader(zip.GetEntry("theme.json")!.Open(), Encoding.UTF8);
        return r.ReadToEnd();
    }

    [Fact]
    public void Missing_key_loads_as_zero()
    {
        Assert.Equal(0, Knob(Load("")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [InlineData(8192)]
    public void Valid_value_loads(int v)
    {
        Assert.Equal(v, Knob(Load(",\"knobSize\":" + v)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(8193)]
    public void Out_of_range_is_rejected(int v)
    {
        Exception? ex = Record.Exception(() => Load(",\"knobSize\":" + v));
        Assert.IsType<OpenThemeLoadException>(ex);
    }

    [Fact]
    public void Round_trip_keeps_value()
    {
        OpenThemeDocument doc = Load(",\"knobSize\":20");
        Assert.Equal(20, Knob(doc));
        byte[] saved;
        using (var ms = new MemoryStream()) { OpenThemeWriter.Save(doc, ms); saved = ms.ToArray(); }
        Assert.Equal(20, Knob(OpenThemeLoader.Load(new MemoryStream(saved))));
    }

    [Fact]
    public void Writer_omits_key_when_zero()
    {
        OpenThemeDocument doc = Load(",\"knobSize\":0");
        Assert.Equal(0, Knob(doc));
        Assert.DoesNotContain("knobSize", SavedThemeJson(doc));
    }

    [Fact]
    public void Writer_emits_key_when_positive()
    {
        OpenThemeDocument doc = Load(",\"knobSize\":12");
        Assert.Equal(12, Knob(doc));
        using JsonDocument j = JsonDocument.Parse(SavedThemeJson(doc));
        JsonElement bar = j.RootElement.GetProperty("elements")[0];
        Assert.Equal(12, bar.GetProperty("knobSize").GetInt32());
    }

    [Fact]
    public void Unknown_key_survives_save_alongside_knobSize()
    {
        OpenThemeDocument doc = Load(",\"knobSize\":20,\"zzUnknown\":7");
        string saved = SavedThemeJson(doc);
        using JsonDocument j = JsonDocument.Parse(saved);
        JsonElement bar = j.RootElement.GetProperty("elements")[0];
        Assert.Equal(20, bar.GetProperty("knobSize").GetInt32());
        Assert.Equal(7, bar.GetProperty("zzUnknown").GetInt32());
        OpenThemeDocument again = OpenThemeLoader.Load(new MemoryStream(Zip(saved)));
        Assert.Equal(20, Knob(again));
        using JsonDocument j2 = JsonDocument.Parse(SavedThemeJson(again));
        Assert.Equal(7, j2.RootElement.GetProperty("elements")[0].GetProperty("zzUnknown").GetInt32());
    }
}
