// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S02 sec 2.5 + sec 5 D1-D6 (delta vs full), S01 sec 2.6 delta record bytes. D7 deferred (needs transport fakes).
public class DeltaEncoderTests
{
    private const uint Black = 0xFF000000u;

    // B=0xFF G=0xFF R=0x10 A=0xF0 (ARGB layout: A<<24 | R<<16 | G<<8 | B)
    private const uint Px = 0xF010FFFFu;

    private static Bgra32Image Solid(int w, int h, uint argb) =>
        new(w, h, Enumerable.Repeat(argb, w * h).ToArray());

    private static Bgra32Image WithPixels(Bgra32Image src, uint argb, params int[] indices)
    {
        uint[] px = (uint[])src.Pixels.Clone();
        foreach (int i in indices) px[i] = argb;
        return new Bgra32Image(src.Width, src.Height, px);
    }

    private static DeltaEncoder Enc(bool raw = false, bool skipIdle = true, int fullEvery = 60, int maxRuns = 256) =>
        new(new DeltaOptions(FullRefreshEvery: fullEvery, MaxRuns: maxRuns, SkipIdle: skipIdle, RawPixels: raw));

    // Sends the first frame as FULL and records it as held by the device.
    private static void Prime(DeltaEncoder enc, Bgra32Image img)
    {
        FrameDecision d = enc.Encode(null, img);
        Assert.Equal(FrameDecisionKind.Full, d.Kind);
        enc.OnSent(true);
    }

    private static byte[] Head(FrameDecision d, int n) => d.Bytes.Take(n).ToArray();

    // D1: first frame and frames after connect/reconnect/rotation/wake/profile change are FULL.
    [Fact]
    public void D1_FirstFrame_IsFull()
    {
        FrameDecision d = Enc().Encode(null, Solid(4, 4, Black));
        Assert.Equal(FrameDecisionKind.Full, d.Kind);
        Assert.True(d.Bytes.Length > 0);
    }

    [Theory]
    [InlineData(DeltaResetReason.Connect)]
    [InlineData(DeltaResetReason.Reconnect)]
    [InlineData(DeltaResetReason.RotationChange)]
    [InlineData(DeltaResetReason.Wake)]
    [InlineData(DeltaResetReason.ProfileChange)]
    public void D1_AfterResetReason_NextFrameIsFull(DeltaResetReason reason)
    {
        DeltaEncoder enc = Enc();
        Bgra32Image img = Solid(4, 4, Black);
        Prime(enc, img);
        Assert.Equal(FrameDecisionKind.Nothing, enc.Encode(img, img).Kind); // precondition: steady state

        enc.Reset(reason);

        Assert.Equal(FrameDecisionKind.Full, enc.Encode(img, img).Kind);
    }

    // D2: identical frames send nothing (skipIdle) or the no-change buffer; 60th frame after full is FULL.
    [Fact]
    public void D2_IdenticalFrame_SkipIdle_SendsNothing()
    {
        DeltaEncoder enc = Enc(skipIdle: true);
        Bgra32Image img = Solid(4, 4, Black);
        Prime(enc, img);

        FrameDecision d = enc.Encode(img, img);

        Assert.Equal(FrameDecisionKind.Nothing, d.Kind);
        Assert.Empty(d.Bytes);
    }

    [Fact]
    public void D2_IdenticalFrame_NoSkipIdle_NoChangeBuffer()
    {
        DeltaEncoder enc = Enc(skipIdle: false);
        Bgra32Image img = Solid(4, 4, Black);
        Prime(enc, img);

        FrameDecision d = enc.Encode(img, img);

        Assert.Equal(FrameDecisionKind.NoChangeBuffer, d.Kind);
        Assert.Equal(6, d.Bytes.Length);
        Assert.Equal(0x80, d.Bytes[0]);
    }

    [Fact]
    public void D2_FullRefresh_SixtyFirstFrameAfterFull_IsFull()
    {
        DeltaEncoder enc = Enc(fullEvery: 60);
        Bgra32Image img = Solid(4, 4, Black);
        Prime(enc, img); // frame 1

        for (int frame = 2; frame <= 60; frame++)
            Assert.Equal(FrameDecisionKind.Nothing, enc.Encode(img, img).Kind);

        Assert.Equal(FrameDecisionKind.Full, enc.Encode(img, img).Kind); // frame 61 = 60th after full
    }

