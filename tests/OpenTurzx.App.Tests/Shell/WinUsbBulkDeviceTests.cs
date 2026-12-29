// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T502: unit tests for the real WinUSB bulk adapter through the IWinUsbSeam fake.
// No hardware: the seam records calls and returns scripted results.
public sealed class WinUsbBulkDeviceTests
{
    private const int ErrorSemTimeout = 121;
    private const int ErrorPipeBusy = 231;

    private sealed record PolicyCall(byte PipeId, uint PolicyType, uint Length, uint Value);
    private sealed record WriteCall(byte PipeId, byte[] Data, int TimeoutMs, bool Result, int Transferred);
    private sealed record ReadCall(byte PipeId, int Length, int TimeoutMs, bool Result, int Transferred, int Error);

    private sealed class FakeSeam : IWinUsbSeam
    {
        public List<string> OpenedPaths { get; } = new();
        public List<PolicyCall> Policies { get; } = new();
        public List<WriteCall> Writes { get; } = new();
        public List<ReadCall> Reads { get; } = new();
        public int FlushCount { get; set; }
        public int UsbDisposeCount { get; set; }
        public int FileDisposeCount { get; set; }
        public int OpenCalls { get; set; }
        public int LastErrorCode { get; set; }

        public bool OpenResult { get; set; } = true;
        public bool PolicyResult { get; set; } = true;
        public bool WriteResult { get; set; } = true;
        public int WriteTransferred { get; set; } = -1; // -1 = same as buffer length
        public bool ReadResult { get; set; } = true;
        public int ReadTransferred { get; set; } = -1;
        public byte[] ReadPayload { get; set; } = new byte[] { 0xAA, 0xBB, 0xCC };
        public bool FlushResult { get; set; } = true;

        public bool OpenDevice(string path, out SafeFileHandle file, out InterfaceHandle usb)
        {
            OpenCalls++;
            OpenedPaths.Add(path);
            // Stand-in handles (fake seam): valid-looking values so the device exposes its endpoint,
            // non-owning so Dispose never reaches the native WinUsb_Free.
            file = new SafeFileHandle(new IntPtr(1), ownsHandle: false);
            usb = InterfaceHandle.TestStandIn();
            return OpenResult;
        }

        public bool SetPipePolicy(InterfaceHandle usb, byte pipeId, uint policyType, uint length, ref uint value)
        {
            Policies.Add(new PolicyCall(pipeId, policyType, length, value));
            return PolicyResult;
        }

        public bool WritePipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped)
        {
            var data = new byte[bufferSize];
            Array.Copy(buffer, data, bufferSize);
            transferred = WriteTransferred >= 0 ? WriteTransferred : bufferSize;
            Writes.Add(new WriteCall(pipeId, data, LastTimeout(pipeId), WriteResult, transferred));
            return WriteResult;
        }

