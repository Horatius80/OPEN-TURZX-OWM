// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// S03 sec 8 acceptance tests T07 (path safety, sec 6), T08 (limits, sec 6), T10 (two active videos, W-VIDEO),
// plus E-COLOR on an element colour field (sec 6.1). In-memory fixtures only.
public class OpenThemeSecurityTests
{
    private const long MiB = 1024L * 1024;
    private const long AllocationBudget = 64 * MiB;

    private static string Theme(string elementsJson) =>
        "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[" + elementsJson + "]}";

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

    private static byte[] ZipWithTheme(string elementsJson, params (string Name, byte[] Data)[] extra)
    {
        var entries = new List<(string Name, byte[] Data)> { ("theme.json", Encoding.UTF8.GetBytes(Theme(elementsJson))) };
        entries.AddRange(extra);
        return Zip(entries.ToArray());
    }

    private static void AssertRejectsWith(byte[] zip, string expectedCode)
    {
        using var ms = new MemoryStream(zip);
        OpenThemeLoadException ex = Assert.Throws<OpenThemeLoadException>(() => OpenThemeLoader.Load(ms));
        Assert.Equal(expectedCode, ex.Code);
    }

    // Returns the rejection and the bytes allocated on this thread by the Load call only (fixture build excluded).
    private static (OpenThemeLoadException Ex, long Allocated) RejectedWithAllocation(byte[] zip)
    {
        using var ms = new MemoryStream(zip);
        long before = GC.GetAllocatedBytesForCurrentThread();
        OpenThemeLoadException ex = Assert.Throws<OpenThemeLoadException>(() => OpenThemeLoader.Load(ms));
        long after = GC.GetAllocatedBytesForCurrentThread();
        return (ex, after - before);
    }

    // ---- T07 path safety (sec 6, E-PATH; missing entry E-ASSET) ----

    public static IEnumerable<object[]> UnsafeReferenceCases()
    {
        yield return new object[] { "../x.png" };
        yield return new object[] { "/x.png" };
        yield return new object[] { "C:/x.png" };
        yield return new object[] { "assets\\x.png" };
        yield return new object[] { "assets/x\u0000.png" };
    }

    [Theory]
    [MemberData(nameof(UnsafeReferenceCases))]
    public void UnsafeAssetReferenceIsRejectedWithEPath(string source)
    {
        AssertRejectsWith(ZipWithTheme(ImageEl(source)), "E-PATH");
    }

    public static IEnumerable<object[]> UnsafeEntryNameCases()
    {
        yield return new object[] { "assets/x\u0000.png" };
        yield return new object[] { "../evil.png" };
        yield return new object[] { "/abs.png" };
    }

    [Theory]
    [MemberData(nameof(UnsafeEntryNameCases))]
    public void UnsafeZipEntryNameIsRejectedWithEPath(string entryName)
    {
        AssertRejectsWith(ZipWithTheme("", (entryName, new byte[] { 1 })), "E-PATH");
    }

    [Fact]
    public void DuplicateZipEntryNamesAreRejectedWithEPath()
    {
        AssertRejectsWith(
            ZipWithTheme("", ("assets/x.png", new byte[] { 1 }), ("assets/x.png", new byte[] { 2 })),
            "E-PATH");
    }

    [Fact]
    public void ReferenceToMissingEntryIsRejectedWithEAsset()
    {
        AssertRejectsWith(ZipWithTheme(ImageEl("assets/missing.png")), "E-ASSET");
    }

    [Fact]
    public void ReferenceToExistingEntryLoadsAndKeepsSource()
    {
        // Positive control: a safe relative reference to a present entry must load unchanged.
        byte[] zip = ZipWithTheme(ImageEl("assets/ok.png"), ("assets/ok.png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x00, 0x00, 0x00, 0x00, 0x3A, 0x7E, 0x9B, 0x55, 1, 2, 3 }));
        using var ms = new MemoryStream(zip);
        OpenThemeDocument doc = OpenThemeLoader.Load(ms);
        OpenImageElement image = Assert.IsType<OpenImageElement>(Assert.Single(doc.Elements));
        Assert.Equal("assets/ok.png", image.Source);
    }

    // ---- T08 limits (sec 6, E-LIMIT); each rejected without allocating the claimed size ----

    private static byte[] ZipBombWithTheme(long uncompressedSize)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            byte[] theme = Encoding.UTF8.GetBytes(Theme(ImageEl("assets/bomb.png")));
            using (Stream t = zip.CreateEntry("theme.json").Open()) t.Write(theme, 0, theme.Length);
            using Stream s = zip.CreateEntry("assets/bomb.png", CompressionLevel.Optimal).Open();
            byte[] zeros = new byte[MiB];
            for (long written = 0; written < uncompressedSize; written += zeros.Length) s.Write(zeros, 0, zeros.Length);
        }
        return ms.ToArray();
    }

    [Fact]
    public void ZipBombRatioIsRejectedWithELimitWithoutAllocatingUncompressedSize()
    {
        // 200 MiB of zeros deflates to a few hundred KB on disk: ratio far above 200:1, entry >= 1 MB.
        byte[] zip = ZipBombWithTheme(200 * MiB);
        Assert.True(zip.Length < 2 * MiB, "fixture must stay small on disk");

        (OpenThemeLoadException ex, long allocated) = RejectedWithAllocation(zip);

        Assert.Equal("E-LIMIT", ex.Code);
        Assert.True(allocated < AllocationBudget, $"allocated {allocated} bytes, budget {AllocationBudget}");
    }

