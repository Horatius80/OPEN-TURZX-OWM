using System.Buffers.Binary;
// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using static OpenTurzx.Core.Transports.TransportValues;

namespace OpenTurzx.Core.Transports;

// S01 sec 2 (Serial / USB CDC).

public enum SerialParity { None, Odd, Even }

// S01 2.1 line settings.
public sealed record SerialPortSettings(int BaudRate, int DataBits, SerialParity Parity, int StopBits, bool Dtr, bool Rts);

// Serial seam over the TransportCommon endpoint. Open applies line settings; Close releases the port.
public interface ISerialPort : IBulkEndpoint
{
    bool Open(SerialPortSettings settings);
    void Close();
}

// OS device-restart seam (S01 2.5 step 4: tries 2 and 4).
public interface IUsbDeviceRestarter
{
    bool Restart();
}

// S01 2.4 op 207 reply: "needReSend:N|renderCnt:N|theme:name".
public sealed record PollStatus(bool NeedResend, int RenderCount, string Theme);

// Pure protocol helpers (S01 2.2, 2.4, 2.6).
public static class SerialProtocol
{
    public const int PacketSize = 250;

    // 250-byte command: op, EF 69, arg BE at 3..6, extra at 7, 0x00 at 8..9, payload at 10 (max 240, zero padded).
    public static byte[] BuildCommand(byte op, uint arg, byte extra, byte[] payload)
    {
        if (payload.Length > 240) throw new ArgumentException("payload over 240 bytes", nameof(payload));
        var p = new byte[PacketSize];
        p[0] = op;
        p[1] = 0xEF;
        p[2] = 0x69;
        p[3] = (byte)(arg >> 24);
        p[4] = (byte)(arg >> 16);
        p[5] = (byte)(arg >> 8);
        p[6] = (byte)arg;
        p[7] = extra;
        Array.Copy(payload, 0, p, 10, payload.Length);
        return p;
    }

    // Op 0x7D: payload = brightness, start mode, 0, image flip, sleep delay; arg = payload length 5 (S01 5.9).
    public static byte[] BuildSaveConfig(int brightness, int startMode, int imageFlip, int sleepDelay)
        => BuildCommand(0x7D, 5, 0, new[] { (byte)brightness, (byte)startMode, (byte)0, (byte)imageFlip, (byte)sleepDelay });

