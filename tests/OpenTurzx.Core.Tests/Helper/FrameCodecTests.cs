// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP12 HLP-T1 (round-trip, lengths 1 and 65536) and HLP-T2 (0, 65537, truncated -> frame-too-large/close).
// MemoryStream only. Headless.
public sealed class FrameCodecTests
{
    private static byte[] Pattern(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < length; i++)
        {
            data[i] = (byte)(i % 251);
        }

        return data;
    }

    [Fact]
    public void HLP_T1_RoundTrip_Length1_WritesLittleEndianHeaderAndReturnsPayload()
    {
        var payload = new byte[] { 0x7B };
        using var ms = new MemoryStream();

        FrameCodec.WriteFrame(ms, payload);

        var wire = ms.ToArray();
        Assert.Equal(5, wire.Length);
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, wire[..4]);

        ms.Position = 0;
        var read = FrameCodec.ReadFrame(ms);
        Assert.Equal(payload, read);
    }

    [Fact]
    public void HLP_T1_RoundTrip_Length65536_WritesLittleEndianHeaderAndReturnsPayload()
    {
        var payload = Pattern(65536);
        using var ms = new MemoryStream();

        FrameCodec.WriteFrame(ms, payload);

        var wire = ms.ToArray();
        Assert.Equal(4 + 65536, wire.Length);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x00 }, wire[..4]);

        ms.Position = 0;
        var read = FrameCodec.ReadFrame(ms);
        Assert.Equal(payload.Length, read.Length);
        Assert.Equal(payload, read);
    }

    [Fact]
    public void HLP_T2_ReadFrame_Length0_ThrowsFrameTooLargeAndRequestsClose()
    {
        using var ms = new MemoryStream(new byte[] { 0, 0, 0, 0 });

        var ex = Assert.Throws<FrameException>(() => FrameCodec.ReadFrame(ms));

        Assert.Equal(HelperCodes.FrameTooLarge, ex.Code);
        Assert.True(ex.CloseConnection);
    }

    [Fact]
    public void HLP_T2_ReadFrame_Length65537_RejectedFromHeaderAloneAndRequestsClose()
    {
        // Header only: 65537 = 0x00010001. Reader must reject before reading any body.
        using var ms = new MemoryStream(new byte[] { 0x01, 0x00, 0x01, 0x00 });

        var ex = Assert.Throws<FrameException>(() => FrameCodec.ReadFrame(ms));

        Assert.Equal(HelperCodes.FrameTooLarge, ex.Code);
        Assert.True(ex.CloseConnection);
        Assert.Equal(4, ms.Position);
    }

    [Fact]
    public void HLP_T2_ReadFrame_TruncatedBody_ThrowsFrameTooLargeAndRequestsClose()
    {
        // Header declares 10 bytes, only 5 follow.
        using var ms = new MemoryStream(new byte[] { 10, 0, 0, 0, 1, 2, 3, 4, 5 });

        var ex = Assert.Throws<FrameException>(() => FrameCodec.ReadFrame(ms));

        Assert.Equal(HelperCodes.FrameTooLarge, ex.Code);
        Assert.True(ex.CloseConnection);
    }
}
