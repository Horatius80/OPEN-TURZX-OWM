// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S01 2.6a "Delta tick" + 2.4 op 207 poll: before each delta tick the host sends op 207 (0xCF) and reads the reply;
// a reply containing needReSend:1 makes the NEXT tick a full restart (0xC8, encoder reset DeltaResetReason.DeviceResync).
// Rig: real FramePipelineController + real SerialTransport over a fake ISerialPort (no hardware).
// RED: FramePipelineState.cs Tick() never calls SerialTransport.Poll(), so no 0xCF is written and needReSend is ignored.
public class FramePipelinePollTests
{
    private const uint Marker = 0xFF112233u; // source canvas (0,0) before the change
    private const uint Fill = 0xFF000000u;
    private const uint Moved = 0xFF445566u;  // source canvas (0,0) after the first change
    private const uint Moved2 = 0xFF778899u; // source canvas (0,0) after the second change
    private const byte OpFull = 0xC8;
    private const byte OpDelta = 0xCC;
    private const byte OpPoll = 0xCF;
    private const string NeedReSendReply = "needReSend:1|renderCnt:0|theme:x";

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    // Fake ISerialPort: scripted read replies (empty = timeout), recorded writes.
    private sealed class FakeSerialPort : ISerialPort
    {
        public List<byte[]> Writes { get; } = new();
        public Queue<byte[]> Replies { get; } = new();

        public bool Open(SerialPortSettings settings) => true;
        public void Close() { }

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add((byte[])data.Clone());
            return true;
        }

        public byte[] Read(int length, int timeoutMs) =>
            Replies.Count > 0 ? Replies.Dequeue() : Array.Empty<byte>();