    // Number after the word "rom" (e.g. "rom1.89" -> 1.89). Null when absent.
    public static Version? ParseRomVersion(string text)
    {
        var m = Regex.Match(text ?? string.Empty, @"rom(\d+)\.(\d+)");
        return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    // Parses op 207 reply text. Null when the reply is empty.
    public static PollStatus? ParsePoll(string reply)
    {
        reply = (reply ?? string.Empty).Replace("\0", string.Empty).Trim();
        if (reply.Length == 0) return null;
        bool resend = false;
        int count = 0;
        string theme = string.Empty;
        foreach (var part in reply.Split('|'))
        {
            int c = part.IndexOf(':');
            if (c < 0) continue;
            string k = part[..c].Trim(), v = part[(c + 1)..].Trim();
            if (k == "needReSend") resend = v == "1";
            else if (k == "renderCnt") int.TryParse(v, out count);
            else if (k == "theme") theme = v;
        }
        return new PollStatus(resend, count, theme);
    }

    // Op 208 overlay records: 3-byte start BE + 2-byte run length BE + pixel data, per run of alpha > 15; ends with EF 69.
    // UNVERIFIED: pixel data is raw 4-byte B,G,R,A.
    public static byte[] BuildOverlayRecords(Bgra32Image image)
    {
        var o = new List<byte>();
        var px = image.Pixels;
        int i = 0;
        while (i < px.Length)
        {
            if ((px[i] >> 24) <= 15) { i++; continue; }
            int start = i, len = 0;
            while (i < px.Length && (px[i] >> 24) > 15 && len < 65000) { i++; len++; }
            o.Add((byte)(start >> 16));
            o.Add((byte)(start >> 8));
            o.Add((byte)start);
            o.Add((byte)(len >> 8));
            o.Add((byte)len);
            for (int k = start; k < start + len; k++)
            {
                o.Add((byte)px[k]);
                o.Add((byte)(px[k] >> 8));
                o.Add((byte)(px[k] >> 16));
                o.Add((byte)(px[k] >> 24));
            }
        }
        o.Add(0xEF);
        o.Add(0x69);
        return o.ToArray();
    }
}

// T999: configured brightness known before the link opens.
public interface IInitialBrightnessLink
{
    void PresetBrightness(int percent);
}

// S01 2.5-2.7 over ISerialPort + companion port + IDelay + restart seam. Implements the shared IDeviceLink contract.
public sealed class SerialTransport : IDeviceLink, IDeviceIdentity, IExitSequenceLink, IDeviceMaintenanceLink, IDeviceFileLink, OpenTurzx.Core.Frames.IDeviceStatusPollLink, IVideoOverlayLink, IDeviceVideoStartLink, IInitialBrightnessLink
{
    private const int WriteTimeout = 5000, HandshakeRead = 1000, PollRead = 1000, DrainRead = 50, ReplySize = 1024, ConnectTries = 7;
    private const int UploadSlice = 1000, LostPortPause = 200, NandSilence = 240000, SdSilence = 10000;
    private static readonly SerialPortSettings Line = new(115200, 8, SerialParity.None, 1, true, true);
    private readonly ISerialPort _port;
    private readonly ISerialPort _companion;
    private readonly IDelay _delay;
    private readonly IUsbDeviceRestarter _restarter;
    private readonly FrameDeviceSettings _settings;
    private int _imageFlip, _sleepDelay; // last op 125 values (0/0 until sent)
    private int _brightness = 100; // UNVERIFIED default until SetBrightness
    private int _missedPolls;
    private int _handshakeReplyLength; // last handshake reply, for the log
    private int _sequence; // UNVERIFIED: op 204 sequence counter, incremented per delta frame
    private bool _open;
    private readonly object _io = new(); // serializes file ops against the frame pump

    // Time source of the upload silence limit (test seam).
    internal Func<long> Clock { get; init; } = () => Environment.TickCount64;
    private CancellationTokenSource? _uploadCts; // running upload, so Close can cancel it
    private readonly object _uploadGate = new();

    public SerialTransport(ISerialPort port, ISerialPort companion, IDelay delay, IUsbDeviceRestarter restarter, FrameDeviceSettings settings)
    {
        _port = port;
        _companion = companion;
        _delay = delay;
        _restarter = restarter;
        _settings = settings;
    }

    public OpenTurzx.Core.Logging.RollingLog? Log { get; init; }

    public string HandshakeText { get; private set; } = string.Empty;

    public Version? RomVersion { get; private set; }

    // S01 2.9 A1: panel profile from the USB ID (null = only the 5inch literal is accepted). RED stub member.
    public PanelProfile? Panel { get; set; }
    string? IDeviceIdentity.PanelName => Panel?.Name;
    string? IDeviceIdentity.RomVersion => RomValue?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

    // S01 2.9 A2: ROM value as a decimal (1.90). RED stub member.
    public double? RomValue { get; private set; }

    // S01 2.9 A1: set by a reply containing 68inch.dev2. RED stub member.
    public bool Dev2Variant { get; private set; }

