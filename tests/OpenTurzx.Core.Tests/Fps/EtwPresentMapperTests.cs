// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.Core.Tests.Fps;

// S13 sec 9 PL3 RED: EtwPresentMapper numeric id/task/opcode table, payload by field name.
// Fake payload getter, no ETW types; headless.
public sealed class EtwPresentMapperTests
{
    private const string Dxgi = "Microsoft-Windows-DXGI";
    private const string D3d9 = "Microsoft-Windows-D3D9";
    private const string DxgKrnl = "Microsoft-Windows-DxgKrnl";
    private const string Win32k = "Microsoft-Windows-Win32k";
    private const int Pid = 4242;
    private const int Tid = 7;
    private const double Ts = 100.5;

    private static Func<string, object?> Fields(params (string Name, object? Value)[] kv)
    {
        var d = kv.ToDictionary(x => x.Name, x => x.Value);
        return name => d.TryGetValue(name, out var v) ? v : null;
    }

    private static readonly Func<string, object?> NoFields = _ => null;

    private static RawPresent Must(RawPresent? r)
    {
        Assert.NotNull(r);
        return r!;
    }

    [Fact]
    public void Dxgi_Id42_Start_MapsSwapchainFromPIDXGISwapChain()
    {
        var r = Must(EtwPresentMapper.Map(Dxgi, 42, 0, 1, Ts, Pid, Tid, Fields(("pIDXGISwapChain", 0x1234L))));

        Assert.Equal(PresentLayer.Dxgi, r.Layer);
        Assert.Equal(RawPresentKind.Start, r.Kind);
        Assert.Equal(Ts, r.QpcMs);
        Assert.Equal(Pid, r.Pid);
        Assert.Equal(Tid, r.ThreadId);
        Assert.Equal(0x1234L, r.Swapchain);
        Assert.False(r.Failed);
    }

    [Fact]
    public void Dxgi_Id43_Stop_NegativeHResult_IsFailed()
    {
        var r = Must(EtwPresentMapper.Map(Dxgi, 43, 0, 2, Ts, Pid, Tid, Fields(("Result", unchecked((int)0x887A0005)))));

        Assert.Equal(RawPresentKind.Stop, r.Kind);
        Assert.True(r.Failed);
    }

    [Fact]
    public void Dxgi_Id43_Stop_ZeroAndOccludedResult_AreNotFailed()
    {
        var ok = Must(EtwPresentMapper.Map(Dxgi, 43, 0, 2, Ts, Pid, Tid, Fields(("Result", 0))));
        var occluded = Must(EtwPresentMapper.Map(Dxgi, 43, 0, 2, Ts, Pid, Tid, Fields(("Result", 0x087A0001))));

        Assert.Equal(RawPresentKind.Stop, ok.Kind);
        Assert.False(ok.Failed);
        Assert.False(occluded.Failed);
    }

    [Fact]
    public void D3d9_Task1_Opcode1_MapsToStart_WithPSwapchain()
    {
        // Event id UNVERIFIED (S13 sec 9): mapping keys on task/opcode, so id is passed as 0.
        var r = Must(EtwPresentMapper.Map(D3d9, 0, 1, 1, Ts, Pid, Tid, Fields(("pSwapchain", 0x55L))));

        Assert.Equal(PresentLayer.D3d9, r.Layer);
        Assert.Equal(RawPresentKind.Start, r.Kind);
        Assert.Equal(0x55L, r.Swapchain);
    }

    [Fact]
    public void D3d9_Task1_Opcode2_MapsToStop_WithNegativeResult_IsFailed()
    {
        var r = Must(EtwPresentMapper.Map(D3d9, 0, 1, 2, Ts, Pid, Tid, Fields(("pSwapchain", 0x55L), ("Result", unchecked((int)0x887A0005)))));

        Assert.Equal(PresentLayer.D3d9, r.Layer);
        Assert.Equal(RawPresentKind.Stop, r.Kind);
        Assert.Equal(0x55L, r.Swapchain);
        Assert.True(r.Failed);
    }

