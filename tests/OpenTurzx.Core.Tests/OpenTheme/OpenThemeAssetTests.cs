// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// CEO API decision: OpenThemeDocument.Assets maps every zip entry except theme.json (name -> bytes, ordinal order).
// Loader fills it; writer writes entries after theme.json in ordinal order with store (png/jpg/jpeg/mp4/ttf/otf/woff/woff2)
// or deflate (everything else), all stamped 1980-01-01. In-memory fixtures only.
public class OpenThemeAssetTests
{
    private static readonly DateTime Epoch = new(1980, 1, 1, 0, 0, 0);

    private static string Theme(string elementsJson) =>
        "{\"schemaVersion\":\"1.0\",\"name\":\"Assets\",\"author\":\"Tester\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[" + elementsJson + "]}";

    private static string ImageEl(string source) =>
        "{\"id\":\"img\",\"kind\":\"image\",\"source\":" + JsonSerializer.Serialize(source) + ",\"width\":10,\"height\":10}";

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

    private static byte[] Save(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    private static OpenThemeDocument Load(byte[] zip) => OpenThemeLoader.Load(new MemoryStream(zip));

    private sealed record Entry(string Name, long Length, long CompressedLength, DateTimeOffset Written, byte[] Data);

    private static List<Entry> ReadEntries(byte[] zip)
    {
        var list = new List<Entry>();
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry e in archive.Entries)
        {
            byte[] data;
            using (Stream s = e.Open())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                data = ms.ToArray();
            }
            list.Add(new Entry(e.FullName, e.Length, e.CompressedLength, e.LastWriteTime, data));
        }
        return list;
    }

    // Deterministic, compressible payload (deflate shrinks it well below its length).
    private static byte[] Compressible(int repeats, string unit = "abcdefgh") =>
        Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(unit, repeats)));

    // Non-image bytes: the loader's image header check ignores them, so they can stand in for any asset.
    private static byte[] WithPngHeader(byte[] body) => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x00, 0x00, 0x00, 0x00, 0x3A, 0x7E, 0x9B, 0x55 }.Concat(body).ToArray();

    private static byte[] Blob(int length)
    {
        var b = new byte[length];
        for (int i = 0; i < length; i++) b[i] = (byte)(i * 31 + 7);
        return b;
    }

    // ---- (1) loader fills Assets with exact bytes ----

    [Fact]
    public void LoaderFillsAssetsWithExactBytesForEveryEntryExceptThemeJson()
    {
        byte[] bg = WithPngHeader(Blob(777));
        byte[] font = Blob(33);
        byte[] txt = Compressible(64);
        byte[] zip = Zip(
            ("theme.json", Encoding.UTF8.GetBytes(Theme(ImageEl("assets/bg.png")))),
            ("assets/bg.png", bg),
            ("assets/fonts/main.ttf", font),
            ("assets/notes.txt", txt));

        OpenThemeDocument doc = Load(zip);

        Assert.Equal(3, doc.Assets.Count);
        Assert.False(doc.Assets.ContainsKey("theme.json"));
        Assert.Equal(bg, doc.Assets["assets/bg.png"]);
        Assert.Equal(font, doc.Assets["assets/fonts/main.ttf"]);
        Assert.Equal(txt, doc.Assets["assets/notes.txt"]);
    }

    [Fact]
    public void LoaderAssetKeysAreOrdinalSorted()
    {
        byte[] zip = Zip(
            ("theme.json", Encoding.UTF8.GetBytes(Theme(""))),
            ("assets/beta.png", Blob(4)),
            ("assets/Zeta.txt", Blob(4)),
            ("assets/alpha.png", Blob(4)));

        OpenThemeDocument doc = Load(zip);

        Assert.Equal(new[] { "assets/Zeta.txt", "assets/alpha.png", "assets/beta.png" }, doc.Assets.Keys.ToArray());
    }

    [Fact]
    public void DefaultAssetsIsAnEmptyDictionary()
    {
        var doc = new OpenThemeDocument();

        Assert.NotNull(doc.Assets);
        Assert.Empty(doc.Assets);
    }

    // ---- (2) save writes asset entries after theme.json, ordinal order, store/deflate, 1980-01-01 ----

    private static OpenThemeDocument DocWithAssets(IEnumerable<KeyValuePair<string, byte[]>> assets)
    {
        OpenThemeDocument doc = Load(Zip(("theme.json", Encoding.UTF8.GetBytes(Theme("")))));
        doc.Assets = new Dictionary<string, byte[]>(assets, StringComparer.Ordinal);
        return doc;
    }

    [Fact]
    public void SaveWritesAssetsAfterThemeJsonInOrdinalOrderWithCorrectCompression()
    {
        // Store-mode payloads are repetitive too, so a wrongly deflated store entry would shrink and fail.
        var assets = new Dictionary<string, byte[]>
        {
            ["assets/Zeta.txt"] = Compressible(256),
            ["assets/alpha.png"] = Compressible(256),
            ["assets/beta.jpg"] = Compressible(256),
            ["assets/delta.mp4"] = Compressible(256),
            ["assets/eps.ttf"] = Compressible(256),
            ["assets/eta.woff"] = Compressible(256),
            ["assets/gamma.jpeg"] = Compressible(256),
            ["assets/iota.svg"] = Compressible(256),
            ["assets/kappa.json"] = Compressible(256),
            ["assets/theta.woff2"] = Compressible(256),
            ["assets/zeta2.otf"] = Compressible(256),
        };

        List<Entry> entries = ReadEntries(Save(DocWithAssets(assets)));

        string[] expectedNames =
        {
            "theme.json",
            "assets/Zeta.txt", "assets/alpha.png", "assets/beta.jpg", "assets/delta.mp4", "assets/eps.ttf",
            "assets/eta.woff", "assets/gamma.jpeg", "assets/iota.svg", "assets/kappa.json", "assets/theta.woff2",
            "assets/zeta2.otf",
        };
        Assert.Equal(expectedNames, entries.Select(e => e.Name).ToArray());

        var storeNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "assets/alpha.png", "assets/beta.jpg", "assets/delta.mp4", "assets/eps.ttf",
            "assets/eta.woff", "assets/gamma.jpeg", "assets/theta.woff2", "assets/zeta2.otf",
        };
        foreach (Entry e in entries.Skip(1))
        {
            Assert.Equal(assets[e.Name], e.Data);
            Assert.Equal(Epoch, e.Written.DateTime);
            if (storeNames.Contains(e.Name))
                Assert.True(e.CompressedLength == e.Length, $"{e.Name} must be stored: compressed {e.CompressedLength} vs {e.Length}");
            else
                Assert.True(e.CompressedLength < e.Length, $"{e.Name} must be deflated: compressed {e.CompressedLength} vs {e.Length}");
        }
    }

    [Fact]
    public void SaveStampsThemeJsonAt19800101()
    {
        List<Entry> entries = ReadEntries(Save(DocWithAssets(new Dictionary<string, byte[]> { ["assets/a.png"] = Blob(8) })));

        Entry theme = Assert.Single(entries, e => e.Name == "theme.json");
        Assert.Equal(Epoch, theme.Written.DateTime);
    }

    // ---- (3) load/save/load keeps asset bytes; second save byte-identical ----

    [Fact]
    public void LoadSaveLoadKeepsAssetBytesAndSecondSaveIsByteIdentical()
    {
        byte[] png = WithPngHeader(Blob(1500));
        byte[] ttf = Blob(900);
        byte[] txt = Compressible(300);
        byte[] zip = Zip(
            ("theme.json", Encoding.UTF8.GetBytes(Theme(ImageEl("assets/bg.png")))),
            ("assets/bg.png", png),
            ("assets/fonts/main.ttf", ttf),
            ("assets/readme.txt", txt));

        OpenThemeDocument first = Load(zip);
        byte[] save1 = Save(first);
        OpenThemeDocument second = Load(save1);

        Assert.Equal(first.Assets.Keys.ToArray(), second.Assets.Keys.ToArray());
        Assert.Equal(png, second.Assets["assets/bg.png"]);
        Assert.Equal(ttf, second.Assets["assets/fonts/main.ttf"]);
        Assert.Equal(txt, second.Assets["assets/readme.txt"]);

        byte[] save2 = Save(second);
        Assert.Equal(save1.Length, save2.Length);
        Assert.True(save1.AsSpan().SequenceEqual(save2), "second save must be byte-identical to the first");
    }

    // ---- (4) JPEG SOF0 header of 9000x9000 is rejected with E-LIMIT ----

    [Fact]
    public void JpegHeaderOver8192SquareIsRejectedWithELimit()
    {
        // SOI, then SOF0 segment (length 17): precision 8, height 9000, width 9000, 3 components. Header only, no scan data.
        byte[] jpeg =
        {
            0xFF, 0xD8,
            0xFF, 0xC0, 0x00, 0x11, 0x08,
            0x23, 0x28,
            0x23, 0x28,
            0x03,
            0x01, 0x22, 0x00,
            0x02, 0x11, 0x01,
            0x03, 0x11, 0x01,
            0xFF, 0xD9,
        };
        byte[] zip = Zip(
            ("theme.json", Encoding.UTF8.GetBytes(Theme(ImageEl("assets/huge.jpg")))),
            ("assets/huge.jpg", jpeg));

        OpenThemeLoadException ex = Assert.Throws<OpenThemeLoadException>(() => Load(zip));

        Assert.Equal("E-LIMIT", ex.Code);
    }
}
