// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// S03 sec 8 acceptance tests T04, T05, T06, T09, T11 (validation codes, sec 6.1). In-memory zips only.
public class OpenThemeValidationTests
{
    private static byte[] BuildZip(string themeJson)
    {
        return Zip(("theme.json", Encoding.UTF8.GetBytes(themeJson)));
    }

    private static byte[] Zip(params (string Name, byte[] Data)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in entries)
            {
                using Stream s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    private static void AssertRejectsWith(byte[] zip, string expectedCode)
    {
        using var ms = new MemoryStream(zip);
        OpenThemeLoadException ex = Assert.Throws<OpenThemeLoadException>(() => OpenThemeLoader.Load(ms));
        Assert.Equal(expectedCode, ex.Code);
    }

    private static OpenThemeDocument LoadOk(string themeJson)
    {
        using var ms = new MemoryStream(BuildZip(themeJson));
        return OpenThemeLoader.Load(ms);
    }

    private static string LabelList(int count)
    {
        return string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"id\":\"e{i}\",\"kind\":\"label\"}}"));
    }

    public static IEnumerable<object[]> JsonRejectCases()
    {
        yield return new object[] { """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[""", "E-JSON" };
        yield return new object[] { "[]", "E-ROOT" };
        yield return new object[] { """{"schemaVersion":"2.0","canvas":{"width":64,"height":64},"elements":[]}""", "E-VERSION" };
        yield return new object[] { """{"schemaVersion":"1.0","elements":[]}""", "E-REQUIRED" };
        yield return new object[] { """{"schemaVersion":"1.0","canvas":{"width":63,"height":64},"elements":[]}""", "E-RANGE" };
        yield return new object[] { """{"schemaVersion":"1.0","canvas":{"width":4097,"height":64},"elements":[]}""", "E-RANGE" };
        yield return new object[] { "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[" + LabelList(513) + "]}", "E-COUNT" };
        yield return new object[] { """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[{"id":"a","kind":"label"},{"id":"a","kind":"label"}]}""", "E-DUPID" };
        yield return new object[] { """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"background":"#12G456","elements":[]}""", "E-COLOR" };
    }

    [Fact]
    public void T05_Not_a_zip_is_rejected_with_E_ZIP()
    {
        AssertRejectsWith(Encoding.UTF8.GetBytes("this is not a zip archive"), "E-ZIP");
    }

    [Fact]
    public void T05_Zip_without_theme_json_is_rejected_with_E_NOJSON()
    {
        byte[] zip = Zip(("readme.txt", Encoding.UTF8.GetBytes("no theme here")));

        AssertRejectsWith(zip, "E-NOJSON");
    }

    [Theory]
    [MemberData(nameof(JsonRejectCases))]
    public void T05_Invalid_theme_is_rejected_with_exact_code(string themeJson, string expectedCode)
    {
        AssertRejectsWith(BuildZip(themeJson), expectedCode);
    }

    [Fact]
    public void T04_Unknown_kind_loads_with_W_KIND_warning_and_is_kept()
    {
        OpenThemeDocument theme = LoadOk(
            """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[{"id":"h1","kind":"hologram"},{"id":"l1","kind":"label","text":"ok"}]}""");

        Assert.NotNull(theme.Warnings);
        Assert.Contains(theme.Warnings, w => w.Code == "W-KIND");
        Assert.Equal(2, theme.Elements.Count);
        Assert.Equal("hologram", theme.Elements[0].Kind);
    }

    [Fact]
    public void T06_Higher_minor_version_loads_with_W_VERSION_warning_and_keeps_version()
    {
        OpenThemeDocument theme = LoadOk(
            """{"schemaVersion":"1.7","canvas":{"width":64,"height":64},"elements":[]}""");

        Assert.Equal("1.7", theme.SchemaVersion);
        Assert.NotNull(theme.Warnings);
        Assert.Contains(theme.Warnings, w => w.Code == "W-VERSION");
    }

    [Fact]
    public void T06_Same_minor_version_loads_without_W_VERSION_warning()
    {
        OpenThemeDocument theme = LoadOk(
            """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[]}""");

        Assert.Equal("1.0", theme.SchemaVersion);
        Assert.NotNull(theme.Warnings);
        Assert.DoesNotContain(theme.Warnings, w => w.Code == "W-VERSION");
    }

    [Fact]
    public void T09_Binding_key_of_64_chars_loads_unchanged()
    {
        string key = new string('k', 64);
        OpenThemeDocument theme = LoadOk(
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[{\"id\":\"l1\",\"kind\":\"label\",\"binding\":{\"key\":\"" + key + "\"}}]}");

        Assert.Equal(key, theme.Elements[0].Binding!.Key);
    }

    [Fact]
    public void T09_Binding_key_is_opaque_unicode_and_loads_unchanged()
    {
        const string key = "Ünï cøde 漢字";
        OpenThemeDocument theme = LoadOk(
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[{\"id\":\"l1\",\"kind\":\"label\",\"binding\":{\"key\":\"" + key + "\"}}]}");

        Assert.Equal(key, theme.Elements[0].Binding!.Key);
    }

    [Fact]
    public void T09_Binding_key_of_65_chars_is_rejected_with_E_STRLEN()
    {
        string key = new string('k', 65);
        byte[] zip = BuildZip(
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[{\"id\":\"l1\",\"kind\":\"label\",\"binding\":{\"key\":\"" + key + "\"}}]}");

        AssertRejectsWith(zip, "E-STRLEN");
    }

    [Fact]
    public void T09_Ring_without_binding_key_loads_with_W_BINDING_warning_and_neighbour_kept()
    {
        OpenThemeDocument theme = LoadOk(
            """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[{"id":"r1","kind":"ring"},{"id":"l1","kind":"label","text":"ok"}]}""");

        Assert.NotNull(theme.Warnings);
        Assert.Contains(theme.Warnings, w => w.Code == "W-BINDING");
        Assert.Contains(theme.Elements, e => e.Id == "l1" && e.Kind == "label");
    }

    [Theory]
    [InlineData("#FF0000")]
    [InlineData("#80FF0000")]
    [InlineData("#ff0000")]
    public void T11_Valid_colour_syntax_loads(string colour)
    {
        OpenThemeDocument theme = LoadOk(
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"" + colour + "\",\"elements\":[]}");

        Assert.Equal(colour, theme.Background);
    }

    [Fact]
    public void T11_Colour_name_red_is_rejected_with_E_COLOR()
    {
        byte[] zip = BuildZip(
            """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"background":"red","elements":[]}""");

        AssertRejectsWith(zip, "E-COLOR");
    }

    // S03 2.2 (G3, 2026-11-16): x and y are int16, -32768..32767.
    [Theory]
    [InlineData(32767)]
    [InlineData(-32768)]
    public void S03_2_2_XY_AcceptInt16Bounds(int value)
    {
        OpenThemeDocument theme = LoadOk(ThemeWith(
            "{\"id\":\"e0\",\"kind\":\"label\",\"x\":" + value + ",\"y\":" + value + "}"));

        Assert.Equal(value, theme.Elements[0].X);
        Assert.Equal(value, theme.Elements[0].Y);
    }

    [Theory]
    [InlineData(32768)]
    [InlineData(-32769)]
    public void S03_2_2_XY_RejectBeyondInt16WithERange(int value)
    {
        byte[] zip = BuildZip(ThemeWith(
            "{\"id\":\"e0\",\"kind\":\"label\",\"x\":" + value + "}"));

        AssertRejectsWith(zip, "E-RANGE");
    }

    // S03 2.4 (G2, 2026-11-16): ring thickness is 1..diameter.
    [Fact]
    public void S03_2_4_RingThickness_AcceptsDiameter()
    {
        OpenThemeDocument theme = LoadOk(ThemeWith(
            "{\"id\":\"r0\",\"kind\":\"ring\",\"diameter\":100,\"thickness\":100}"));

        Assert.Equal(100, Assert.IsType<OpenRingElement>(theme.Elements[0]).Thickness);
    }

    [Fact]
    public void S03_2_4_RingThickness_RejectsDiameterPlusOneWithERange()
    {
        byte[] zip = BuildZip(ThemeWith(
            "{\"id\":\"r0\",\"kind\":\"ring\",\"diameter\":100,\"thickness\":101}"));

        AssertRejectsWith(zip, "E-RANGE");
    }

    private static string ThemeWith(string elementJson) =>
        "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[" + elementJson + "]}";
}
