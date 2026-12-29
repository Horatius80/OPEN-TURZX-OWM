// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 3.3 Hi1-Hi7 (HID mode switch, fake IHidDevice, no hardware).
// RED: HidModeSwitch.cs is signature-only; tests are expected to fail with NotImplementedException.
// Mode-switch token value (H-H1) is UNVERIFIED and not asserted; only the length/prefix relation is.
public class HidModeSwitchTests
{
    private const string Code = "VID_1A86&PID_AD11";

    // Fake IHidDevice: scripted reply (null = timeout), recorded writes and reads.
    private sealed class FakeHid : IHidDevice
    {
        public List<byte[]> Writes { get; } = new();
        public List<(int Length, int Timeout)> Reads { get; } = new();
        public byte[]? Reply { get; set; }
        public bool WriteOk { get; set; } = true;

        public bool Write(byte[] report)
        {
            Writes.Add(report);
            return WriteOk;
        }

        public byte[]? Read(int length, int timeoutMs)
        {
            Reads.Add((length, timeoutMs));
            return Reply;
        }
    }

    private static byte[] ReplyWith(byte b3)
    {
        var r = new byte[64];
        r[3] = b3;
        return r;
    }

    [Fact]
    public void Hi1_query_request_is_AA_55_33_padded_to_64()
    {
        var dev = new FakeHid();
        new HidModeSwitch(dev).Identify();
        Assert.Single(dev.Writes);
        var q = dev.Writes[0];
        Assert.Equal(64, q.Length);
        Assert.Equal(new byte[] { 0xAA, 0x55, 0x33 }, q[0..3]);
        for (int i = 3; i < 64; i++) Assert.Equal(0, q[i]);
    }

    [Theory]
    [InlineData(0x50, "5inch")]
    [InlineData(0x88, "88inch")]
    [InlineData(0x80, "8inch")]
    [InlineData(0x46, "46inch")]
    public void Hi2_reply_byte3_maps_to_panel_name(int code, string expected)
    {
        var dev = new FakeHid { Reply = ReplyWith((byte)code) };
        Assert.Equal(expected, new HidModeSwitch(dev).Identify());
        Assert.Equal(1000, dev.Reads.Single().Timeout);
    }

    [Fact]
    public void Hi3_no_reply_within_1000_yields_88inch()
    {
        var dev = new FakeHid { Reply = null };
        Assert.Equal("88inch", new HidModeSwitch(dev).Identify());
        Assert.Equal(1000, dev.Reads.Single().Timeout);
    }

    [Fact]
    public void Hi3_write_failure_yields_unknown()
    {
        var dev = new FakeHid { WriteOk = false, Reply = ReplyWith(0x50) };
        Assert.Equal("unknown", new HidModeSwitch(dev).Identify());
    }

    [Fact]
    public void Hi4_unknown_byte3_does_not_throw_and_yields_unknown()
    {
        var dev = new FakeHid { Reply = ReplyWith(0x11) };
        Assert.Equal("unknown", new HidModeSwitch(dev).Identify());
    }

    [Fact]
    public void Hi5_SwitchToMonitorMode_writes_64B_and_9B_5f3759df_and_returns_false_on_failure()
    {
        var dev = new FakeHid();
        var link = new HidModeSwitch(dev);
        Assert.True(link.SwitchToMonitorMode());
        Assert.Equal(2, dev.Writes.Count);
        Assert.Equal(64, dev.Writes[0].Length);
        var expected = new byte[] { 0x35, 0x66, 0x33, 0x37, 0x35, 0x39, 0x64, 0x66 };
        Assert.Equal(expected, dev.Writes[0][..8]);
        Assert.All(dev.Writes[0][8..], b => Assert.Equal(0, b));
        Assert.Equal(9, dev.Writes[1].Length);
        Assert.Equal(0x00, dev.Writes[1][0]);
        Assert.Equal(expected, dev.Writes[1][1..]);

        var fail = new FakeHid { WriteOk = false };
        Assert.False(new HidModeSwitch(fail).SwitchToMonitorMode());
    }

    [Fact]
    public void Hi6_frame_brightness_rotation_sleep_return_false_and_write_nothing()
    {
        var dev = new FakeHid();
        IDeviceLink link = new HidModeSwitch(dev);
        Assert.False(link.Send(FrameDecisionKind.Full, new byte[] { 1, 2, 3 }));
        Assert.False(link.SetBrightness(50));
        Assert.False(link.SetRotation(90));
        Assert.False(link.PowerOff());
        Assert.False(link.Wake());
        Assert.Empty(dev.Writes);
        Assert.Empty(dev.Reads);
    }

    [Fact]
    public void Hi7_path_matches_code_and_third_segment_serial_only()
    {
        const string path = @"\\?\USB#VID_1A86&PID_AD11#5&1A2B3C4D&0&1#{a5dcbf10-6530-11d2-901f-00c04fb951ed}";
        Assert.True(HidModeSwitch.MatchesDevicePath(path, Code, "5&1A2B3C4D&0&1"));
        Assert.False(HidModeSwitch.MatchesDevicePath(path, Code, "5&DEADBEEF&0&1"));
    }

}