    // S01 2.9 A3: one handshake call with the given try count. Filler + 1000 wait only between tries when tries > 1.
    public bool Handshake(int tries)
    {
        for (int t = 1; t <= tries; t++)
        {
            Tx(SerialProtocol.BuildCommand(1, 1, 0, new byte[] { 0xC5, 0xD3 }));
            string text = ReadReply(tries);
            _handshakeReplyLength = text.Length;
            bool accepted = text.Contains("chs_5inch.dev1", StringComparison.Ordinal)
                || (Panel != null && text.Contains(Panel.Name, StringComparison.Ordinal));
            if (accepted)
            {
                double? rom = SerialHandshakeRules.ParseRomValue(text);
                if (rom != null)
                {
                    HandshakeText = text;
                    RomValue = rom;
                    RomVersion = SerialProtocol.ParseRomVersion(text);
                    Dev2Variant = text.Contains("68inch.dev2", StringComparison.Ordinal);
                    return true;
                }
                // A2: no second rom part -> the try errors (no filler, no delay).
                continue;
            }
            if (tries > 1 && t < tries)
            {
                var filler = new byte[SerialProtocol.PacketSize];
                Array.Fill(filler, (byte)0x2C);
                _port.Write(filler, WriteTimeout);
                _delay.Sleep(1000);
            }
        }
        return false;
    }

