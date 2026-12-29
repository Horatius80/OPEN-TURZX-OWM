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

// S03 sec 6 / 6.1 hardening RED tests (Athena review findings on the loader).
// In-memory fixtures only; no GUI, no desktop input. Each test must fail until the loader is fixed.
public class OpenThemeHardeningTests
{
    private const long MiB = 1024L * 1024;
    private const long AllocationBudget = 64 * MiB;
    private const uint LocalHeaderSig = 0x04034B50u;
    private const uint CentralHeaderSig = 0x02014B50u;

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

    private static byte[] ZipWithTheme(string themeJson, params (string Name, byte[] Data)[] extra)
    {
        var entries = new List<(string Name, byte[] Data)> { ("theme.json", Encoding.UTF8.GetBytes(themeJson)) };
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

    private static byte[] PngHeader(uint width, uint height)
    {
        var b = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        b.AddRange(Encoding.ASCII.GetBytes("IHDR"));
        b.AddRange(BigEndian(width));
        b.AddRange(BigEndian(height));
        b.AddRange(new byte[] { 8, 2, 0, 0, 0, 0, 0, 0, 0 }); // bit depth, colour type, compression, filter, interlace, CRC
        return b.ToArray();
    }

    private static byte[] BigEndian(uint value)
    {
        byte[] r = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(r, value);
        return r;
    }

    private static ushort ReadU16(byte[] data, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset));