    [Fact]
    public void MoreThan1024ZipEntriesIsRejectedWithELimit()
    {
        var entries = new List<(string Name, byte[] Data)> { ("theme.json", Encoding.UTF8.GetBytes(Theme(""))) };
        for (int i = 0; i < 1024; i++) entries.Add(($"assets/e{i}.png", new byte[] { 0 }));
        // 1 theme.json + 1024 assets = 1025 entries (> 1024).
        AssertRejectsWith(Zip(entries.ToArray()), "E-LIMIT");
    }

    [Fact]
    public void EntryClaimingMoreThan256MiBIsRejectedWithELimitWithoutAllocatingClaim()
    {
        // Crafted header: a 4-byte stored entry whose local and central uncompressed-size fields claim 300 MiB.
        byte[] zip = ZipWithTheme(ImageEl("assets/big.png"), ("assets/big.png", new byte[] { 1, 2, 3, 4 }));
        byte[] crafted = PatchUncompressedSize(zip, "assets/big.png", (uint)(300 * MiB));
        Assert.NotEqual(zip, crafted);

        (OpenThemeLoadException ex, long allocated) = RejectedWithAllocation(crafted);

        Assert.Equal("E-LIMIT", ex.Code);
        Assert.True(allocated < AllocationBudget, $"allocated {allocated} bytes, budget {AllocationBudget}");
    }

    [Fact]
    public void PngHeaderOver8192SquareIsRejectedWithELimitWithoutAllocatingPixels()
    {
        // 9000 x 9000 RGB header only: decoding would need ~243 MB of pixels.
        byte[] png = PngHeader(9000, 9000);
        byte[] zip = ZipWithTheme(ImageEl("assets/huge.png"), ("assets/huge.png", png));

        (OpenThemeLoadException ex, long allocated) = RejectedWithAllocation(zip);

        Assert.Equal("E-LIMIT", ex.Code);
        Assert.True(allocated < AllocationBudget, $"allocated {allocated} bytes, budget {AllocationBudget}");
    }

    private static bool NameAt(byte[] data, int offset, byte[] name)
    {
        if (offset < 0 || offset + name.Length > data.Length) return false;
        return data.AsSpan(offset, name.Length).SequenceEqual(name);
    }

    private static byte[] PatchUncompressedSize(byte[] zip, string entryName, uint claimed)
    {
        byte[] name = Encoding.ASCII.GetBytes(entryName);
        byte[] result = (byte[])zip.Clone();
        for (int i = 0; i + 4 <= result.Length; i++)
        {
            uint sig = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(i));
            if (sig == 0x04034b50 && NameAt(result, i + 30, name))        // local file header: size at +22
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i + 22), claimed);
            else if (sig == 0x02014b50 && NameAt(result, i + 46, name))   // central directory: size at +24
                BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i + 24), claimed);
        }
        return result;
    }

    private static byte[] PngHeader(uint width, uint height)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8;   // bit depth
        ihdr[9] = 2;   // colour type RGB
        WriteChunk(ms, "IHDR", ihdr);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        byte[] typeBytes = Encoding.ASCII.GetBytes(type);
        byte[] len = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        byte[] crc = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32(typeBytes.Concat(data).ToArray()));
        s.Write(len, 0, len.Length);
        s.Write(typeBytes, 0, typeBytes.Length);
        s.Write(data, 0, data.Length);
        s.Write(crc, 0, crc.Length);
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    // ---- T10 two active videos (sec 6 warning W-VIDEO; both kept) ----

    [Fact]
    public void TwoActiveVideosLoadWithWVideoWarningAndBothKept()
    {
        byte[] zip = ZipWithTheme(
            "{\"id\":\"v1\",\"kind\":\"video\",\"visible\":true},{\"id\":\"v2\",\"kind\":\"video\",\"visible\":true}");
        using var ms = new MemoryStream(zip);

        OpenThemeDocument doc = OpenThemeLoader.Load(ms);

        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal(new[] { "v1", "v2" }, doc.Elements.Select(e => e.Id).ToArray());
        Assert.All(doc.Elements, e => Assert.IsType<OpenVideoElement>(e));
        Assert.Single(doc.Warnings, w => w.Code == "W-VIDEO");
    }

    // ---- E-COLOR on an element colour field (sec 6.1), not only the root background ----

    public static IEnumerable<object[]> BadElementColourCases()
    {
        yield return new object[] { "fillColor", "red" };
        yield return new object[] { "trackColor", "#12G456" };
    }

    [Theory]
    [MemberData(nameof(BadElementColourCases))]
    public void BadRingColourIsRejectedWithEColor(string field, string value)
    {
        string ring = "{\"id\":\"r\",\"kind\":\"ring\",\"binding\":{\"key\":\"cpu\"},\"" + field + "\":" + JsonSerializer.Serialize(value) + "}";
        AssertRejectsWith(ZipWithTheme(ring), "E-COLOR");
    }
}
