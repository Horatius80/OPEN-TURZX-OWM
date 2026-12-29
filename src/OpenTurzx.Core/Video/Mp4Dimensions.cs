// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.IO;

namespace OpenTurzx.Core.Video;

// Fast, zero-dependency ISO BMFF (MP4/MOV) video track dimension reader (moov -> trak -> tkhd).
public static class Mp4Dimensions
{
    public static (int Width, int Height)? TryRead(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return TryRead(fs);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static (int Width, int Height)? TryRead(Stream stream)
    {
        if (!stream.CanSeek) return null;
        return ScanContainer(stream, 0, stream.Length, 0);
    }

    private static (int Width, int Height)? ScanContainer(Stream s, long start, long end, int depth)
    {
        if (depth > 6) return null;
        long pos = start;
        Span<byte> hdr = stackalloc byte[8];
        Span<byte> ext = stackalloc byte[8];
        while (pos + 8 <= end)
        {
            s.Position = pos;
            if (s.Read(hdr) < 8) break;
            long size = BinaryPrimitives.ReadUInt32BigEndian(hdr[..4]);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(hdr[4..8]);
            long payloadStart = pos + 8;
            if (size == 1)
            {
                if (pos + 16 > end || s.Read(ext) < 8) break;
                ulong large = BinaryPrimitives.ReadUInt64BigEndian(ext);
                if (large > long.MaxValue) break;
                size = (long)large;
                payloadStart = pos + 16;
            }
            else if (size == 0)
            {
                size = end - pos;
            }
            if (size < payloadStart - pos || pos + size > end) break;
            long boxEnd = pos + size;

            // moov = 0x6D6F6F76, trak = 0x7472616B, tkhd = 0x746B6864
            if (type is 0x6D6F6F76 or 0x7472616B)
            {
                var found = ScanContainer(s, payloadStart, boxEnd, depth + 1);
                if (found is not null) return found;
            }
            else if (type == 0x746B6864)
            {
                var dim = ReadTkhd(s, payloadStart, boxEnd);
                if (dim is not null) return dim;
            }
            pos = boxEnd;
        }
        return null;
    }

    private static (int Width, int Height)? ReadTkhd(Stream s, long start, long end)
    {
        if (start + 4 > end) return null;
        s.Position = start;
        int version = s.ReadByte();
        long dimOffset = start + (version == 1 ? 88 : 76);
        if (dimOffset + 8 > end) return null;
        s.Position = dimOffset;
        Span<byte> buf = stackalloc byte[8];
        if (s.Read(buf) < 8) return null;
        int w = (int)(BinaryPrimitives.ReadUInt32BigEndian(buf[..4]) >> 16);
        int h = (int)(BinaryPrimitives.ReadUInt32BigEndian(buf[4..8]) >> 16);
        return w > 0 && h > 0 ? (w, h) : null;
    }
}