    // S01 2.9 A6: single read, timeout 1000 ms x tries, first chunk only, NUL stripped, no throw.
    public string ReadReply(int tries)
    {
        try
        {
            var raw = _port.Read(ReplySize, 1000 * Math.Max(1, tries));
            var text = Encoding.UTF8.GetString(raw ?? Array.Empty<byte>()).Replace("\0", string.Empty);
            return string.IsNullOrWhiteSpace(text) ? string.Empty : text;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    public DeviceTransportKind Kind => DeviceTransportKind.Serial;

    public int MinPeriodMs => 250;

    // S01 2.8 S14: three consecutive missing poll replies -> connection lost. Also set when Open fails.
    public bool ConnectionLost { get; private set; }

    // S01 2.5: 7 connect tries total, one handshake request per try.
    public bool Open()
    {
        _open = false;
        for (int attempt = 1; attempt <= ConnectTries; attempt++)
        {
            if (attempt > 1)
            {
                _delay.Sleep(1500);
                _port.Close();
            }
            if (attempt == 6)
            {
                _companion.Open(Line);
                _companion.Write(new byte[] { 0, 0, 0, 0, 0, 0xC9 }, WriteTimeout);
                _delay.Sleep(8000);
                _companion.Close();
            }
            if (attempt == 2 || attempt == 4)
            {
                _restarter.Restart();
                _delay.Sleep(4000);
            }
            if (!_port.Open(Line))
            {
                LogFailedTry(attempt, $"port not opened, fault={OpenTurzx.Core.Transports.Windows.SerialPortAdapter.LastFault ?? "none"}");
                continue;
            }
            long started = Clock();
            if (Handshake(1))
            {
                _open = true;
                _missedPolls = 0;
                ConnectionLost = false;
                Command(0x7B, new[] { ToWire(_brightness) });
                return true;
            }
            LogFailedTry(attempt, $"handshake, reply len={_handshakeReplyLength}, ms={Clock() - started}");
        }
        ConnectionLost = true;
        return false;
    }

    // Never reply text, port name or path.
    private void LogFailedTry(int attempt, string reason) =>
        Log?.Write(OpenTurzx.Core.Logging.LogLevel.Info, "serial", $"open try {attempt} failed: {reason}");

    // One _io hold: a frame Send must not run between the stop command and the port close.
    public void Close()
    {
        // Cancel first: a running upload holds _io.
        lock (_uploadGate) _uploadCts?.Cancel();
        lock (_io)
        {
            if (_open) Command(0x96, Array.Empty<byte>());
            _open = false;
            _port.Close();
        }
    }

    private int _lastRaw;
    private int _lastNul;

    private string ReadText(int timeoutMs)
    {
        // T131: NUL-only reads are stale padding of an earlier reply; skip up to 9 (10 x 1024 = large-reply buffer).
        _lastRaw = 0;
        _lastNul = 0;
        byte[] raw;
        for (int n = 0; ; n++)
        {
            raw = _port.Read(ReplySize, timeoutMs);
            _lastRaw += raw.Length;
            _lastNul += raw.Count(b => b == 0);
            if (raw.Length == 0 || n == 9 || raw.Any(b => b != 0)) break;
        }
        return Encoding.UTF8.GetString(raw).Replace("\0", string.Empty);
    }

    // T119: one Debug line per command (never per packet); no ports, paths or reply text.
    // T798: op 132 / op 125 / op 123 / op 131 run on the caller thread, so the write joins _io to stay
    // atomic against the frame pump. Callers that already hold _io re-enter the same lock.
    private bool Tx(byte[] cmd)
    {
        lock (_io)
        {
            bool ok = _port.Write(cmd, WriteTimeout);
            Log?.Write(OpenTurzx.Core.Logging.LogLevel.Debug, "serial", DescribeOp(cmd, ok));
            return ok;
        }
    }

    private static string DescribeOp(byte[] cmd, bool ok)
    {
        uint arg = ((uint)cmd[3] << 24) | ((uint)cmd[4] << 16) | ((uint)cmd[5] << 8) | cmd[6];
        string line = $"op={cmd[0]} arg={arg} ok={(ok ? "true" : "false")}";
        if (cmd[0] == 125) line += $" brightness={cmd[10]} startMode={cmd[11]} flip={cmd[13]} sleepDelay={cmd[14]}";
        else if (cmd[0] == 123) line += $" brightness={cmd[10]}";
        return line;
    }

    // T195: the original sends header arg 1 for ops 121, 123, 129 and 131; every other op keeps arg 0.
    private static bool IsArgOneOp(byte op) => op is 121 or 123 or 129 or 131;

    private bool Command(byte op, byte[] payload)
        => Tx(SerialProtocol.BuildCommand(op, IsArgOneOp(op) ? 1u : 0u, 0, payload));

    // T999: stores only; Open() sends it in its op 123.
    public void PresetBrightness(int percent) => _brightness = Math.Clamp(percent, 0, 100);

    // T921: percent stays percent in _brightness; the wire byte is scaled once.
    public bool SetBrightness(int percent)
    {
        _brightness = Math.Clamp(percent, 0, 100);
        return Command(0x7B, new[] { ToWire(_brightness) });
    }

    // UNVERIFIED: value mapping; degrees / 90 (0..3).
    public bool SetRotation(int degrees) => Command(0x81, new[] { QuarterTurns(degrees) });

    // S01 2.7: op 131; skipped when sleep mode is on (0.10).
    public bool PowerOff() => !_settings.SleepMode && Command(131, Array.Empty<byte>());

    // S02 4.2: exit-and-turn-off = op 125 (save config), op 131, op 121 (shut screen).
    public bool SaveConfigForExit()
        => Tx(SerialProtocol.BuildSaveConfig(ToWire(_brightness), _settings.StartMode, _imageFlip, _sleepDelay));

    // S01 5.2: reboot = op 132, arg 1.
    public bool Reboot() => Tx(SerialProtocol.BuildCommand(132, 1, 0, Array.Empty<byte>()));

    // S01 5.2: persistent config = op 125 (brightness, start mode, 0, image flip, sleep delay).
    public bool SaveConfig(int brightness, int startMode, int imageFlip, int sleepDelay)
    {
        _imageFlip = imageFlip;
        _sleepDelay = sleepDelay;
        return Tx(SerialProtocol.BuildSaveConfig(ToWire(brightness), startMode, imageFlip, sleepDelay));
    }

    private bool IsWide => Panel is null || Panel.WideGate;

    // S01 5.9: non-wide start step 1 = op 125 with the chosen flip/sleep.
    public bool PrepareVideoStart(int imageFlip, int sleepDelay) => SaveConfig(_brightness, _settings.StartMode, imageFlip, sleepDelay);

    // S01 5.9: non-wide start step 3 = op 134 arg 1, no payload.
    public bool FramesReady() => Tx(SerialProtocol.BuildCommand(134, 1, 0, Array.Empty<byte>()));

    public bool ShutScreen() => Command(0x79, Array.Empty<byte>());

    public bool Wake() => false;

    public bool Send(FrameDecisionKind kind, byte[] payload)
    {
        lock (_io) return SendLocked(kind, payload);
    }

    // S01 2.6b: op 202 full frame (resets the op 204 sequence), then op 208 overlay records when non-empty. No reply read.
    public bool SendFullWithOverlay(byte[] pixels, byte[] overlayRecords)
    {
        lock (_io)
        {
            if (!_open) return false;
            _sequence = 0;
            var none = Array.Empty<byte>();
            if (!Bulk(0xCA, none, pixels)) return false;
            return overlayRecords.Length == 0 || Bulk(0xD0, none, overlayRecords);
        }
    }

    // T096 S1: BGRA little-endian pixel bytes of the frame via op 202, overlay records via op 208; empty frame rejected.
    public bool SendFullFrame(Bgra32Image frame)
    {
        if (frame.Pixels.Length == 0) return false;
        var bytes = new byte[frame.Pixels.Length * 4];
        for (var i = 0; i < frame.Pixels.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), frame.Pixels[i]);
        var overlay = SerialProtocol.BuildOverlayRecords(frame);
        // Only the EF 69 terminator = no opaque run = empty overlay, op 208 skipped.
        return SendFullWithOverlay(bytes, overlay.Length <= 2 ? Array.Empty<byte>() : overlay);
    }

    private bool SendLocked(FrameDecisionKind kind, byte[] payload)
    {
        if (kind == FrameDecisionKind.Nothing) return true;
        if (!_open) return false;
        byte op;
        byte[] data, header = Array.Empty<byte>();
        if (kind == FrameDecisionKind.Full)
        {
            _sequence = 0;
            if (RestartFull(payload)) return true;
            // S01 0.8: close, reopen, resend once.
            _port.Close();
            if (!Reopen()) return false;
            return RestartFull(payload);
        }
        else
        {
            // UNVERIFIED: op 204 arg = data length including EF 69; payload = [sequence BE][overlay length 0].
            op = 0xCC;
            data = new byte[payload.Length + 2];
            payload.CopyTo(data, 0);
            data[^2] = 0xEF;
            data[^1] = 0x69;
            int seq = _sequence++;
            header = new byte[] { (byte)(seq >> 24), (byte)(seq >> 16), (byte)(seq >> 8), (byte)seq, 0, 0, 0, 0 };
        }
        if (Bulk(op, header, data)) return true;
        // S01 0.8: close, reopen, resend once.
        _port.Close();
        if (!Reopen()) return false;
        return Bulk(op, header, data);
    }

    // Another program may take the port between close and open: a failed send, not an error.
    private bool Reopen()
    {
        try { return _port.Open(Line); }
        catch (UnauthorizedAccessException) { return false; }
    }

    // S01 2.6a restart sequence before a Full: sync, brightness, full twice, discard one reply.
    private bool RestartFull(byte[] payload)
    {
        var none = Array.Empty<byte>();
        if (!_port.Write(Enumerable.Repeat((byte)0x2C, 250).ToArray(), WriteTimeout)) return false;
        _delay.Sleep(10);
        if (!Command(0x7B, new[] { ToWire(_brightness) })) return false;
        _delay.Sleep(100);
        if (!Bulk(0xC8, none, payload)) return false;
        _delay.Sleep(100);
        if (!Bulk(0xC8, none, payload)) return false;
        _delay.Sleep(10);
        ReadText(PollRead);
        return true;
    }

    // S01 2.3 bulk: header command (op, arg = data length), then 249-byte data packets with 0x00 pad.
    public bool SendBulk(byte header, byte[] data) => Bulk(header, Array.Empty<byte>(), data);

    private bool Bulk(byte op, byte[] headerPayload, byte[] data)
    {
        if (!Tx(SerialProtocol.BuildCommand(op, (uint)data.Length, 0, headerPayload))) return false;
        return Packets(data);
    }

    private bool Packets(byte[] data)
    {
        int n = 0;
        for (int off = 0; off < data.Length; off += 249)
        {
            var pkt = new byte[SerialProtocol.PacketSize];
            Array.Copy(data, off, pkt, 0, Math.Min(249, data.Length - off));
            if (!_port.Write(pkt, WriteTimeout)) return false;
            if (++n % 100 == 0) _delay.Sleep(1);
        }
        return true;
    }

    // S01 5.2-5.5 file ops. Each runs under _io so the frame pump cannot interleave on the port.
    private Task<T> Io<T>(Func<T> f, CancellationToken ct) => Task.Run(() => { lock (_io) { ct.ThrowIfCancellationRequested(); return f(); } }, ct);

    private string Ask(byte op, uint arg, byte extra, byte[] payload, int readMs)
    {
        DropStaleInput();
        if (!Tx(SerialProtocol.BuildCommand(op, arg, extra, payload))) return string.Empty;
        var reply = ReadText(readMs);
        LogReply(op, reply);
        return reply;
    }

    // T967: a left-over frame-poll reply must not answer the next command; length only in the log.
    private void DropStaleInput()
    {
        for (int n = 0; n < 10; n++)
        {
            int length = _port.Read(ReplySize, DrainRead).Length;
            if (length == 0) return;
            Log?.Write(OpenTurzx.Core.Logging.LogLevel.Debug, "serial", $"stale input dropped len={length}");
        }
    }

    // T127: reply length only (and play_video_success flag for op 120); never reply text, paths or ports.
    private void LogReply(byte op, string reply)
    {
        string line = $"reply op={op} len={reply.Length}";
        if (op == 120) line += $" ok={(reply.Contains("play_video_success", StringComparison.Ordinal) ? "true" : "false")}";
        if (reply.Length == 0) line += $" raw={_lastRaw} nul={_lastNul} fault={OpenTurzx.Core.Transports.Windows.SerialPortAdapter.LastFault ?? "none"}";
        Log?.Write(OpenTurzx.Core.Logging.LogLevel.Debug, "serial", line);
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    private StorageInfo? StorageLocked()
    {
        for (int t = 0; t < 3; t++)
        {
            var parts = Ask(100, 1, 0, Array.Empty<byte>(), 1000).Trim().Split('-');
            var v = new long[6];
            if (parts.Length == 6 && parts.Select((p, i) => long.TryParse(p, out v[i])).All(b => b))
                return new StorageInfo(v[0] - 512, v[1], v[2] - 512, v[3], v[4], v[5]);
        }
        return null;
    }

    private List<string>? ListLocked(string folder, int tries)
    {
        for (int t = 0; t < tries; t++)
        {
            var r = Ask(101, (uint)folder.Length, 0, Ascii(folder), 1000);
            if (r.Contains("nodir-createdone", StringComparison.Ordinal)) return new List<string>();
            int i = r.IndexOf("file:", StringComparison.Ordinal);
            if (i >= 0) return r[(i + 5)..].Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        }
        return null;
    }

    private long SizeLocked(string path, int tries)
    {
        for (int t = 0; t < tries; t++)
        {
            bool parsed = long.TryParse(Ask(110, (uint)path.Length, 0, Ascii(path), 2000).Trim(), out long n);
            Log?.Write(OpenTurzx.Core.Logging.LogLevel.Debug, "serial", $"size op=110 size={(parsed ? n : -1)}");
            if (parsed) return n;
        }
        return -1;
    }

    // S01 5.3 step 2. UploadLocked uses 20 polls; idle StopAsync uses 2 so a non-video startup does not lock COM for 8s.
    private bool StopLocked(int maxPolls = 20)
    {
        Tx(SerialProtocol.BuildCommand(121, 1, 0, Array.Empty<byte>()));
        _delay.Sleep(200);
        for (int t = 0; t < maxPolls; t++)
        {
            if (Ask(150, 0, 0, Array.Empty<byte>(), 300).Contains("media_stop", StringComparison.Ordinal)) return true;
            if (t < maxPolls - 1) _delay.Sleep(100);
        }
        return false;
    }

    public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct) => Io(StorageLocked, ct);

    public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct)
        => Io<IReadOnlyList<string>?>(() => ListLocked(folder, 3), ct);

