// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using Microsoft.Win32.SafeHandles;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Close does not wait for a running transfer: the P/Invoke then throws on the closed handle.
public sealed class WinUsbClosedHandleTests
{
    private sealed class ClosingSeam : IWinUsbSeam
    {
        public WinUsbBulkDevice? Device;

        private bool CloseAndThrow()
        {
            Device!.Close();
            throw new ObjectDisposedException(nameof(InterfaceHandle));
        }

        public bool OpenDevice(string path, out SafeFileHandle file, out InterfaceHandle usb)
        {
            file = new SafeFileHandle();
            usb = InterfaceHandle.TestStandIn();
            return true;
        }

        public bool SetPipePolicy(InterfaceHandle usb, byte pipeId, uint policyType, uint length, ref uint value) => true;

        public bool WritePipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped)
        {
            transferred = 0;
            return CloseAndThrow();
        }

        public bool ReadPipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped)
        {
            transferred = 0;
            return CloseAndThrow();
        }

        public bool FlushPipe(InterfaceHandle usb, byte pipeId) => true;

        public void Dispose(InterfaceHandle usb) => usb?.Dispose();

        public void Dispose(SafeFileHandle file) => file?.Dispose();

        public int LastError() => 0;
    }

    private static WinUsbBulkDevice OpenDevice()
    {
        var seam = new ClosingSeam();
        var device = new WinUsbBulkDevice("fake", seam);
        seam.Device = device;
        Assert.True(device.Open());
        return device;
    }

    [Fact]
    public void WriteAgainstCloseFailsWithoutThrowing()
    {
        WinUsbBulkDevice device = OpenDevice();

        Assert.False(device.Endpoint!.Write(new byte[4], 2000));
        Assert.Null(device.Endpoint);
    }

    [Fact]
    public void ReadAgainstCloseReturnsEmptyWithoutThrowing()
    {
        WinUsbBulkDevice device = OpenDevice();

        Assert.Empty(device.Endpoint!.Read(512, 2000));
        Assert.Null(device.Endpoint);
    }
}
