// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO.Ports;
using System.Threading;

namespace OpenTurzx.Core.Transports.Windows;

// S01 2.1 / S12 D2 (serial adapter over System.IO.Ports).

public enum SerialHandshake { None, XOnXOff, RequestToSend, RequestToSendXOnXOff }

// Plain record of the line settings the adapter applies to a SerialPort.
public sealed record SerialLineConfig(
    int BaudRate,
    int DataBits,
    SerialParity Parity,
    int StopBits,
    bool DtrEnable,
    bool RtsEnable,
    SerialHandshake Handshake,
    int ReadTimeoutMs,
    int WriteTimeoutMs);

// ISerialPort over one OS COM port. Never opened by tests (no hardware).
public sealed class SerialPortAdapter : ISerialPort, IDisposable
{
    private readonly string _portName;
    private SerialPort? _port;
    private string? _fault;

    public SerialPortAdapter(string portName)
    {
        _portName = portName;
    }

    // S01 2.1: 115200 baud, 8 data bits, no parity, 1 stop bit, DTR/RTS from settings, no flow control,
    // bulk write timeout 5000, sync read timeout 100.
    internal static SerialLineConfig Configure(SerialPortSettings settings) => new(
        settings.BaudRate, settings.DataBits, settings.Parity, settings.StopBits,
        settings.Dtr, settings.Rts, SerialHandshake.None, 100, 5000);

    public bool Open(SerialPortSettings settings)
    {
        Close();
        SerialPort? port = null;
        try
        {
            var cfg = Configure(settings);
            port = new SerialPort(_portName)
            {
                BaudRate = cfg.BaudRate,
                DataBits = cfg.DataBits,
                Parity = cfg.Parity switch { SerialParity.Odd => Parity.Odd, SerialParity.Even => Parity.Even, _ => Parity.None },
                StopBits = cfg.StopBits == 2 ? StopBits.Two : StopBits.One,
                Handshake = (Handshake)(int)cfg.Handshake,
                ReadTimeout = cfg.ReadTimeoutMs,
                WriteTimeout = cfg.WriteTimeoutMs,
                DtrEnable = cfg.DtrEnable,
                RtsEnable = cfg.RtsEnable,
            };
            port.Open();
            _port = port;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Busy port: let the caller map it to Busy instead of restarting USB.
            try { port?.Dispose(); } catch (Exception) { }
            throw;
        }
        catch (Exception)
        {
            try { port?.Dispose(); } catch (Exception) { }
            return false;
        }
    }

    public void Close()
    {
        var port = _port;
        _port = null;
        if (port == null) return;
        try { if (port.IsOpen) port.Close(); } catch (Exception) { }
        try { port.Dispose(); } catch (Exception) { }
    }

    public bool Write(byte[] data, int timeoutMs)
    {
        var port = _port;
        if (port == null) return false;
        try
        {
            port.WriteTimeout = timeoutMs;
            port.Write(data, 0, data.Length);
            return true;
        }
        catch (Exception) { return false; }
    }

    public byte[] Read(int length, int timeoutMs)
    {
        var port = _port;
        if (port == null || length <= 0) return Array.Empty<byte>();
        byte[] Chunk(int max, int t)
        {
            try
            {
                port.ReadTimeout = t;
                var buf = new byte[max];
                int n = port.Read(buf, 0, max);
                Volatile.Write(ref _fault, null);
                Volatile.Write(ref _lastFault, null);
                if (n <= 0) return Array.Empty<byte>();
                if (n == max) return buf;
                var res = new byte[n];
                Array.Copy(buf, res, n);
                return res;
            }
            catch (Exception ex)
            {
                string fault = ex.GetType().Name;
                Volatile.Write(ref _fault, fault);
                Volatile.Write(ref _lastFault, fault);
                System.Diagnostics.Debug.WriteLine(fault);
                return Array.Empty<byte>();
            }
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        return ReadUntil(length, timeoutMs, QuietGapMs, Chunk, () => clock.ElapsedMilliseconds, Thread.Sleep, () => Volatile.Read(ref _fault));
    }

    // Log-only: last fault of any port, shared across instances; never drives decisions.
    private static string? _lastFault;

    // T130: exception type name of the last failed read chunk; null after a successful chunk.
    internal static string? LastFault => Volatile.Read(ref _lastFault);

    internal const int QuietGapMs = 50;

    // T129: coalesce one reply split over several USB reads; first read keeps the caller timeout,
    // follow-ups wait only the quiet gap, result never exceeds length.
    internal static byte[] Coalesce(int length, int firstTimeoutMs, int quietGapMs, Func<int, int, byte[]> readChunk)
    {
        var first = readChunk(length, firstTimeoutMs);
        if (first.Length == 0) return first;
        var res = new byte[length];
        int total = Math.Min(first.Length, length);
        Array.Copy(first, res, total);
        while (total < length)
        {
            var next = readChunk(length - total, quietGapMs);
            if (next.Length == 0) break;
            int n = Math.Min(next.Length, length - total);
            Array.Copy(next, 0, res, total, n);
            total += n;
        }
        if (total == length) return res;
        var cut = new byte[total];
        Array.Copy(res, cut, total);
        return cut;
    }

    // T130: an instant empty chunk before the deadline is not a real timeout; retry with the remaining time.
    internal static byte[] ReadUntil(int length, int timeoutMs, int quietGapMs, Func<int, int, byte[]> readChunk, Func<long> nowMs, Action<int> sleepMs, Func<string?> faultOf)
    {
        long start = nowMs();
        while (true)
        {
            long elapsed = nowMs() - start;
            int remaining = (int)Math.Max(1, timeoutMs - elapsed);
            var res = Coalesce(length, remaining, quietGapMs, readChunk);
            if (res.Length > 0) return res;
            string? fault = faultOf();
            if (fault != null && fault != nameof(TimeoutException)) return res;
            elapsed = nowMs() - start;
            if (elapsed >= timeoutMs) return res;
            sleepMs((int)Math.Min(10, timeoutMs - elapsed));
        }
    }

    public void Dispose() => Close();
}
