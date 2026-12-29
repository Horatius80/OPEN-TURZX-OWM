// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor.Tests;

// Generated fixtures only (E1c/E2): tiny PNGs built in code, a non-font blob, zip builders. No manufacturer assets.
internal static class AssetFixtures
{
    private static readonly byte[] Signature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    public static byte[] PngA() => Png(1, 1, 0x10);

    public static byte[] PngB() => Png(1, 1, 0xF0);

    public static byte[] BrokenFont() => Encoding.ASCII.GetBytes("this is not a font file");

    // Signature + IHDR + IEND only: declares the size, carries no pixel data.
    public static byte[] PngHeaderOnly(int width, int height)
    {
        using var ms = new MemoryStream();
        ms.Write(Signature);
        ms.Write(Chunk("IHDR", Ihdr(width, height)));
        ms.Write(Chunk("IEND", Array.Empty<byte>()));
        return ms.ToArray();
    }

    public static byte[] Png(int width, int height, byte shade)
    {
        int stride = 1 + width * 4;
        var raw = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int p = y * stride + 1 + x * 4;
                raw[p] = shade;
                raw[p + 1] = shade;
                raw[p + 2] = shade;
                raw[p + 3] = 0xFF;
            }
        }
        byte[] idat;
        using (var zms = new MemoryStream())
        {
            using (var z = new ZLibStream(zms, CompressionLevel.Fastest, leaveOpen: true))
            {
                z.Write(raw, 0, raw.Length);
            }
            idat = zms.ToArray();
        }
        using var ms = new MemoryStream();
        ms.Write(Signature);
        ms.Write(Chunk("IHDR", Ihdr(width, height)));
        ms.Write(Chunk("IDAT", idat));
        ms.Write(Chunk("IEND", Array.Empty<byte>()));
        return ms.ToArray();
    }

    public static byte[] Zip(string json, params (string Name, byte[] Bytes)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "theme.json", Encoding.UTF8.GetBytes(json));
            foreach (var (name, bytes) in entries)
            {
                WriteEntry(zip, name, bytes);
            }
        }
        return ms.ToArray();
    }

    public static OpenThemeDocument Load(string json, params (string Name, byte[] Bytes)[] entries) =>
        OpenThemeLoader.Load(new MemoryStream(Zip(json, entries)));

    public static EditorDocument Doc(FakeClock clock, string json, params (string Name, byte[] Bytes)[] entries) =>
        new(Load(json, entries), clock);

    public static string Theme(params string[] elements) =>
        "{\"schemaVersion\":\"1.0\",\"name\":\"t\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":["
        + string.Join(",", elements) + "]}";

    public static string Image(string id, string source) =>
        $"{{\"kind\":\"image\",\"id\":\"{id}\",\"source\":\"{source}\"}}";

    public static List<string> ZipEntryNames(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.Select(e => e.FullName).ToList();
    }

    public static int AssetEntryCount(byte[] zip) =>
        ZipEntryNames(zip).Count(n => n.StartsWith("assets/", StringComparison.Ordinal));

    public static int AssetCount(IReadOnlyDictionary<string, byte[]> assets) => assets.Count;

    private static void WriteEntry(ZipArchive zip, string name, byte[] data)
    {
        using Stream s = zip.CreateEntry(name).Open();
        s.Write(data, 0, data.Length);
    }

    private static byte[] Ihdr(int width, int height)
    {
        var d = new List<byte>();
        d.AddRange(BigEndian((uint)width));
        d.AddRange(BigEndian((uint)height));
        d.AddRange(new byte[] { 8, 6, 0, 0, 0 });
        return d.ToArray();
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        using var ms = new MemoryStream();
        ms.Write(BigEndian((uint)data.Length));
        ms.Write(body);
        ms.Write(BigEndian(Crc32(body)));
        return ms.ToArray();
    }

    private static byte[] BigEndian(uint v) =>
        new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    private static uint Crc32(byte[] data)
    {
        uint c = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            c ^= b;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
        }
        return c ^ 0xFFFFFFFFu;
    }
}