    public Task<bool> DeleteAsync(string path, CancellationToken ct)
        => Io(() => Tx(SerialProtocol.BuildCommand(102, (uint)path.Length, 0, Ascii(path))), ct);

    public Task<long> SizeAsync(string path, CancellationToken ct) => Io(() => SizeLocked(path, 1), ct);

    public Task<bool> StopAsync(CancellationToken ct) => Io(() => StopLocked(2), ct);

    public Task<bool> PlayImageAsync(string path, CancellationToken ct) => Io(() =>
        StopLocked() && Ask(140, (uint)path.Length, 0, Ascii(path), 3000).Contains("play_img_ok", StringComparison.Ordinal), ct);

    // S01 5.5: op 110 probe (ignored), op 120 extra 1 for the theme video; 2 tries theme, 3 manual; success = play_video_success.
    public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct) => Io(() =>
    {
        if (IsWide || !themeVideo) SizeLocked(path, 1);
        for (int t = 0; t < (themeVideo ? 2 : 3); t++)
        {
            if (!IsWide && themeVideo)
            {
                if (!Tx(SerialProtocol.BuildCommand(130, 1, 0, Array.Empty<byte>()))) continue;
                _delay.Sleep(2000);
                if (!Open()) continue;
                SizeLocked(path, 1);
            }
            if (Ask(120, (uint)path.Length, (byte)(themeVideo ? 1 : 0), Ascii(path), 6000).Contains("play_video_success", StringComparison.Ordinal)) return true;
        }
        return false;
    }, ct);