    private static void PatchU32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    // Rewrites the uncompressed-size field in BOTH the local and central headers of one entry.
    private static byte[] SetDeclaredSize(byte[] zip, string entryName, uint claimed)
    {
        byte[] name = Encoding.ASCII.GetBytes(entryName);
        byte[] result = (byte[])zip.Clone();
        int patched = 0;
        for (int i = 0; i + 46 <= result.Length; i++)
        {
            uint sig = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(i));
            if (sig == LocalHeaderSig)
            {
                ushort nameLen = ReadU16(result, i + 26);
                if (nameLen == name.Length && result.AsSpan(i + 30, nameLen).SequenceEqual(name))
                {
                    PatchU32(result, i + 22, claimed);
                    patched++;
                }
            }
            else if (sig == CentralHeaderSig)
            {
                ushort nameLen = ReadU16(result, i + 28);
                if (nameLen == name.Length && result.AsSpan(i + 46, nameLen).SequenceEqual(name))
                {
                    PatchU32(result, i + 24, claimed);
                    patched++;
                }
            }
        }
        Assert.Equal(2, patched); // fixture check: local and central headers both found and rewritten
        return result;
    }

    // Flips the first byte of the deflate stream of one entry to 0xFF (BFINAL=1, BTYPE=11 reserved).
    private static byte[] CorruptFirstDeflateByte(byte[] zip, string entryName)
    {
        byte[] name = Encoding.ASCII.GetBytes(entryName);
        for (int i = 0; i + 30 <= zip.Length; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(i)) != LocalHeaderSig) continue;
            ushort nameLen = ReadU16(zip, i + 26);
            if (nameLen != name.Length || !zip.AsSpan(i + 30, nameLen).SequenceEqual(name)) continue;

            ushort method = ReadU16(zip, i + 8);
            Assert.Equal(8, method); // fixture check: entry is deflate-compressed
            ushort extraLen = ReadU16(zip, i + 28);
            byte[] result = (byte[])zip.Clone();
            result[i + 30 + nameLen + extraLen] = 0xFF;
            return result;
        }
        throw new InvalidOperationException("fixture: local header for " + entryName + " not found");
    }

    // ---- 1. ratio lie: local and central headers declare < 1 MB, data inflates to 50 MB (sec 6, E-LIMIT) ----

    [Fact]
    public void EntryWhoseHeadersDeclareSmallSizeButInflatesLargeIsRejectedWithELimit()
    {
        byte[] fiftyMiB = new byte[50 * MiB]; // zero-filled: deflates to tens of KB
        byte[] honest = ZipWithTheme(Theme(ImageEl("assets/lie.png")), ("assets/lie.png", fiftyMiB));
        Assert.True(honest.Length < 2 * MiB, "fixture must stay small on disk");
        byte[] lying = SetDeclaredSize(honest, "assets/lie.png", 512 * 1024);

        (OpenThemeLoadException ex, long allocated) = RejectedWithAllocation(lying);

        Assert.Equal("E-LIMIT", ex.Code);
        Assert.True(allocated < AllocationBudget, $"allocated {allocated} bytes, budget {AllocationBudget}");
    }

    // ---- 2. path variants (sec 6, E-PATH) ----

    public static IEnumerable<object[]> PathVariantCases()
    {
        yield return new object[] { "a//b.png" };
        yield return new object[] { "assets/" };
        yield return new object[] { "assets/./x.png" };
        yield return new object[] { "assets/x.png." };
        yield return new object[] { "assets/x.png " };
        yield return new object[] { "assets/\u0001x.png" };
        yield return new object[] { "assets/CON.png" };
        yield return new object[] { "assets/．．/x.png" };
    }

    [Theory]
    [MemberData(nameof(PathVariantCases))]
    public void PathVariantReferenceIsRejectedWithEPath(string source)
    {
        AssertRejectsWith(ZipWithTheme(Theme(ImageEl(source))), "E-PATH");
    }

    [Fact]
    public void CaseDuplicateZipEntryNamesAreRejectedWithEPath()
    {
        AssertRejectsWith(
            ZipWithTheme(Theme(""), ("Assets/a.png", new byte[] { 1 }), ("assets/a.png", new byte[] { 2 })),
            "E-PATH");
    }

    // ---- 3. unsupported or unreadable image headers (sec 6, E-LIMIT: decoded with size check before allocation) ----

    public static IEnumerable<object[]> UnsupportedImageCases()
    {
        yield return new object[] { "assets/x.gif", new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 10, 0, 10, 0, 0, 0 } }; // GIF89a
        yield return new object[] { "assets/x.bmp", new byte[] { 0x42, 0x4D, 26, 0, 0, 0, 0, 0, 0, 0, 26, 0, 0, 0, 12, 0, 0, 0, 10, 0, 10, 0, 1, 0, 24, 0 } }; // BM
        yield return new object[] { "assets/x.bin", new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07 } }; // unknown
    }

    [Theory]
    [MemberData(nameof(UnsupportedImageCases))]
    public void UnsupportedImageFormatIsRejectedWithELimit(string source, byte[] data)
    {
        AssertRejectsWith(ZipWithTheme(Theme(ImageEl(source)), (source, data)), "E-LIMIT");
    }

    [Fact]
    public void TruncatedPngHeaderIsRejectedWithELimit()
    {
        // PNG signature plus a partial IHDR chunk: 15 of the 33 bytes needed to read the dimensions.
        byte[] truncated = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44 };
        AssertRejectsWith(ZipWithTheme(Theme(ImageEl("assets/trunc.png")), ("assets/trunc.png", truncated)), "E-LIMIT");
    }

    [Fact]
    public void PngWithZeroWidthIsRejectedWithELimit()
    {
        byte[] zeroWidth = PngHeader(0, 10);
        AssertRejectsWith(ZipWithTheme(Theme(ImageEl("assets/zero.png")), ("assets/zero.png", zeroWidth)), "E-LIMIT");
    }

    // ---- 4. corrupt deflate stream in an image entry (sec 6.1, E-ZIP; never a raw InvalidDataException) ----

    [Fact]
    public void CorruptDeflateStreamInImageEntryIsRejectedWithEZip()
    {
        byte[] payload = PngHeader(10, 10); // valid PNG header so only the deflate layer is broken
        byte[] zip = ZipWithTheme(Theme(ImageEl("assets/bad.png")), ("assets/bad.png", payload));
        byte[] corrupt = CorruptFirstDeflateByte(zip, "assets/bad.png");
        Assert.NotEqual(zip, corrupt);

        AssertRejectsWith(corrupt, "E-ZIP");
    }

    // ---- 5. numeric range and type on canvas (sec 6.1, E-RANGE / E-TYPE) ----

    public static IEnumerable<object[]> NumericCanvasCases()
    {
        yield return new object[] { "{\"width\":1e999,\"height\":64}", "E-RANGE" };
        yield return new object[] { "{\"width\":\"64\",\"height\":64}", "E-TYPE" };
        yield return new object[] { "{\"width\":99999999999,\"height\":64}", "E-RANGE" };
    }

    [Theory]
    [MemberData(nameof(NumericCanvasCases))]
    public void NumericCanvasViolationIsRejectedWithExpectedCode(string canvasJson, string expectedCode)
    {
        string theme = "{\"schemaVersion\":\"1.0\",\"canvas\":" + canvasJson + ",\"elements\":[]}";
        AssertRejectsWith(ZipWithTheme(theme), expectedCode);
    }

    // ---- 6. JSON nesting depth (sec 6.1, E-JSON) ----

    [Fact]
    public void JsonNestingDepth40IsRejectedWithEJson()
    {
        // Root object plus 40 nested arrays under an unknown property: depth 41.
        string nested = new string('[', 40) + new string(']', 40);
        string theme = "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[],\"deep\":" + nested + "}";
        AssertRejectsWith(ZipWithTheme(theme), "E-JSON");
    }

    // ---- 7. UTF-8 BOM accepted (sec 7 writes no BOM; readers must tolerate one) ----

    [Fact]
    public void ThemeJsonWithUtf8BomLoadsOk()
    {
        byte[] bom = { 0xEF, 0xBB, 0xBF };
        byte[] json = Encoding.UTF8.GetBytes(Theme(""));
        byte[] zip = Zip(("theme.json", bom.Concat(json).ToArray()));

        using var ms = new MemoryStream(zip);
        OpenThemeDocument doc = OpenThemeLoader.Load(ms);

        Assert.NotNull(doc.Canvas);
        Assert.Equal(64, doc.Canvas.Width);
        Assert.Empty(doc.Elements);
    }

    // ---- 8. schemaVersion strictness (sec 6.1, E-VERSION) ----

    public static IEnumerable<object[]> VersionCases()
    {
        yield return new object[] { "+1.0" };
        yield return new object[] { " 1.0" };
    }

    [Theory]
    [MemberData(nameof(VersionCases))]
    public void NonCanonicalSchemaVersionIsRejectedWithEVersion(string schemaVersion)
    {
        string theme = "{\"schemaVersion\":\"" + schemaVersion + "\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":[]}";
        AssertRejectsWith(ZipWithTheme(theme), "E-VERSION");
    }
}