        public bool ReadPipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped)
        {
            transferred = ReadTransferred >= 0 ? ReadTransferred : Math.Min(ReadPayload.Length, bufferSize);
            if (ReadResult && transferred > 0)
                Array.Copy(ReadPayload, buffer, transferred);
            Reads.Add(new ReadCall(pipeId, bufferSize, LastTimeout(pipeId), ReadResult, transferred, LastErrorCode));
            return ReadResult;
        }

        public bool FlushPipe(InterfaceHandle usb, byte pipeId)
        {
            FlushCount++;
            return FlushResult;
        }

        public void Dispose(InterfaceHandle usb) => UsbDisposeCount++;

        public void Dispose(SafeFileHandle file) => FileDisposeCount++;

        public int LastError() => LastErrorCode;

        // The timeout applied by the last SetPipePolicy for the pipe is the one in effect for this transfer.
        private int LastTimeout(byte pipeId)
        {
            for (int i = Policies.Count - 1; i >= 0; i--)
                if (Policies[i].PipeId == pipeId && Policies[i].PolicyType == 3)
                    return (int)Policies[i].Value;
            return -1;
        }
    }

    private static (WinUsbBulkDevice device, FakeSeam seam) MakeDevice(string path = @"\\?\USB#VID_1CBE&PID_0088#123#0\")
    {
        var seam = new FakeSeam();
        return (new WinUsbBulkDevice(path, seam), seam);
    }

    [Fact]
    public void Open_PathOpenedOnSeam_AndEndpointNullBeforeOpen()
    {
        var (device, seam) = MakeDevice();

        Assert.Null(device.Endpoint);
        Assert.True(device.Open());
        Assert.Equal(@"\\?\USB#VID_1CBE&PID_0088#123#0\", Assert.Single(seam.OpenedPaths));
        seam.OpenedPaths.Clear();

        // Empty/whitespace path never reaches the seam.
        var (empty, emptySeam) = MakeDevice("   ");
        Assert.False(empty.Open());
        Assert.Empty(emptySeam.OpenedPaths);
    }

    [Fact]
    public void Open_SeamFails_ReturnsFalseAndNoEndpoint()
    {
        var (device, seam) = MakeDevice();
        seam.OpenResult = false;

        Assert.False(device.Open());
        Assert.Null(device.Endpoint);
        Assert.Equal(1, seam.OpenCalls);
    }

    [Fact]
    public void Open_Success_ExposesEndpoint()
    {
        var (device, seam) = MakeDevice();

        Assert.True(device.Open());
        Assert.NotNull(device.Endpoint);
        Assert.Equal(1, seam.OpenCalls);
    }

    [Fact]
    public void Write_UsesOutEndpoint01_AndPassedTimeout()
    {
        var (device, seam) = MakeDevice();
        Assert.True(device.Open());
        IBulkEndpoint ep = device.Endpoint!;

        bool ok = ep.Write(new byte[] { 1, 2, 3 }, 2000);

        Assert.True(ok);
        Assert.Single(seam.Writes);
        Assert.Equal(0x01, seam.Writes[0].PipeId);
        Assert.Equal(2000, seam.Writes[0].TimeoutMs);
        Assert.Equal(new byte[] { 1, 2, 3 }, seam.Writes[0].Data);
    }

    [Fact]
    public void Write_ShortWrite_ReturnsFalse()
    {
        var (device, seam) = MakeDevice();
        Assert.True(device.Open());
        seam.WriteTransferred = 1;

        Assert.False(device.Endpoint!.Write(new byte[4], 2000));
    }

    [Fact]
    public void Read_UsesInEndpoint81_AndPassedTimeout()
    {
        var (device, seam) = MakeDevice();
        Assert.True(device.Open());
        seam.ReadPayload = new byte[] { 9, 8, 7 };

        byte[] data = device.Endpoint!.Read(512, 2000);

        Assert.Equal(new byte[] { 9, 8, 7 }, data);
        Assert.Single(seam.Reads);
        Assert.Equal(0x81, seam.Reads[0].PipeId);
        Assert.Equal(512, seam.Reads[0].Length);
        Assert.Equal(2000, seam.Reads[0].TimeoutMs);
        Assert.Equal(1, seam.FlushCount); // S01 4.1: flush IN pipe after each read
    }

    [Fact]
    public void Read_Timeout_ReturnsEmptyArray()
    {
        var (device, seam) = MakeDevice();
        Assert.True(device.Open());
        seam.ReadResult = false;
        seam.LastErrorCode = ErrorSemTimeout;

        Assert.Empty(device.Endpoint!.Read(512, 2000));
    }

    [Fact]
    public void Read_PipeBusy_ReturnsEmptyArray()
    {
        var (device, seam) = MakeDevice();
        Assert.True(device.Open());
        seam.ReadResult = false;
        seam.LastErrorCode = ErrorPipeBusy;

        Assert.Empty(device.Endpoint!.Read(512, 100));
    }

    [Fact]
    public void CloseThenOpen_Reopens()
    {
        var (device, seam) = MakeDevice();
        Assert.True(device.Open());
        device.Close();
        Assert.Null(device.Endpoint);
        Assert.Equal(1, seam.UsbDisposeCount);
        Assert.Equal(1, seam.FileDisposeCount);

        seam.OpenCalls = 0;
        seam.UsbDisposeCount = 0;
        seam.FileDisposeCount = 0;
        Assert.True(device.Open());
        Assert.NotNull(device.Endpoint);
        Assert.Equal(1, seam.OpenCalls);
        Assert.Equal(0, seam.UsbDisposeCount);
    }

    [Fact]
    public void Close_BeforeOpen_IsNoOp()
    {
        var (device, seam) = MakeDevice();

        device.Close();
        device.Close(); // double close
        Assert.Equal(0, seam.UsbDisposeCount);
        Assert.Equal(0, seam.FileDisposeCount);
        Assert.Null(device.Endpoint);
    }

    [Fact]
    public void Endpoint_NullBeforeOpen()
    {
        var (device, _) = MakeDevice();

        Assert.Null(device.Endpoint);
    }

    // T811: a stand-in that owns its fake value would let the GC finalizer call native WinUsb_Free(1).
    [Fact]
    public void TestStandIn_DoesNotOwnHandle_ProductionHandleOwns()
    {
        var ownsField = typeof(SafeHandle).GetField("_ownsHandle", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(ownsField);

        var standIn = InterfaceHandle.TestStandIn();
        GC.SuppressFinalize(standIn); // a failing assertion must not reach the native free
        Assert.False(standIn.IsInvalid);
        Assert.False((bool)ownsField!.GetValue(standIn)!);

        using var production = new InterfaceHandle();
        Assert.True((bool)ownsField.GetValue(production)!);
    }

    // T869: a default InterfaceHandle must be invalid (handle 0) but not closed, so WinUsb_Initialize
    // can hand it out and later WinUsb_* calls do not throw ObjectDisposedException.
    [Fact]
    public void DefaultInterfaceHandle_IsInvalidButNotClosed()
    {
        var handle = new InterfaceHandle();
        try
        {
            Assert.True(handle.IsInvalid);
            Assert.False(handle.IsClosed);
        }
        finally
        {
            GC.SuppressFinalize(handle);
        }
    }
}