        public void ClearWrites() => Writes.Clear();
    }

    private sealed class NoDelay : IDelay
    {
        public void Sleep(int ms) { }
    }

    private sealed class NoRestart : IUsbDeviceRestarter
    {
        public bool Restart() => true;
    }

    private sealed class Src : IFrameSource
    {
        public Bgra32Image Img { get; set; } = new(1, 1, new uint[] { Fill });
        public Bgra32Image RenderNext() => Img;
    }

    private static Bgra32Image Canvas(int w, int h, uint origin)
    {
        var px = new uint[w * h];
        Array.Fill(px, Fill);
        px[0] = origin;
        return new Bgra32Image(w, h, px);
    }

    private static void RunFor(Clock clock, FramePipelineController ctrl, long ms, long step = 10)
    {
        for (long t = 0; t < ms; t += step)
        {
            clock.Advance(step);
            ctrl.Tick();
        }
    }

    // Frame-path command headers in write order: packet = [op, 0xEF, 0x69, ...]. Keeps only 0xC8 full, 0xCC delta, 0xCF poll
    // (handshake 0x01, brightness 0x7B and data packets are excluded).
    private static List<byte> FrameOps(FakeSerialPort port) =>
        port.Writes
            .Where(w => w.Length > 2 && w[1] == 0xEF && w[2] == 0x69 && (w[0] == OpFull || w[0] == OpDelta || w[0] == OpPoll))
            .Select(w => w[0])
            .ToList();

    // Builds the rig and sends the first FULL frame. The handshake reply is queued before Start (Open reads it).
    private static (FakeSerialPort Port, Clock Clock, Src Src, FramePipelineController Ctrl) StartWithFullFrame(Action<string>? tickLog = null)
    {
        var clock = new Clock();
        var port = new FakeSerialPort();
        port.Replies.Enqueue(System.Text.Encoding.UTF8.GetBytes("chs_5inch.dev1 rom1.92"));
        var transport = new SerialTransport(port, new FakeSerialPort(), new NoDelay(), new NoRestart(),
            new FrameDeviceSettings(SleepMode: false));
        var src = new Src { Img = Canvas(480, 480, Marker) };
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), transport, new FrameDeviceSettings(),
            tickLog: tickLog);

        ctrl.Start(src, 0);
        port.ClearWrites(); // drop open/handshake/brightness/rotation writes so only frame traffic is observed
        RunFor(clock, ctrl, 10);
        Assert.NotEmpty(FrameOps(port));
        Assert.Equal(OpFull, FrameOps(port)[0]);
        port.ClearWrites();
        return (port, clock, src, ctrl);
    }

    // (a) after the FULL frame, a changed-frame tick polls op 207 before it sends the 0xCC delta header.
    [Fact]
    public void Delta_tick_polls_op_207_before_delta()
    {
        var (port, clock, src, ctrl) = StartWithFullFrame();

        src.Img = Canvas(480, 480, Moved);
        RunFor(clock, ctrl, 1100);

        List<byte> ops = FrameOps(port);
        Assert.Contains(OpDelta, ops);
        int pollAt = ops.IndexOf(OpPoll);
        int deltaAt = ops.IndexOf(OpDelta);
        Assert.True(pollAt >= 0, $"no op 207 (0xCF) poll was written before the delta; header ops were [{string.Join(",", ops.Select(o => "0x" + o.ToString("X2")))}]");
        Assert.True(pollAt < deltaAt, $"op 207 poll at header {pollAt} is not before the 0xCC delta at header {deltaAt}");
    }

    // (b) poll reply needReSend:1 -> the tick after the delta is a full restart (0xC8), not another 0xCC delta.
    [Fact]
    public void NeedReSend_reply_makes_next_tick_full()
    {
        var (port, clock, src, ctrl) = StartWithFullFrame();

        // Queued after the FULL so the handshake and the FULL restart's discard read never consume it.
        port.Replies.Enqueue(System.Text.Encoding.UTF8.GetBytes(NeedReSendReply));
        src.Img = Canvas(480, 480, Moved);
        RunFor(clock, ctrl, 1100);
        Assert.Contains(OpDelta, FrameOps(port));

        port.ClearWrites();
        src.Img = Canvas(480, 480, Moved2);
        RunFor(clock, ctrl, 1100);

        List<byte> ops = FrameOps(port);
        Assert.NotEmpty(ops);
        Assert.True(ops[0] == OpFull,
            $"needReSend:1 did not force a full restart on the next tick: first frame header was 0x{ops[0]:X2}, expected 0x{OpFull:X2}");
    }

    // Tick log (S01 2.6a + 2.4), captured through the controller's tickLog seam.
    // Pinned tokens: tick 1 "reason=initial"; delta with reply "needReSend:0|renderCnt:7|theme:x" -> "poll=renderCnt:7,needReSend:0";
    // delta with no reply -> "poll=none"; tick after needReSend:1 -> Full with "reason=DeviceResync".
    [Fact]
    public void Tick_log_shows_poll_result_on_delta_and_reason_on_full()
    {
        var lines = new List<string>();
        var (port, clock, src, ctrl) = StartWithFullFrame(tickLog: lines.Add); // tick 1: full, reason=initial

        // Each source change makes the next tick a Delta; one 1100 ms window = one tick (as in the tests above).
        // One queued reply per op 207 poll, in tick order. Empty queue = the device sends no reply.
        port.Replies.Enqueue(System.Text.Encoding.UTF8.GetBytes("needReSend:0|renderCnt:7|theme:x")); // tick 2 reply
        src.Img = Canvas(480, 480, Moved);
        RunFor(clock, ctrl, 1100);

        src.Img = Canvas(480, 480, Moved2); // tick 3: no reply queued
        RunFor(clock, ctrl, 1100);

        port.Replies.Enqueue(System.Text.Encoding.UTF8.GetBytes(NeedReSendReply)); // tick 4 reply
        src.Img = Canvas(480, 480, 0xFF0A0B0Cu);
        RunFor(clock, ctrl, 1100);

        src.Img = Canvas(480, 480, 0xFF0D0E0Fu); // tick 5: full restart after needReSend:1
        RunFor(clock, ctrl, 1100);

        Assert.True(lines.Count >= 5, $"expected 'frame tick n=' lines for ticks 1-5, got {lines.Count}");
        string At(int n) => lines.FirstOrDefault(l => l.Contains($"frame tick n={n} ", StringComparison.Ordinal))
            ?? $"<no 'frame tick n={n} ' line>";
        Assert.Contains("reason=initial", At(1));
        Assert.Contains("decision=Delta", At(2));
        Assert.Contains("poll=renderCnt:7,needReSend:0", At(2));
        Assert.Contains("decision=Delta", At(3));
        Assert.Contains("poll=none", At(3));
        Assert.Contains("decision=Delta", At(4));
        Assert.Contains("decision=Full", At(5));
        Assert.Contains("reason=DeviceResync", At(5));
    }
}
