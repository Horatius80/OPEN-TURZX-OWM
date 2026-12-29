// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 ADLX process-wide lifetime + null guards (RED).
// Needs the internal seam: AdlxGpuDevices(AdlxEntryPoints entry), where
// AdlxEntryPoints(nint Library, nint QueryFullVersion, nint Initialize, nint Terminate, Action<nint>? FreeLibrary).
// Fake ADLX vtables live in unmanaged memory; no driver, no amdadlx64.dll.
[Collection("Adlx")]
public sealed class AdlxLifetimeTests : IDisposable
{
    public AdlxLifetimeTests() => FakeAdlx.Reset();

    // Shared ADLX holder is process-wide; every test must leave its refcount at 0.
    public void Dispose() => AdlxRefCount.AssertReleased();

    [Fact]
    public void TwoInstances_DisposeFirst_SecondKeepsDevices_TerminateDeferred()
    {
        var a = new AdlxGpuDevices(FakeAdlx.Entry());
        var b = new AdlxGpuDevices(FakeAdlx.Entry());
        Assert.True(a.IsLoaded);
        Assert.True(b.IsLoaded);

        a.Dispose();

        Assert.Equal(0, FakeAdlx.TerminateCalls);
        Assert.Equal(0, FakeAdlx.FreeCalls);
        var devs = b.Devices;
        Assert.Single(devs);
        Assert.Equal(0x1002, devs[0].VendorId);
        Assert.Equal(0, FakeAdlx.AfterTerminateCalls);

        b.Dispose();

        Assert.Equal(1, FakeAdlx.TerminateCalls);
        Assert.Equal(1, FakeAdlx.FreeCalls);
        Assert.Equal(0, FakeAdlx.AfterTerminateCalls);
    }

    // IADLXGPUList: 3 Size, 7 At. A null slot must yield an empty list and no call through it.
    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    public void NullSlotInGpuList_YieldsEmpty_NoCall(int slot)
    {
        using var d = new AdlxGpuDevices(FakeAdlx.Entry());
        Assert.True(d.IsLoaded);

        FakeAdlx.SetSlot(FakeAdlx.GpuList, slot, 0);
        var devs = d.Devices;

        Assert.Empty(devs);
        Assert.Equal(0, FakeAdlx.AtCalls);
    }

    [Fact]
    public void NullVtableOnSystemPointer_NotLoaded_EmptyDevices_NoCall()
    {
        FakeAdlx.SysOverride = FakeAdlx.NullVtableSys;
        using var d = new AdlxGpuDevices(FakeAdlx.Entry());

        Assert.False(d.IsLoaded);
        Assert.Empty(d.Devices);
        Assert.Equal(0, FakeAdlx.GetGpusCalls);
    }

    [Fact]
    public void Release_CalledExactlyOncePerAcquiredInterface()
    {
        var d = new AdlxGpuDevices(FakeAdlx.Entry());
        Assert.True(d.IsLoaded);
        Assert.Equal(0, FakeAdlx.ReleaseCount(FakeAdlx.Perf));

        var devs = d.Devices;

        Assert.Single(devs);
        Assert.Equal(1, FakeAdlx.GetGpusCalls);
        Assert.Equal(1, FakeAdlx.AtCalls);
        Assert.Equal(1, FakeAdlx.ReleaseCount(FakeAdlx.GpuList));
        Assert.Equal(1, FakeAdlx.ReleaseCount(FakeAdlx.Gpu));
        Assert.Equal(0, FakeAdlx.ReleaseCount(FakeAdlx.Perf));

        d.Dispose();

        Assert.Equal(1, FakeAdlx.ReleaseCount(FakeAdlx.Perf));
        Assert.Equal(1, FakeAdlx.TerminateCalls);
    }

    [Fact]
    public async Task DevicesConcurrentWithDispose_NoCallAfterTerminate()
    {
        var d = new AdlxGpuDevices(FakeAdlx.Entry());
        Assert.True(d.IsLoaded);
        using var firstRead = new ManualResetEventSlim(false);

        var reader = Task.Run(() =>
        {
            int nonEmpty = 0;
            for (int i = 0; i < 5000; i++)
            {
                if (d.Devices.Count > 0) nonEmpty++;
                firstRead.Set();
            }
            return nonEmpty;
        });

        Assert.True(firstRead.Wait(TimeSpan.FromSeconds(10)));
        d.Dispose();
        int seen = await reader.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(seen >= 1);
        Assert.Equal(1, FakeAdlx.TerminateCalls);
        Assert.Equal(0, FakeAdlx.AfterTerminateCalls);
        Assert.Empty(d.Devices);
    }
}

// Fake ADLX runtime. Static state; each test resets it through the AdlxLifetimeTests constructor.
internal static unsafe class FakeAdlx
{
    private const int VtSlots = 32;
    private const int SysGetGpus = 1, SysGetPerf = 9;
    private const int ListSize = 3, ListAt = 7;
    private const int IdVendor = 3, IdDevice = 14;
    private const int PerfMetrics = 18, PerfSupported = 21;
    private static readonly object Gate = new();
    private static readonly Dictionary<nint, int> Releases = new();