    [Fact]
    public void D3d9_Task1_MissingPSwapchain_UsesZeroSwapchain()
    {
        var r = Must(EtwPresentMapper.Map(D3d9, 0, 1, 1, Ts, Pid, Tid, NoFields));

        Assert.Equal(PresentLayer.D3d9, r.Layer);
        Assert.Equal(RawPresentKind.Start, r.Kind);
        Assert.Equal(0L, r.Swapchain);
    }

    [Fact]
    public void DxgKrnl_Id184_MapsToKernel_WithHContextAsSwapchain()
    {
        var r = Must(EtwPresentMapper.Map(DxgKrnl, 184, 0, 0, Ts, Pid, Tid, Fields(("hContext", 0x9ABCL))));

        Assert.Equal(PresentLayer.DxgKrnl, r.Layer);
        Assert.Equal(RawPresentKind.Kernel, r.Kind);
        Assert.Equal(0x9ABCL, r.Swapchain);
    }

    [Theory]
    [InlineData(9, "flip")]
    [InlineData(8, "flip")]
    [InlineData(7, "composed")]
    [InlineData(6, "composed")]
    [InlineData(2, "composed")]
    [InlineData(0, "unknown")]
    public void DxgKrnl_Id215_ModeOnly_MapsModelToMode(int model, string expectedMode)
    {
        // Model map UNVERIFIED (S13 sec 9): table values are the ruling, not live-confirmed.
        var r = Must(EtwPresentMapper.Map(DxgKrnl, 215, 0, 0, Ts, Pid, Tid, Fields(("Model", model))));

        Assert.Equal(RawPresentKind.ModeOnly, r.Kind);
        Assert.Equal(expectedMode, r.Mode);
    }

    [Fact]
    public void Win32k_AnyId_ReturnsNull()
    {
        // Win32k carries no per-app frame event (DWM-only): every id is unmapped.
        Assert.Null(EtwPresentMapper.Map(Win32k, 412, 0, 0, Ts, Pid, Tid, NoFields));
        Assert.Null(EtwPresentMapper.Map(Win32k, 151, 0, 0, Ts, Pid, Tid, NoFields));
        Assert.Null(EtwPresentMapper.Map(Win32k, 201, 0, 0, Ts, Pid, Tid, NoFields));
    }

    [Fact]
    public void UnknownProviderOrId_ReturnsNull()
    {
        Assert.Null(EtwPresentMapper.Map("Microsoft-Windows-Kernel-Process", 42, 0, 1, Ts, Pid, Tid, NoFields));
        Assert.Null(EtwPresentMapper.Map(Dxgi, 99, 0, 0, Ts, Pid, Tid, NoFields));
        Assert.Null(EtwPresentMapper.Map(DxgKrnl, 999, 0, 0, Ts, Pid, Tid, NoFields));
    }

    [Fact]
    public void MissingPayloadFields_UseDefaults_AndDoNotThrow()
    {
        var stop = Must(EtwPresentMapper.Map(Dxgi, 43, 0, 2, Ts, Pid, Tid, NoFields));
        var start = Must(EtwPresentMapper.Map(Dxgi, 42, 0, 1, Ts, Pid, Tid, NoFields));
        var mode = Must(EtwPresentMapper.Map(DxgKrnl, 215, 0, 0, Ts, Pid, Tid, NoFields));

        Assert.Equal(RawPresentKind.Stop, stop.Kind);
        Assert.False(stop.Failed);
        Assert.Equal(0L, start.Swapchain);
        Assert.Equal("unknown", mode.Mode);
    }

    [Fact]
    public void ProviderName_MatchesCaseInsensitive()
    {
        var dxgi = Must(EtwPresentMapper.Map("microsoft-windows-dxgi", 42, 0, 1, Ts, Pid, Tid, Fields(("pIDXGISwapChain", 1L))));
        var krnl = Must(EtwPresentMapper.Map("MICROSOFT-WINDOWS-DXGKRNL", 184, 0, 0, Ts, Pid, Tid, Fields(("hContext", 2L))));

        Assert.Equal(PresentLayer.Dxgi, dxgi.Layer);
        Assert.Equal(PresentLayer.DxgKrnl, krnl.Layer);
    }
}
