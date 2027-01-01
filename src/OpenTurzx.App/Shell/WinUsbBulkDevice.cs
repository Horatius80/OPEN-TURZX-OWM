// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.Shell;

// T502 (S01 4.1): real WinUSB bulk adapter for 207 panels (VID 0x1CBE).
// Endpoint 0x01 OUT (write), 0x81 IN (read); timeouts come from the caller (Transport207 passes 2000/2000),
// applied per transfer via WinUsb_SetPipePolicy PIPE_TRANSFER_TIMEOUT (3). IN pipe flushed after each read.
// Endpoint constants and the CreateFile/WinUsb call sequence follow the MIT-licensed vendor reference
// TurzxOpenSource/src/TURZX.WinUsbDisplay/WinUsbTransport.cs:12-14,67-90 (see docs/THIRDPARTY.md).
// All native calls go through IWinUsbSeam so unit tests run without hardware; real-panel proof is a hardware item.

// Raw WinUSB P/Invoke surface (kernel32.dll / winusb.dll), shared by the seam implementations.
internal static class NativeWinUsb
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinUsb_Initialize(SafeFileHandle file, out InterfaceHandle usb);

    [DllImport("winusb.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinUsb_Free(IntPtr usb);

    [DllImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinUsb_SetPipePolicy(InterfaceHandle usb, byte endpoint, uint policy, uint size, ref uint value);

    [DllImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinUsb_FlushPipe(InterfaceHandle usb, byte pipeId);

    [DllImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinUsb_WritePipe(InterfaceHandle usb, byte endpoint, byte[] data, int size, out int transferred, IntPtr overlapped);

    [DllImport("winusb.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool WinUsb_ReadPipe(InterfaceHandle usb, byte endpoint, [Out] byte[] data, int size, out int transferred, IntPtr overlapped);
}

// Seam over the WinUSB P/Invoke surface (production = NativeWinUsbSeam, tests = fake).
public interface IWinUsbSeam
{
    // Opens the device interface path and initializes the WinUSB interface. False = open failed.
    bool OpenDevice(string path, out SafeFileHandle file, out InterfaceHandle usb);
    bool SetPipePolicy(InterfaceHandle usb, byte pipeId, uint policyType, uint length, ref uint value);
    bool WritePipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped);
    bool ReadPipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped);
    bool FlushPipe(InterfaceHandle usb, byte pipeId);
    void Dispose(InterfaceHandle usb);
    void Dispose(SafeFileHandle file);
    int LastError();
}

// Native WinUSB interface handle returned by WinUsb_Initialize; released via WinUsb_Free.
// The TestStandIn factory produces a non-owning stand-in with a valid handle value so fake-seam
// unit tests see a working endpoint without reaching WinUsb_Free natively; production handles
// always come from WinUsb_Initialize (owning).
public sealed class InterfaceHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal InterfaceHandle() : base(true) { }

    // Test seam only: valid-looking stand-in handle (never a real WinUSB handle).
    internal static InterfaceHandle TestStandIn() => new(1);

    private InterfaceHandle(IntPtr standIn) : base(false) { SetHandle(standIn); }

    protected override bool ReleaseHandle() => NativeWinUsb.WinUsb_Free(handle);
}

// Production seam: direct P/Invoke into kernel32.dll / winusb.dll.
internal sealed class NativeWinUsbSeam : IWinUsbSeam
{
    // S01 4.1 / vendor WinUsbTransport.cs:72: read+write, share read/write, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL.
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x40000000;

    public bool OpenDevice(string path, out SafeFileHandle file, out InterfaceHandle usb)
    {
        file = NativeWinUsb.CreateFileW(path, GenericRead | GenericWrite, ShareReadWrite, IntPtr.Zero, OpenExisting, FileAttributeNormal, IntPtr.Zero);
        if (file.IsInvalid)
        {
            usb = new InterfaceHandle();
            return false;
        }

        if (!NativeWinUsb.WinUsb_Initialize(file, out usb))
        {
            file.Dispose();
            usb = new InterfaceHandle();
            return false;
        }

        return true;
    }

    public bool SetPipePolicy(InterfaceHandle usb, byte pipeId, uint policyType, uint length, ref uint value) =>
        NativeWinUsb.WinUsb_SetPipePolicy(usb, pipeId, policyType, length, ref value);

    public bool WritePipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped) =>
        NativeWinUsb.WinUsb_WritePipe(usb, pipeId, buffer, bufferSize, out transferred, overlapped);

    public bool ReadPipe(InterfaceHandle usb, byte pipeId, byte[] buffer, int bufferSize, out int transferred, IntPtr overlapped) =>
        NativeWinUsb.WinUsb_ReadPipe(usb, pipeId, buffer, bufferSize, out transferred, overlapped);

    // WinUsb_FlushPipe exists since Windows 8 (winusb.h); on older systems the call fails and the
    // caller keeps the data it already read (best-effort flush, S01 4.1).
    public bool FlushPipe(InterfaceHandle usb, byte pipeId) => NativeWinUsb.WinUsb_FlushPipe(usb, pipeId);

    public void Dispose(InterfaceHandle usb) => usb?.Dispose();

    public void Dispose(SafeFileHandle file) => file?.Dispose();

    public int LastError() => Marshal.GetLastWin32Error();
}

// S01 4.1 over IBulkDevice/IBulkEndpoint. Close then Open = reopen. Single caller thread assumed
// (DeviceRuntime opens/closes per panel); handles are disposed in Close.
public sealed class WinUsbBulkDevice : IBulkDevice, IBulkEndpoint
{
    // S01 4.1 / FIXTURE_VALUES: 207 panel endpoints, PIPE_TRANSFER_TIMEOUT policy, timeout error codes.
    internal const byte OutputEndpoint = 0x01;
    internal const byte InputEndpoint = 0x81;
    internal const uint PipeTransferTimeout = 3;
    internal const int ErrorSemTimeout = 121;
    internal const int ErrorPipeBusy = 231;
    internal const int ErrorTimeout = 1460;

    private readonly string _path;
    private readonly IWinUsbSeam _seam;
    private readonly object _gate = new();
    private SafeFileHandle? _file;
    private InterfaceHandle? _usb;

    public WinUsbBulkDevice(string path, IWinUsbSeam? seam = null)
    {
        _path = path;
        _seam = seam ?? new NativeWinUsbSeam();
    }

    public IBulkEndpoint? Endpoint => _usb is { IsInvalid: false } ? this : null;

    public bool Open()
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (string.IsNullOrWhiteSpace(_path)) return false;

        lock (_gate)
        {
            if (_usb is { IsInvalid: false }) return true; // already open

            if (!_seam.OpenDevice(_path, out SafeFileHandle file, out InterfaceHandle usb))
                return false;

            _file = file;
            _usb = usb;
            return true;
        }
    }

    public void Close()
    {
        lock (_gate)
        {
            InterfaceHandle? usb = _usb;
            SafeFileHandle? file = _file;
            _usb = null;
            _file = null;
            if (usb is not null) _seam.Dispose(usb);
            if (file is not null) _seam.Dispose(file);
        }
    }

    bool IBulkEndpoint.Write(byte[] data, int timeoutMs)
    {
        InterfaceHandle? usb = _usb;
        if (data is null || usb is null || usb.IsInvalid) return false;

        // Close does not wait for a running transfer; the closed handle then throws.
        try { return TransferOut(usb, data, timeoutMs); }
        catch (ObjectDisposedException) { return false; }
    }

    private bool TransferOut(InterfaceHandle usb, byte[] data, int timeoutMs)
    {
        if (!ApplyTimeout(usb, OutputEndpoint, timeoutMs)) return false;
        if (!_seam.WritePipe(usb, OutputEndpoint, data, data.Length, out int transferred, IntPtr.Zero)) return false;
        return transferred == data.Length; // short write = failure per IBulkEndpoint contract
    }

    byte[] IBulkEndpoint.Read(int length, int timeoutMs)
    {
        InterfaceHandle? usb = _usb;
        if (length <= 0 || usb is null || usb.IsInvalid) return Array.Empty<byte>();

        try { return TransferIn(usb, length, timeoutMs); }
        catch (ObjectDisposedException) { return Array.Empty<byte>(); }
    }

    private byte[] TransferIn(InterfaceHandle usb, int length, int timeoutMs)
    {
        if (!ApplyTimeout(usb, InputEndpoint, timeoutMs)) return Array.Empty<byte>();
        var buffer = new byte[length];
        if (!_seam.ReadPipe(usb, InputEndpoint, buffer, length, out int transferred, IntPtr.Zero))
        {
            int error = _seam.LastError();
            // Timeout / busy pipe / no data: empty result, not an exception (IBulkEndpoint contract).
            if (error is ErrorSemTimeout or ErrorPipeBusy or ErrorTimeout)
                return Array.Empty<byte>();
            return Array.Empty<byte>();
        }

        if (transferred <= 0) return Array.Empty<byte>();

        // S01 4.1: flush the IN pipe after each read so stale replies do not desync the next exchange.
        _seam.FlushPipe(usb, InputEndpoint);

        if (transferred == buffer.Length) return buffer;
        var result = new byte[transferred];
        Array.Copy(buffer, result, transferred);
        return result;
    }

    private bool ApplyTimeout(InterfaceHandle usb, byte pipeId, int timeoutMs)
    {
        uint value = (uint)Math.Max(0, timeoutMs);
        return _seam.SetPipePolicy(usb, pipeId, PipeTransferTimeout, (uint)sizeof(uint), ref value);
    }
}