    public static int TerminateCalls, FreeCalls, AfterTerminateCalls, GetGpusCalls, AtCalls;
    public static bool Terminated;
    public static nint Sys, Perf, GpuList, Gpu, NullVtableSys, SysOverride;
    private static nint VendorStr, DeviceStr;
    private const nint LibHandle = 0x51D0;

    static FakeAdlx()
    {
        Sys = NewObject(false);
        Perf = NewObject(true);
        GpuList = NewObject(true);
        Gpu = NewObject(true);
        NullVtableSys = NewObject(false);
        ((nint*)NullVtableSys)[0] = 0;
        VendorStr = Marshal.StringToCoTaskMemAnsi("1002");
        DeviceStr = Marshal.StringToCoTaskMemAnsi("73BF");
    }

    public static void Reset()
    {
        lock (Gate)
        {
            TerminateCalls = FreeCalls = AfterTerminateCalls = GetGpusCalls = AtCalls = 0;
            Terminated = false;
            Releases.Clear();
        }
        SysOverride = 0;
        SetSlot(Sys, SysGetGpus, (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&GetGpusFn);
        SetSlot(Sys, SysGetPerf, (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&GetPerfFn);
        SetSlot(Perf, PerfMetrics, (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&PerfFailFn);
        SetSlot(Perf, PerfSupported, (nint)(delegate* unmanaged[Stdcall]<nint, nint, nint, int>)&PerfFailFn);
        SetSlot(GpuList, ListSize, (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&ListSizeFn);
        SetSlot(GpuList, ListAt, (nint)(delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)&ListAtFn);
        SetSlot(Gpu, IdVendor, (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&VendorFn);
        SetSlot(Gpu, IdDevice, (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&DeviceFn);
    }

    // Seam entry-point table: library handle, query, initialize, terminate, FreeLibrary hook.
    public static AdlxEntryPoints Entry() => new(
        LibHandle,
        (nint)(delegate* unmanaged<ulong*, int>)&QueryFn,
        (nint)(delegate* unmanaged<ulong, nint*, int>)&InitializeFn,
        (nint)(delegate* unmanaged<int>)&TerminateFn,
        Free);

    public static void SetSlot(nint obj, int slot, nint fn) => ((nint*)VtOf(obj))[slot] = fn;

    public static int ReleaseCount(nint obj)
    {
        lock (Gate) return Releases.TryGetValue(obj, out var n) ? n : 0;
    }

    private static nint VtOf(nint obj) => *(nint*)obj;

    private static nint NewObject(bool withRelease)
    {
        nint* vt = (nint*)NativeMemory.AllocZeroed((nuint)(VtSlots * sizeof(nint)));
        nint* obj = (nint*)NativeMemory.AllocZeroed((nuint)sizeof(nint));
        obj[0] = (nint)vt;
        if (withRelease) vt[1] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&ReleaseFn;
        return (nint)obj;
    }

    private static void Free(nint handle)
    {
        lock (Gate) FreeCalls++;
    }

    [UnmanagedCallersOnly]
    private static int QueryFn(ulong* ver)
    {
        *ver = 0x0001_0000_0000UL;
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int InitializeFn(ulong ver, nint* sys)
    {
        lock (Gate)
        {
            *sys = SysOverride != 0 ? SysOverride : Sys;
        }
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int TerminateFn()
    {
        lock (Gate)
        {
            TerminateCalls++;
            Terminated = true;
        }
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int ReleaseFn(nint self)
    {
        lock (Gate)
        {
            Releases[self] = Releases.TryGetValue(self, out var n) ? n + 1 : 1;
            if (Terminated) AfterTerminateCalls++;
        }
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int GetGpusFn(nint self, nint outp)
    {
        lock (Gate)
        {
            GetGpusCalls++;
            if (Terminated) AfterTerminateCalls++;
        }
        *(nint*)outp = GpuList;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int GetPerfFn(nint self, nint outp)
    {
        lock (Gate) if (Terminated) AfterTerminateCalls++;
        *(nint*)outp = Perf;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static uint ListSizeFn(nint self)
    {
        lock (Gate) if (Terminated) AfterTerminateCalls++;
        return 1;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int ListAtFn(nint self, uint index, nint* outp)
    {
        lock (Gate)
        {
            AtCalls++;
            if (Terminated) AfterTerminateCalls++;
        }
        *outp = Gpu;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int VendorFn(nint self, nint outp)
    {
        lock (Gate) if (Terminated) AfterTerminateCalls++;
        *(nint*)outp = VendorStr;
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int DeviceFn(nint self, nint outp)
    {
        lock (Gate) if (Terminated) AfterTerminateCalls++;
        *(nint*)outp = DeviceStr;
        return 0;
    }

    // Perf metrics/support are not served by the fake; a failing HRESULT keeps device metrics null.
    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static int PerfFailFn(nint self, nint gpu, nint outp)
    {
        lock (Gate) if (Terminated) AfterTerminateCalls++;
        return -1;
    }
}