    public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) => UploadAsync(path, data, false, ct);

    public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, bool allowPurge, CancellationToken ct)
        => Io(() =>
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            lock (_uploadGate) _uploadCts = cts;
            try { return UploadLocked(path, data, allowPurge, ct, cts.Token); }
            finally { lock (_uploadGate) _uploadCts = null; }
        }, ct);

    public Task<DeviceFit?> QueryFitAsync(string path, long length, CancellationToken ct) => Io<DeviceFit?>(() =>
    {
        var info = StorageLocked();
        if (info is null) return null;
        if (length < FreeBytes(path, info)) return DeviceFit.Fits;
        return PlanPurgeLocked(path, length, info, ct, ct).Fit;
    }, ct);

    private static long FreeBytes(string path, StorageInfo info)
        => (path.StartsWith("/mnt/SDCARD/", StringComparison.Ordinal) ? info.SdFree : info.InternalFree) * 1024;

    // For a file that does not fit now: the videos a purge deletes, and whether that makes enough room.
    private (DeviceFit Fit, List<string> Files) PlanPurgeLocked(string path, long length, StorageInfo info, CancellationToken ct, CancellationToken upload)
    {
        bool sd = path.StartsWith("/mnt/SDCARD/", StringComparison.Ordinal);
        var files = new List<string>();
        long freed = 0;
        foreach (var folder in IsWide ? new[] { "/mnt/SDCARD/video/", "/mnt/UDISK/video/" } : new[] { "/mnt/SDCARD/video/" })
        {
            // Only files on the target's storage free room there.
            bool counts = folder.StartsWith("/mnt/SDCARD/", StringComparison.Ordinal) ? sd : !sd && IsWide;
            foreach (var n in ListLocked(folder, 1) ?? new List<string>())
            {
                files.Add(folder + n);
                if (!counts) continue;
                ct.ThrowIfCancellationRequested();
                upload.ThrowIfCancellationRequested();
                freed += Math.Max(0, SizeLocked(folder + n, 1));
            }
        }
        return (length < FreeBytes(path, info) + freed ? DeviceFit.FitsAfterPurge : DeviceFit.NoRoom, files);
    }

    // S01 5.3 (wide gate): space check (+ one allowed purge), stop-and-wait, list, create, bulk, file_rev_done poll, size verify.
    private DeviceFileOutcome UploadLocked(string path, byte[] data, bool allowPurge, CancellationToken ct, CancellationToken upload)
    {
        bool sd = path.StartsWith("/mnt/SDCARD/", StringComparison.Ordinal);
        for (int attempt = 0; ; attempt++)
        {
            var info = StorageLocked();
            if (info is null) return DeviceFileOutcome.StorageFailed;
            if (data.Length < FreeBytes(path, info)) break;
            if (!allowPurge || attempt > 0) return DeviceFileOutcome.NoRoom;
            var (fit, files) = PlanPurgeLocked(path, data.Length, info, ct, upload);
            if (fit == DeviceFit.NoRoom) return DeviceFileOutcome.NoRoom;
            foreach (var file in files)
                Tx(SerialProtocol.BuildCommand(102, (uint)file.Length, 0, Ascii(file)));
            _delay.Sleep(1000);
        }
        if (!StopLocked()) return DeviceFileOutcome.StopFailed;
        ListLocked(path[..(path.LastIndexOf('/') + 1)], 3);
        var create = Ascii(path).Concat(new[] { (byte)data.Length, (byte)(data.Length >> 8), (byte)(data.Length >> 16), (byte)(data.Length >> 24) }).ToArray();
        if (!Ask(111, (uint)path.Length, 0, create, 3000).Contains("create_success", StringComparison.Ordinal)) return DeviceFileOutcome.CreateFailed;
        if (!Packets(data)) return DeviceFileOutcome.Failed;
        if (!WaitForUploadDone(sd, ct, upload)) return DeviceFileOutcome.NoCompletion;
        return SizeLocked(path, 3) == data.Length ? DeviceFileOutcome.Ok : DeviceFileOutcome.SizeMismatch;
    }

    // Waits for file_rev_done in short reads. Any reply restarts the silence window.
    private bool WaitForUploadDone(bool sd, CancellationToken ct, CancellationToken upload)
    {
        long window = sd ? SdSilence : NandSilence;
        long since = Clock();
        int polls = IsWide ? 15 : 1;
        for (int p = 0; p < polls;)
        {
            ct.ThrowIfCancellationRequested();
            upload.ThrowIfCancellationRequested();
            long asked = Clock();
            byte[] raw = _port.Read(ReplySize, UploadSlice);
            // A lost port fails at once instead of using the timeout; without a pause the wait would spin.
            if (raw.Length == 0 && Clock() - asked < UploadSlice / 2) _delay.Sleep(LostPortPause);
            string reply = Encoding.UTF8.GetString(raw).Replace("\0", string.Empty);
            if (reply.Contains("file_rev_done", StringComparison.Ordinal)) return true;
            if (reply.Length > 0)
            {
                since = Clock();
                p = 0;
            }
            else if (Clock() - since >= window)
            {
                if (!sd) return false; // internal storage: one window only
                if (p > 0) _delay.Sleep(200);
                p++;
                since = Clock();
            }
        }
        return false;
    }

    // S01 2.6a: 68inch/62inch panels skip the delta-tick poll.
    OpenTurzx.Core.Frames.DevicePollResult? OpenTurzx.Core.Frames.IDeviceStatusPollLink.PollDeviceStatus()
    {
        string? n = Panel?.Name;
        if (n != null && (n.Contains("68inch", StringComparison.Ordinal) || n.Contains("62inch", StringComparison.Ordinal))) return null;
        PollStatus? st = Poll();
        return st is null ? null : new OpenTurzx.Core.Frames.DevicePollResult(st.NeedResend, st.RenderCount);
    }

    // S01 2.4 op 207 poll. Null when the reply is missing.
    public PollStatus? Poll()
    {
        lock (_io) return PollLocked();
    }

    private PollStatus? PollLocked()
    {
        if (!_open) return null;
        Tx(SerialProtocol.BuildCommand(0xCF, 1, 0, Array.Empty<byte>()));
        var status = SerialProtocol.ParsePoll(ReadText(PollRead));
        if (status == null)
        {
            if (++_missedPolls >= 3) ConnectionLost = true;
        }
        else
        {
            _missedPolls = 0;
        }
        return status;
    }
}
