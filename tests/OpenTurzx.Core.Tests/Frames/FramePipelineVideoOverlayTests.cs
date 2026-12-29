// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// T097 (T096 S2): video themes route Full frames to IVideoOverlayLink.SendFullFrame (op 202 + 208); deltas stay op 204.
public class FramePipelineVideoOverlayTests
{
    private const uint Fill = 0xFF000000u;

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class Src : IFrameSource
    {
        public Bgra32Image Img { get; set; } = Canvas(0xFF112233u);
        public Bgra32Image RenderNext() => Img;
    }

    private static Bgra32Image Canvas(uint origin)
    {
        var px = new uint[480 * 480];
        Array.Fill(px, Fill);
        px[0] = origin;
        return new Bgra32Image(480, 480, px);
    }

    private class Link : IDeviceLink, IDeviceIdentity
    {
        public Link(string panel) { PanelName = panel; }
        public string? PanelName { get; }
        public string? RomVersion => "1.90";
        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public List<string> Calls { get; } = new();
        public bool FailOverlay { get; set; }
        public bool Open() => true;
        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) { Calls.Add("Send:" + kind); return true; }
    }

    private sealed class OverlayLink : Link, IVideoOverlayLink
    {
        public OverlayLink(string panel) : base(panel) { }
        public bool SendFullFrame(Bgra32Image frame) { Calls.Add("Overlay"); return !FailOverlay; }
    }

    private static (FramePipelineController Ctrl, Clock Clock, Src Src) Rig(Link link, bool video)
    {
        var clock = new Clock();
        var src = new Src();
        var ctrl = new FramePipelineController(clock, () => TimeSpan.FromHours(12), link, new FrameDeviceSettings());
        ctrl.SetThemeHasVideo(video);
        ctrl.Start(src, 0);
        return (ctrl, clock, src);
    }

    private static void Run(Clock clock, FramePipelineController ctrl, long ms)
    {
        for (long t = 0; t < ms; t += 10) { clock.Advance(10); ctrl.Tick(); }
    }

    [Fact]
    public void Video_theme_full_frame_goes_to_SendFullFrame_not_Send()
    {
        var link = new OverlayLink("34inch");
        var (ctrl, clock, _) = Rig(link, true);
        Run(clock, ctrl, 10);
        Assert.Equal("Overlay", Assert.Single(link.Calls));
    }

    [Fact]
    public void Non_video_theme_uses_normal_full_send()
    {
        var link = new OverlayLink("34inch");
        var (ctrl, clock, _) = Rig(link, false);
        Run(clock, ctrl, 10);
        Assert.Equal("Send:Full", Assert.Single(link.Calls));
    }

    [Fact]
    public void Video_theme_on_link_without_seam_falls_back_to_normal_full_send()
    {
        var link = new Link("34inch");
        var (ctrl, clock, _) = Rig(link, true);
        Run(clock, ctrl, 10);
        Assert.Equal("Send:Full", Assert.Single(link.Calls));
    }

    [Fact]
    public void Video_theme_on_wide_gate_panel_keeps_normal_full_send()
    {
        var link = new OverlayLink("88inch");
        var (ctrl, clock, _) = Rig(link, true);
        Run(clock, ctrl, 10);
        Assert.Equal("Send:Full", Assert.Single(link.Calls));
    }

    [Fact]
    public void Video_theme_deltas_stay_Send_Delta_after_overlay_full()
    {
        var link = new OverlayLink("34inch");
        var (ctrl, clock, src) = Rig(link, true);
        Run(clock, ctrl, 10);
        src.Img = Canvas(0xFF445566u);
        Run(clock, ctrl, 1100);
        Assert.Equal(new[] { "Overlay", "Send:Delta" }, link.Calls.GetRange(0, 2));
    }

    [Fact]
    public void Theme_switch_from_video_to_non_video_resets_flag_via_ApplyTheme()
    {
        var link = new OverlayLink("34inch");
        var (ctrl, clock, src) = Rig(link, true);
        Run(clock, ctrl, 10);
        ctrl.SetThemeHasVideo(false);
        ctrl.ApplyTheme(src, 0);
        Run(clock, ctrl, 100);
        Assert.Contains("Send:Full", link.Calls);
    }

    [Fact]
    public void Overlay_send_failure_does_not_throw_and_next_tick_retries_full()
    {
        var link = new OverlayLink("34inch") { FailOverlay = true };
        var (ctrl, clock, _) = Rig(link, true);
        Run(clock, ctrl, 300);
        Assert.True(link.Calls.FindAll(c => c == "Overlay").Count >= 1);
        Assert.DoesNotContain("Send:Delta", link.Calls);
    }

    [Fact]
    public void OverlayVideoActive_Default_False()
    {
        var ctrl = new FramePipelineController(new Clock(), () => TimeSpan.FromHours(12), new OverlayLink("34inch"), new FrameDeviceSettings());
        Assert.False(ctrl.OverlayVideoActive);
    }

    [Fact]
    public void OverlayVideoActive_VideoOnSerialNonWide_True()
    {
        var (ctrl, _, _) = Rig(new OverlayLink("34inch"), true);
        Assert.True(ctrl.OverlayVideoActive);
    }

    [Fact]
    public void OverlayVideoActive_NonVideoTheme_False()
    {
        var (ctrl, _, _) = Rig(new OverlayLink("34inch"), false);
        Assert.False(ctrl.OverlayVideoActive);
    }

    [Fact]
    public void OverlayVideoActive_WideGatePanel_False()
    {
        var (ctrl, _, _) = Rig(new OverlayLink("88inch"), true);
        Assert.False(ctrl.OverlayVideoActive);
    }

    [Fact]
    public void OverlayVideoActive_LinkWithoutOverlaySeam_False()
    {
        var (ctrl, _, _) = Rig(new Link("34inch"), true);
        Assert.False(ctrl.OverlayVideoActive);
    }

    [Fact]
    public void OverlayVideoActive_ResetsAfterVideoToNonVideoThemeSwitch()
    {
        var (ctrl, _, src) = Rig(new OverlayLink("34inch"), true);
        Assert.True(ctrl.OverlayVideoActive);
        ctrl.SetThemeHasVideo(false);
        ctrl.ApplyTheme(src, 0);
        Assert.False(ctrl.OverlayVideoActive);
    }
}
