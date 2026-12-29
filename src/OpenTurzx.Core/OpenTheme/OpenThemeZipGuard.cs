// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;

namespace OpenTurzx.Core.OpenTheme;

// Zip and asset guard (spec S03 sec 6): entry names, size/ratio limits, bounded reads, image header size check.
public static class OpenThemeZipGuard
{
    public const int MaxEntries = 1024;
    public const long MaxEntryBytes = 256L * 1024 * 1024;
    public const long MaxTotalBytes = 512L * 1024 * 1024;
    public const long MaxThemeJsonBytes = 4L * 1024 * 1024;
    public const long RatioExemptBytes = 1024L * 1024;
    public const int MaxRatio = 200;
    public const int MaxImageSide = 8192;
    public const long MaxImagePixels = 64L * 1024 * 1024;
    private const int HeaderScanBytes = 4 * 1024 * 1024;

    /// <summary>Validates the whole archive before any entry is read. Declared sizes are only an early reject; reads are bounded separately.</summary>
    public static void CheckArchive(ZipArchive zip)
    {
        IReadOnlyList<ZipArchiveEntry> entries = zip.Entries;
        if (entries.Count > MaxEntries) throw Limit($"more than {MaxEntries} zip entries");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry e in entries)
        {
            if (!IsSafePath(e.FullName, allowDirectorySuffix: true)) throw new OpenThemeLoadException("E-PATH", "unsafe zip entry name", e.FullName.Replace('\0', '?'));
            if (!names.Add(e.FullName)) throw new OpenThemeLoadException("E-PATH", "duplicate zip entry name", e.FullName);
        }
        long total = 0;
        foreach (ZipArchiveEntry e in entries)
        {
            long len = e.Length, comp = e.CompressedLength;
            if (len > MaxEntryBytes) throw Limit("entry larger than 256 MB", e.FullName);
            if (len >= RatioExemptBytes && len > comp * MaxRatio) throw Limit("compression ratio above 200:1", e.FullName);
            total += len;
            if (total > MaxTotalBytes) throw Limit("total uncompressed size above 512 MB", e.FullName);
        }
    }

    public static bool IsSafePath(string? p) => IsSafePath(p, false);

    // Entry names may end in one '/' (directory entry); references may not.
    private static bool IsSafePath(string? p, bool allowDirectorySuffix)
    {
        if (string.IsNullOrEmpty(p)) return false;
        if (allowDirectorySuffix && p.Length > 1 && p[^1] == '/') p = p[..^1];
        foreach (char c in p) if (c < 0x20 || c > 0x7E || c == '\\' || c == ':') return false;
        if (p[0] == '/') return false;
        foreach (string seg in p.Split('/'))
        {
            if (seg.Length == 0 || seg == "." || seg == "..") return false;
            if (seg[^1] == '.' || seg[^1] == ' ') return false;
            if (IsReserved(seg)) return false;
        }
        return true;
    }

    private static bool IsReserved(string seg)
    {
        int dot = seg.IndexOf('.');
        string stem = dot >= 0 ? seg[..dot] : seg;
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase)) return true;
        return stem.Length == 4 && stem[3] >= '1' && stem[3] <= '9'
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads the entry with limit = min(declared length, <paramref name="limit"/>); more actual bytes than that is E-LIMIT.
    /// The buffer is preallocated from the declared size. Past 1 MB the actual compression ratio is checked as well.</summary>
    public static byte[] ReadBounded(ZipArchiveEntry entry, long limit)
    {
        long cap = Math.Min(entry.Length, limit);
        if (cap < 0) cap = 0;
        using Stream s = entry.Open();
        byte[] buf = new byte[cap];
        long total = 0;
        while (total < cap)
        {
            int n = s.Read(buf, (int)total, (int)(cap - total));
            if (n <= 0) break;
            total += n;
            CheckRatio(entry, total);
        }
        if (total == cap)
        {
            byte[] one = new byte[1];
            if (s.Read(one, 0, 1) > 0) throw Limit("entry exceeds its declared or allowed size", entry.FullName);
        }
        if (total == cap) return buf;
        byte[] shorter = new byte[total];
        Buffer.BlockCopy(buf, 0, shorter, 0, (int)total);
        return shorter;
    }

    private static void CheckRatio(ZipArchiveEntry entry, long actual)
    {
        if (actual >= RatioExemptBytes && actual > entry.CompressedLength * MaxRatio) throw Limit("compression ratio above 200:1", entry.FullName);
    }

    /// <summary>Checks PNG/JPEG dimensions from the header only (bounded read, no decode). Other content is ignored here.</summary>
    public static void CheckImage(ZipArchiveEntry entry)
    {
        using Stream raw = entry.Open();
        CheckImage(raw, entry.FullName);
    }

    /// <summary>Same header-only dimension check for a raw stream (editor import, before any decode).</summary>
    public static void CheckImage(Stream raw, string name)
    {
        var s = new Bounded(raw, HeaderScanBytes, name);
        byte[] head = new byte[8];
        int got = s.ReadFully(head, 8);
        if (got == 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47 && head[4] == 0x0D && head[5] == 0x0A && head[6] == 0x1A && head[7] == 0x0A)
        {
            byte[] c = new byte[16];   // chunk length, "IHDR", width, height
            if (s.ReadFully(c, 16) == 16 && c[4] == 'I' && c[5] == 'H' && c[6] == 'D' && c[7] == 'R')
                { Dims(BE32(c, 8), BE32(c, 12), name); return; }
            throw Limit("truncated or malformed PNG header", name);
        }
        if (got < 2 || head[0] != 0xFF || head[1] != 0xD8) throw Limit("unsupported image format (only PNG/JPEG)", name);

        // JPEG: walk marker segments up to the first SOFn frame header (height first, then width).
        var pending = new Queue<byte>();
        for (int k = 2; k < got; k++) pending.Enqueue(head[k]);
        int Next() => pending.Count > 0 ? pending.Dequeue() : s.ReadByte();
        while (true)
        {
            int b = Next();
            if (b < 0) throw Limit("truncated or malformed JPEG", name);
            if (b != 0xFF) continue;
            int m = Next();
            while (m == 0xFF) m = Next();
            if (m < 0) throw Limit("truncated or malformed JPEG", name);
            if (m == 0x00 || m == 0x01 || (m >= 0xD0 && m <= 0xD8)) continue;
            if (m == 0xD9 || m == 0xDA) throw Limit("truncated or malformed JPEG", name);
            int hi = Next(), lo = Next();
            if (hi < 0 || lo < 0) throw Limit("truncated or malformed JPEG", name);
            int len = (hi << 8) | lo;
            if (len < 2) throw Limit("truncated or malformed JPEG", name);
            bool sof = m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC;
            if (sof)
            {
                if (len < 7) throw Limit("truncated or malformed JPEG", name);
                int[] f = new int[5];   // precision, height(2), width(2)
                for (int k = 0; k < 5; k++) { f[k] = Next(); if (f[k] < 0) throw Limit("truncated or malformed JPEG", name); }
                Dims((uint)((f[3] << 8) | f[4]), (uint)((f[1] << 8) | f[2]), name);
                return;
            }
            for (int k = 0; k < len - 2; k++) if (Next() < 0) throw Limit("truncated or malformed JPEG", name);
        }
    }

    private static void Dims(uint w, uint h, string name)
    {
        if (w == 0 || h == 0 || w > MaxImageSide || h > MaxImageSide || (long)w * h > MaxImagePixels) throw Limit($"image {w}x{h} is empty or exceeds 8192x8192 / 64 MP", name);
    }

    private static uint BE32(byte[] b, int o) => unchecked((uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]));

    private static OpenThemeLoadException Limit(string msg, string? path = null) => new("E-LIMIT", msg, path);

    private sealed class Bounded(Stream inner, long limit, string name)
    {
        private long _count;
        public int ReadByte()
        {
            if (++_count > limit) throw Limit("header scan exceeds limit", name);
            return inner.ReadByte();
        }
        public int ReadFully(byte[] buf, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = inner.Read(buf, total, count - total);
                if (n <= 0) break;
                total += n;
            }
            _count += total;
            if (_count > limit) throw Limit("header scan exceeds limit", name);
            return total;
        }
    }
}