    // D3: delta record shape (S01 2.6, S9-S11).
    [Fact]
    public void D3_OneChangedPixel_Compact_SingleRecordHeaderWithFlag()
    {
        DeltaEncoder enc = Enc(raw: false);
        Bgra32Image prev = Solid(4, 4, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 5);

        FrameDecision d = enc.Encode(prev, cur);

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10 }, Head(d, 6));
    }

    [Fact]
    public void D3_OneChangedPixel_Raw_FourBytePixel()
    {
        DeltaEncoder enc = Enc(raw: true);
        Bgra32Image prev = Solid(4, 4, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 5);

        FrameDecision d = enc.Encode(prev, cur);

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(new byte[] { 0x80, 0x00, 0x05, 0xFF, 0xFF, 0x10, 0xF0 }, Head(d, 7));
    }

    [Fact]
    public void D3_ThreePixelsFromIndexZero_OneRunStartZeroCountThree()
    {
        DeltaEncoder enc = Enc();
        Bgra32Image prev = Solid(4, 4, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 0, 1, 2);

        FrameDecision d = enc.Encode(prev, cur);

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(
            new byte[] { 0x00, 0x00, 0x00, 0x00, 0x03, 0xFF, 0xFF, 0x10, 0xFF, 0xFF, 0x10, 0xFF, 0xFF, 0x10 },
            Head(d, 14));
    }

    [Fact]
    public void D3_TwoAdjacentPixels_Compact_CountTwoHeaderWithoutFlag()
    {
        DeltaEncoder enc = Enc();
        Bgra32Image prev = Solid(4, 4, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 5, 6);

        FrameDecision d = enc.Encode(prev, cur);

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x05, 0x00, 0x02, 0xFF, 0xFF, 0x10, 0xFF, 0xFF, 0x10 }, Head(d, 11));
    }

    // D4: a 70000-pixel run splits into 65000 + 5000 (headers at byte 0 and at byte 5 + 65000*3).
    [Fact]
    public void D4_LongRun_SplitAt65000()
    {
        DeltaEncoder enc = Enc();
        Bgra32Image prev = Solid(350, 200, Black); // 70000 pixels; full frame = 280000 bytes
        Prime(enc, prev);
        Bgra32Image cur = Solid(350, 200, Px);

        FrameDecision d = enc.Encode(prev, cur);

        Assert.Equal(FrameDecisionKind.Delta, d.Kind);
        Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0xFD, 0xE8 }, Head(d, 5));                 // start 0, count 65000
        Assert.Equal(new byte[] { 0x00, 0xFD, 0xE8, 0x13, 0x88 },
            d.Bytes.Skip(5 + 65000 * 3).Take(5).ToArray());                                   // start 65000, count 5000
    }

    // D5: delta >= full size -> FULL; run count > maxRuns -> FULL.
    [Fact]
    public void D5_DeltaNotSmallerThanFull_SendsFull()
    {
        // RawPixels: full = 12 px * 4 B = 48 bytes. Pattern "2 changed, 1 unchanged" x4:
        // each run = 5-byte header + 2 px * 4 B = 13 bytes; 4 runs = 52 bytes >= 48 -> FULL.
        // (13 / 3 px = 4.33 B/px > 4 B/px full.)
        DeltaEncoder enc = Enc(raw: true);
        Bgra32Image prev = Solid(12, 1, Black); // full = 48 bytes (BGRA)
        Prime(enc, prev);
        int[] changed = { 0, 1, 3, 4, 6, 7, 9, 10 };
        Bgra32Image cur = WithPixels(prev, Px, changed);

        Assert.Equal(FrameDecisionKind.Full, enc.Encode(prev, cur).Kind);
    }

    [Fact]
    public void D5_RunCountAboveMaxRuns_SendsFull()
    {
        DeltaEncoder enc = Enc(maxRuns: 2);
        Bgra32Image prev = Solid(16, 16, Black); // 3 runs = 18 bytes, well below full (1024)
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 0, 2, 4);

        Assert.Equal(FrameDecisionKind.Full, enc.Encode(prev, cur).Kind);
    }

    [Fact]
    public void D5_RunCountWithinMaxRuns_SendsDelta()
    {
        DeltaEncoder enc = Enc(maxRuns: 3);
        Bgra32Image prev = Solid(16, 16, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 0, 2, 4);

        Assert.Equal(FrameDecisionKind.Delta, enc.Encode(prev, cur).Kind);
    }

    // D6: device resync flag and send failure force the next frame FULL.
    [Fact]
    public void D6_DeviceResync_NextFrameIsFull()
    {
        DeltaEncoder enc = Enc();
        Bgra32Image img = Solid(4, 4, Black);
        Prime(enc, img);
        Assert.Equal(FrameDecisionKind.Nothing, enc.Encode(img, img).Kind); // precondition

        enc.Reset(DeltaResetReason.DeviceResync);

        Assert.Equal(FrameDecisionKind.Full, enc.Encode(img, img).Kind);
    }

    [Fact]
    public void D6_SendFailure_NextFrameIsFull()
    {
        DeltaEncoder enc = Enc();
        Bgra32Image prev = Solid(4, 4, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 5);
        Assert.Equal(FrameDecisionKind.Delta, enc.Encode(prev, cur).Kind); // precondition

        enc.OnSent(false);

        Assert.Equal(FrameDecisionKind.Full, enc.Encode(cur, cur).Kind);
    }

    [Fact]
    public void D6_SendSuccess_DoesNotForceFull()
    {
        DeltaEncoder enc = Enc();
        Bgra32Image prev = Solid(4, 4, Black);
        Prime(enc, prev);
        Bgra32Image cur = WithPixels(prev, Px, 5);
        Assert.Equal(FrameDecisionKind.Delta, enc.Encode(prev, cur).Kind);

        enc.OnSent(true);

        Assert.Equal(FrameDecisionKind.Nothing, enc.Encode(cur, cur).Kind);
    }
}
