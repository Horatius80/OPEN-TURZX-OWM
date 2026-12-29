// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// S03 sec 8 acceptance tests T03 (round trip, unknown properties) and T06 (save half),
// plus sec 7 writer rules. In-memory zips only. RED: OpenThemeWriter.Save throws.
public class OpenThemeSaveTests
{
    // Root has unknown keys "x-root-b" then "x-root-a" (non-sorted on purpose).
    // Element has unknown "x-el" object and a binding with unknown nested "x-nest" object
    // whose keys are not sorted ("q" before "p").
    private const string RoundTripJson = """
        {
          "schemaVersion": "1.0",
          "name": "Ünï",
          "canvas": { "width": 64, "height": 64 },
          "elements": [
            {
              "kind": "ring",
              "id": "e1",
              "binding": { "key": "k.test", "x-nest": { "q": 3, "p": 4 } },
              "x-el": { "n": 2, "m": "v" }
            }
          ],
          "x-root-b": { "z": 1, "a": [true, null] },
          "x-root-a": "keep"
        }
        """;

    private static byte[] BuildZip(string themeJson)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream s = zip.CreateEntry("theme.json", CompressionLevel.Optimal).Open();
            byte[] data = Encoding.UTF8.GetBytes(themeJson);
            s.Write(data, 0, data.Length);
        }
        return ms.ToArray();
    }

    private static OpenThemeDocument LoadBytes(byte[] zip)
    {
        return OpenThemeLoader.Load(new MemoryStream(zip));
    }

    private static byte[] SaveBytes(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    private static byte[] ReadEntry(byte[] zip, string name)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        ZipArchiveEntry? entry = archive.GetEntry(name);
        Assert.NotNull(entry);
        using Stream s = entry!.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static List<string> EntryNames(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.Select(e => e.FullName).ToList();
    }

    private static List<string> ObjectKeys(JsonElement obj)
    {
        return obj.EnumerateObject().Select(p => p.Name).ToList();
    }

    [Fact]
    public void T03_Round_trip_load_save_load_is_equal()
    {
        OpenThemeDocument first = LoadBytes(BuildZip(RoundTripJson));
        byte[] saved = SaveBytes(first);
        OpenThemeDocument second = LoadBytes(saved);

        Assert.Equal(first.SchemaVersion, second.SchemaVersion);
        Assert.Equal("Ünï", second.Name);
        Assert.Equal(64, second.Canvas.Width);
        Assert.Equal(64, second.Canvas.Height);
        Assert.Equal(first.Background, second.Background);
        Assert.Equal(first.RefreshMs, second.RefreshMs);
        Assert.Single(second.Elements);
        Assert.Equal("ring", second.Elements[0].Kind);
        Assert.Equal("e1", second.Elements[0].Id);
        Assert.NotNull(second.Elements[0].Binding);
        Assert.Equal("k.test", second.Elements[0].Binding!.Key);
    }

    [Fact]
    public void T03_Second_save_is_byte_identical_to_first_save()
    {
        OpenThemeDocument first = LoadBytes(BuildZip(RoundTripJson));
        byte[] saved1 = SaveBytes(first);
        Assert.NotEmpty(saved1);

        OpenThemeDocument second = LoadBytes(saved1);
        byte[] saved2 = SaveBytes(second);

        Assert.Equal(saved1, saved2);
    }

    [Fact]
    public void T03_Unknown_properties_survive_root_element_and_nested_with_order_and_values()
    {
        byte[] saved = SaveBytes(LoadBytes(BuildZip(RoundTripJson)));
        string themeJson = Encoding.UTF8.GetString(ReadEntry(saved, "theme.json"));
        using JsonDocument doc = JsonDocument.Parse(themeJson);
        JsonElement root = doc.RootElement;

        // sec 6: unknown root keys are written after the known ones, in original order.
        List<string> rootKeys = ObjectKeys(root);
        Assert.True(rootKeys.Count >= 2);
        Assert.Equal("x-root-b", rootKeys[^2]);
        Assert.Equal("x-root-a", rootKeys[^1]);
        Assert.Equal(1, root.GetProperty("x-root-b").GetProperty("z").GetInt32());
        Assert.Equal(JsonValueKind.True, root.GetProperty("x-root-b").GetProperty("a")[0].ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("x-root-b").GetProperty("a")[1].ValueKind);
        Assert.Equal("keep", root.GetProperty("x-root-a").GetString());

        JsonElement element = root.GetProperty("elements")[0];
        Assert.Equal(2, element.GetProperty("x-el").GetProperty("n").GetInt32());
        Assert.Equal("v", element.GetProperty("x-el").GetProperty("m").GetString());

        // Nested unknown object inside binding keeps "q" before "p" (no key sorting).
        JsonElement nest = element.GetProperty("binding").GetProperty("x-nest");
        Assert.Equal(new List<string> { "q", "p" }, ObjectKeys(nest));
        Assert.Equal(3, nest.GetProperty("q").GetInt32());
        Assert.Equal(4, nest.GetProperty("p").GetInt32());
    }

    [Fact]
    public void T06_Version_1_7_loads_with_warning_and_saves_as_1_7()
    {
        const string json = """{"schemaVersion":"1.7","canvas":{"width":64,"height":64},"elements":[]}""";
        OpenThemeDocument theme = LoadBytes(BuildZip(json));
        Assert.Contains(theme.Warnings, w => w.Code == "W-VERSION");

        byte[] saved = SaveBytes(theme);
        using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(ReadEntry(saved, "theme.json")));
        Assert.Equal("1.7", doc.RootElement.GetProperty("schemaVersion").GetString());
    }

    [Fact]
    public void T06_Version_1_0_saves_as_1_0()
    {
        const string json = """{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[]}""";
        OpenThemeDocument theme = LoadBytes(BuildZip(json));

        byte[] saved = SaveBytes(theme);
        using JsonDocument doc = JsonDocument.Parse(Encoding.UTF8.GetString(ReadEntry(saved, "theme.json")));
        Assert.Equal("1.0", doc.RootElement.GetProperty("schemaVersion").GetString());
    }

    [Fact]
    public void Writer_theme_json_is_first_entry()
    {
        byte[] saved = SaveBytes(LoadBytes(BuildZip(RoundTripJson)));

        List<string> names = EntryNames(saved);
        Assert.NotEmpty(names);
        Assert.Equal("theme.json", names[0]);
    }

    [Fact]
    public void Writer_theme_json_uses_deflate_and_fixed_1980_timestamp()
    {
        byte[] saved = SaveBytes(LoadBytes(BuildZip(RoundTripJson)));

        // Local file header of the first entry sits at offset 0 (PK\x03\x04).
        Assert.Equal(0x50, saved[0]);
        Assert.Equal(0x4B, saved[1]);
        Assert.Equal(0x03, saved[2]);
        Assert.Equal(0x04, saved[3]);

        // Offset 8: compression method, 8 = deflate (sec 7 "deflate for json").
        Assert.Equal((ushort)8, BitConverter.ToUInt16(saved, 8));

        // Offset 10: DOS time 0x0000, offset 12: DOS date 0x0021 = 1980-01-01 (sec 7).
        Assert.Equal((ushort)0x0000, BitConverter.ToUInt16(saved, 10));
        Assert.Equal((ushort)0x0021, BitConverter.ToUInt16(saved, 12));
    }

    [Fact]
    public void Writer_theme_json_is_utf8_without_bom_2_space_indent_lf()
    {
        byte[] saved = SaveBytes(LoadBytes(BuildZip(RoundTripJson)));
        byte[] json = ReadEntry(saved, "theme.json");

        // UTF-8 without BOM.
        Assert.False(json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF);

        // \n line endings only.
        Assert.DoesNotContain((byte)0x0D, json);
        Assert.Equal((byte)0x0A, json[^1]);

        string text = Encoding.UTF8.GetString(json);
        string[] lines = text.Split('\n');

        // 2-space indent: first property line has exactly 2 leading spaces, not 3 or a tab.
        Assert.StartsWith("  \"", lines[1]);
        Assert.False(lines[1].StartsWith("   "));
        Assert.DoesNotContain('\t', text);

        // Nested canvas.width sits at depth 2 = 4 spaces.
        Assert.Contains("\n    \"width\":", text);

        // Content still decodes as UTF-8 JSON with the same non-ASCII name.
        using JsonDocument doc = JsonDocument.Parse(text);
        Assert.Equal("Ünï", doc.RootElement.GetProperty("name").GetString());
    }
}
