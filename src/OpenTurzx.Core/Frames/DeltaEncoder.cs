// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Core.Frames;

// S02 sec 2.5 + S01 sec 2.6 delta op (204).

public enum DeltaResetReason { Connect, Reconnect, RotationChange, Wake, ProfileChange, DeviceResync }

public enum FrameDecisionKind { Full, Delta, Nothing, NoChangeBuffer }

public sealed record FrameDecision(FrameDecisionKind Kind, byte[] Bytes);

public sealed record DeltaOptions(int FullRefreshEvery = 60, int MaxRuns = 256, bool SkipIdle = true, bool RawPixels = false);

public sealed class DeltaEncoder
{
    private const int MaxRunLength = 65000;
    private readonly DeltaOptions _o;
    private bool _forceFull = true;
    private int _framesSinceFull;
    private bool _haveFrame;

    public DeltaEncoder(DeltaOptions? options = null) => _o = options ?? new DeltaOptions();

    // Marks the next frame as FULL (S02 2.5 reset triggers).
    public void Reset(DeltaResetReason reason) => _forceFull = true;

    // Reports the outcome of the last sent frame: success -> prev := current (caller); failure -> next frame FULL.
    public void OnSent(bool success)
    {
        if (!success) _forceFull = true;
    }

    // prev = last frame the device holds (null = none). Returns the decision and the bytes to send.
    public FrameDecision Encode(Bgra32Image? prev, Bgra32Image cur)
    {
        if (_haveFrame) _framesSinceFull++;
        _haveFrame = true;

        bool full = _forceFull || prev is null || prev.Width != cur.Width || prev.Height != cur.Height
            || (_o.FullRefreshEvery > 0 && _framesSinceFull >= _o.FullRefreshEvery);
        if (!full)
        {
            FrameDecision? d = TryDelta(prev!, cur);
            if (d is not null) return d;
        }
        return MakeFull(cur);
    }

    private FrameDecision MakeFull(Bgra32Image cur)
    {
        _forceFull = false;
        _framesSinceFull = 0;
        byte[] b = new byte[cur.Pixels.Length * 4];
        for (int i = 0; i < cur.Pixels.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(i * 4), cur.Pixels[i]);
        return new FrameDecision(FrameDecisionKind.Full, b);
    }

    // Returns null when a FULL frame must be sent instead.
    private FrameDecision? TryDelta(Bgra32Image prev, Bgra32Image cur)
    {
        uint[] a = prev.Pixels, c = cur.Pixels;
        int pxSize = _o.RawPixels ? 4 : 3;
        long fullSize = (long)c.Length * 4;
        var buf = new List<byte>();
        int runs = 0, i = 0, n = c.Length;
        while (i < n)
        {
            if (a[i] == c[i]) { i++; continue; }
            int start = i, len = 0;
            while (i < n && a[i] != c[i] && len < MaxRunLength) { i++; len++; }
            runs++;
            if (_o.MaxRuns > 0 && runs > _o.MaxRuns) return null; // MaxRuns 0 = unlimited (S01 2.6a serial)
            buf.Add((byte)(start >> 16)); buf.Add((byte)(start >> 8)); buf.Add((byte)start);
            if (len == 1) buf[^3] |= 0x80;
            else { buf.Add((byte)(len >> 8)); buf.Add((byte)len); }
            for (int k = start; k < start + len; k++) AddPixel(buf, c[k]);
            if (_o.MaxRuns > 0 && buf.Count + 2 >= fullSize) return null;
        }
        if (runs == 0)
            return _o.SkipIdle
                ? new FrameDecision(FrameDecisionKind.Nothing, Array.Empty<byte>())
                : new FrameDecision(FrameDecisionKind.NoChangeBuffer, new byte[] { 0x80, 0, 0, 0, 0, 0 });
        buf.Add(0xEF); buf.Add(0x69);
        return new FrameDecision(FrameDecisionKind.Delta, buf.ToArray());
    }

    private void AddPixel(List<byte> buf, uint p)
    {
        byte bl = (byte)p, g = (byte)(p >> 8), r = (byte)(p >> 16), al = (byte)(p >> 24);
        if (_o.RawPixels) { buf.Add(bl); buf.Add(g); buf.Add(r); buf.Add(al); return; }
        Span<byte> c = stackalloc byte[3];
        PixelConvert.PackCompact(p, c);
        buf.Add(c[0]); buf.Add(c[1]); buf.Add(c[2]);
    }
}
