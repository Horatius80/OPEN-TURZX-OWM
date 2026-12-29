// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP3: frame = 4-byte little-endian length N (1..65536) + N bytes UTF-8 JSON.
public static class FrameCodec
{
    public const int MaxFrameBytes = 65536;
    public const int HeaderBytes = 4;

    public static void WriteFrame(Stream stream, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length < 1 || payload.Length > MaxFrameBytes)
        {
            throw new FrameException(HelperCodes.FrameTooLarge, true, "Frame length out of range 1..65536.");
        }

        var buf = new byte[HeaderBytes + payload.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(buf, payload.Length);
        payload.CopyTo(buf, HeaderBytes);
        stream.Write(buf, 0, buf.Length);
        stream.Flush();
    }

    public static byte[] ReadFrame(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[HeaderBytes];
        ReadExactly(stream, header);
        var n = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header);
        if (n < 1 || n > MaxFrameBytes)
        {
            throw new FrameException(HelperCodes.FrameTooLarge, true, "Frame length out of range 1..65536.");
        }

        var body = new byte[n];
        ReadExactly(stream, body);
        return body;
    }

    private static void ReadExactly(Stream stream, byte[] buffer)
    {
        var got = 0;
        while (got < buffer.Length)
        {
            var r = stream.Read(buffer, got, buffer.Length - got);
            if (r <= 0)
            {
                throw new FrameException(HelperCodes.FrameTooLarge, true, "Truncated frame.");
            }

            got += r;
        }
    }
}

// Raised on an invalid frame. Code is an HLP4 error code; CloseConnection means the pipe must be closed (HLP3).
public sealed class FrameException : Exception
{
    public FrameException(string code, bool closeConnection, string message)
        : base(message)
    {
        Code = code;
        CloseConnection = closeConnection;
    }

    public string Code { get; }

    public bool CloseConnection { get; }
}
