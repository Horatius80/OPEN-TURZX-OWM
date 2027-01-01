// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.Core.Transports;

// S01 4.5 PNG encoder seam (op 102, used while a video overlay plays). JPEG uses S02 IJpegEncoder (FrameStages.cs).
public interface IPngEncoder
{
    byte[] Encode(Bgra32Image image);
}

// Optional seam: links that take a whole image instead of delta payloads.
public interface IDeviceImageLink
{
    bool SendImage(Bgra32Image image, bool videoOverlay);
}

// S01 4.4-4.6 over IBulkDevice + IDelay + IJpegEncoder + IPngEncoder. Implements IDeviceLink.
public sealed class Transport207 : IDeviceLink, IDeviceFileLink, IDeviceVideoStartLink, IDeviceImageLink
{
    private static readonly byte[] Key = { 0x73, 0x6C, 0x76, 0x33, 0x74, 0x75, 0x7A, 0x78 };
    private const int CommandSize = 512;
    private const int HeaderPlain = 500;
    private const int TimeoutMs = 2000;
    private const int MaxPayload = 1048576;
    // VND3 row 21: the original accepts JPEG frames of 1..950000 bytes (T506). MaxPayload stays 1048576 for chunked uploads.
    private const int MaxJpegPayload = 950000;
    private const int MaxFailures = 3;
    private const int StopPolls = 20;
    private const int StopPollMs = 400;
    private const int StartPolls = 10;
    private const int StartPollMs = 200;
    private static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc); // UNVERIFIED (H-2-3)

    private readonly IBulkDevice _device;
    private readonly IDelay _delay;
    private readonly IJpegEncoder _jpeg;
    private readonly IPngEncoder _png;
    private readonly int _pid;
    private readonly int _brightnessLimit;
    private readonly FrameDeviceSettings _settings;
    private readonly ILocalClock _clock;
    private int _failures;
    private volatile bool _uploadOpen;
    private readonly object _io = new();

    public Transport207(IBulkDevice device, IDelay delay, IJpegEncoder jpeg, IPngEncoder png, int pid, FrameDeviceSettings settings, ILocalClock clock)
    {
        _device = device;
        _delay = delay;
        _jpeg = jpeg;
        _png = png;
        _pid = pid;
        _brightnessLimit = _pid == 0x0123 ? 80 : 100;
        _settings = settings;
        _clock = clock;
    }

    // S01 4.4 step 2: ASCII [8..39] trimmed; last two '_' fields = integers.
    public string Version { get; private set; } = string.Empty;

    public int VersionSub { get; private set; }

    public int VersionType { get; private set; }

    public DeviceTransportKind Kind => DeviceTransportKind.Dev207;

    public int MinPeriodMs => 1000;

    public bool Open()
    {
        _uploadOpen = false;
        if (!Connect()) return false;
        if (_pid == 0x0046 && !SendTimeSync()) return false;
        if (Command(52, _ => { }) == null) return false;
        var blank = _png.Encode(new Bgra32Image(1, 1, new uint[1])); // blank size UNVERIFIED
        return Command(102, h => WriteBe(h, 8, blank.Length), blank) != null;
    }

    public void Close()
    {
        _uploadOpen = false;
        _device.Close();
    }

    // IDeviceLink domain: percent sent as-is on the wire (S01 4.6), clamped 0..100, scaled by per-panel brightness limit.
    public bool SetBrightness(int percent) =>
        Command(14, h => h[8] = (byte)(Math.Clamp(percent, 0, 100) * _brightnessLimit / 100)) != null;

    // UNVERIFIED degree->code mapping (hw-capture-todo): 0/90/180/270 -> 0/1/2/3; PID 0x0035 swaps 0 and 2. Other values: false.
    public bool SetRotation(int degrees)
    {
        if (!TryRotationCode(degrees, out var code)) return false;
        return Command(13, h => h[8] = code) != null;
    }

    private bool TryRotationCode(int degrees, out byte code)
    {
        int c;
        switch (degrees)
        {
            case 0: c = 0; break;
            case 90: c = 1; break;
            case 180: c = 2; break;
            case 270: c = 3; break;
            default: code = 0; return false;
        }
        if (_pid == 0x0035) c = c == 0 ? 2 : c == 2 ? 0 : c;
        code = (byte)c;
        return true;
    }

    // S01 4.3 op 125: [8..13] = brightness percent (scaled by limit), start mode, 0, rotate code, sleep delay, offline mode.
    public bool SaveSettings(int brightnessPercent, int startMode, int rotateDegrees, int sleepDelay, int offlineMode)
    {
        if (!TryRotationCode(rotateDegrees, out var rot)) return false;
        return Command(125, h =>
        {
            h[8] = (byte)(Math.Clamp(brightnessPercent, 0, 100) * _brightnessLimit / 100);
            h[9] = (byte)startMode;
            h[10] = 0;
            h[11] = rot;
            h[12] = (byte)sleepDelay;
            h[13] = (byte)offlineMode;
        }) != null;
    }

    // S38 op 0x26: [8..11] = n UTF-8 path bytes BE, [12..15] = 0, path at 0x10; reply 0xC8. Must precede op 0x27.
    public bool BeginUpload(string devicePath)
    {
        var path = System.Text.Encoding.UTF8.GetBytes(devicePath);
        if (path.Length == 0 || path.Length > HeaderPlain - 16) return false;
        _uploadOpen = Command(38, h =>
        {
            WriteBe(h, 8, path.Length);
            WriteBe(h, 12, 0);
            path.CopyTo(h, 16);
        }) != null;
        return _uploadOpen;
    }

    // S38 op 0x27: [8..11] = raw byte count R = chunk.Length BE, [12..15] = data length BE (UNVERIFIED H-2-7), [16] = 1 if last; data follows at 512.
    public bool UploadChunk(byte[] chunk, bool last)
    {
        if (chunk.Length > MaxPayload || !_uploadOpen) return false;
        var ok = Command(39, h =>
        {
            WriteBe(h, 8, chunk.Length);
            WriteBe(h, 12, chunk.Length);
            h[16] = (byte)(last ? 1 : 0);
        }, chunk) != null;
        if (!ok || last) _uploadOpen = false;
        return ok;
    }

    // S38 op 0x64: reply LE u32 at 8/12/16 = total/used/avail KiB of one media mount; mapped to Sd* (UNVERIFIED, CEO D1).
    public Task<StorageInfo?> ReadStorageAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var r = Command(100, _ => { });
        if (r == null || r.Length < 20) return Task.FromResult<StorageInfo?>(null);
        return Task.FromResult<StorageInfo?>(new StorageInfo(0, 0, 0, BitConverter.ToUInt32(r, 8), BitConverter.ToUInt32(r, 12), BitConverter.ToUInt32(r, 16)));
    }

    // S38 op 0x62: [8..11] = n UTF-8 path bytes BE, path at 0x10; reply LE u32 at 8 = size (0 when missing). Failed/short reply = null.
    private long? SizeOf(string path)
    {
        var p = System.Text.Encoding.UTF8.GetBytes(path);
        if (p.Length == 0 || p.Length > HeaderPlain - 16) return null;
        var r = Command(98, h =>
        {
            WriteBe(h, 8, p.Length);
            p.CopyTo(h, 16);
        });
        return r == null || r.Length < 12 ? null : BitConverter.ToUInt32(r, 8);
    }

    // Slice 1: ops 0x26 then 0x27 chunks of MaxPayload, then op 0x62 size check against data.Length.
    public Task<DeviceFileOutcome> UploadAsync(string path, byte[] data, CancellationToken ct) =>
        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            if (!BeginUpload(path)) return DeviceFileOutcome.CreateFailed;
            int off = 0;
            do
            {
                if (ct.IsCancellationRequested)
                {
                    _uploadOpen = false;
                    ct.ThrowIfCancellationRequested();
                }
                var chunk = new byte[Math.Min(MaxPayload, data.Length - off)];
                Array.Copy(data, off, chunk, 0, chunk.Length);
                off += chunk.Length;
                if (!UploadChunk(chunk, off >= data.Length)) return DeviceFileOutcome.Failed;
            } while (off < data.Length);
            var size = SizeOf(path);
            if (size == null) return DeviceFileOutcome.Failed;
            return size == data.Length ? DeviceFileOutcome.Ok : DeviceFileOutcome.SizeMismatch;
        }, ct);

    private const int ListSlices = 20;

    // S38 op 0x2a: [8..11] = n UTF-8 path bytes BE, path at 0x10; reply 0xC8 = acked (no result code).
    public Task<bool> DeleteAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var p = System.Text.Encoding.UTF8.GetBytes(path);
        if (p.Length == 0 || p.Length > HeaderPlain - 16) return Task.FromResult(false);
        return Task.FromResult(Command(0x2a, h =>
        {
            WriteBe(h, 8, p.Length);
            p.CopyTo(h, 16);
        }) != null);
    }

    // S38 op 0x63: 20 headerless 512-byte slices of one 0x2800 buffer; all 20 are always read to keep the device offset aligned.
    public Task<IReadOnlyList<string>?> ListAsync(string folder, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var p = System.Text.Encoding.UTF8.GetBytes(folder);
        if (p.Length == 0 || p.Length > HeaderPlain - 16) return Task.FromResult<IReadOnlyList<string>?>(null);
        return Task.Run<IReadOnlyList<string>?>(() =>
        {
            var all = new byte[ListSlices * CommandSize];
            bool ok = true;
            lock (_io)
            {
                for (int k = 0; k < ListSlices; k++)
                {
                    var r = Command(0x63, h =>
                    {
                        WriteBe(h, 8, p.Length);
                        p.CopyTo(h, 16);
                    }, null, true);
                    if (r == null) return null;
                    if (r.Length < CommandSize) ok = false;
                    else Array.Copy(r, 0, all, k * CommandSize, CommandSize);
                }
            }
            if (!ok) return null;
            int z = Array.IndexOf(all, (byte)0);
            var text = System.Text.Encoding.ASCII.GetString(all, 0, z < 0 ? all.Length : z);
            if (text.Contains("nodir-createdone", StringComparison.Ordinal)) return new List<string>();
            int i = text.IndexOf("file:", StringComparison.Ordinal);
            if (i < 0) return null;
            return new List<string>(text[(i + 5)..].Split('/', StringSplitOptions.RemoveEmptyEntries));
        }, ct);
    }
    public Task<long> SizeAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(SizeOf(path) ?? 0);
    }
    // No device op: 0x7d would rewrite cfg[1]/cfg[5]; start state is confirmed by the 0x70 poll in PlayVideoAsync.
    public bool PrepareVideoStart(int imageFlip, int sleepDelay) => true;
    public bool FramesReady() => true;

    // S38 op 0x70: reply[8] = playing (0/1). Null/short reply = failure (null result).
    private bool? PollPlaying()
    {
        var r = Command(0x70, _ => { });
        return r == null ? null : r[8] == 1;
    }

    // Sends 0x6f then polls 0x70 up to StopPolls times (StopPollMs between). True once the device reports idle.
    private bool StopAndWait(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Command(0x6f, _ => { }) == null) return false;
        for (int i = 0; i < StopPolls; i++)
        {
            if (i > 0) _delay.Sleep(StopPollMs);
            ct.ThrowIfCancellationRequested();
            var pf = PollPlaying();
            if (pf == null) return false;
            if (!pf.Value) return true;
        }
        return false;
    }

    // S38 ops 0x70/0x6f/0x6e: stop a running video first, then start; the open result is only visible via 0x70.
    public Task<bool> PlayVideoAsync(string path, bool themeVideo, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var p = System.Text.Encoding.UTF8.GetBytes(path);
        if (p.Length == 0 || p.Length > HeaderPlain - 16) return Task.FromResult(false);
        return Task.Run(() =>
        {
            lock (_io)
            {
                ct.ThrowIfCancellationRequested();
                var pf = PollPlaying();
                if (pf == null) return false;
                if (pf.Value && !StopAndWait(ct)) return false;
                ct.ThrowIfCancellationRequested();
                if (Command(0x6e, h =>
                {
                    WriteBe(h, 8, p.Length);
                    p.CopyTo(h, 16);
                }) == null) return false;
                for (int i = 0; i < StartPolls; i++)
                {
                    if (i > 0) _delay.Sleep(StartPollMs);
                    ct.ThrowIfCancellationRequested();
                    var on = PollPlaying();
                    if (on == null) return false;
                    if (on.Value) return true;
                }
                return false;
            }
        }, ct);
    }

    // S38 op 0x71: show an image file on the device. A missing file still replies 0xC8, so true is not proof of display.
    public Task<bool> PlayImageAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var p = System.Text.Encoding.UTF8.GetBytes(path);
        if (p.Length == 0 || p.Length > HeaderPlain - 16) return Task.FromResult(false);
        return Task.Run(() => Command(0x71, h =>
        {
            WriteBe(h, 8, p.Length);
            p.CopyTo(h, 16);
        }) != null, ct);
    }

    public Task<bool> StopAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.Run(() =>
        {
            lock (_io)
            {
                ct.ThrowIfCancellationRequested();
                var pf = PollPlaying();
                if (pf == null) return false;
                return !pf.Value || StopAndWait(ct);
            }
        }, ct);
    }

    // UNVERIFIED (H-2-2): op 12 = power off.
    public bool PowerOff()
    {
        if (_settings.SleepMode) return false;
        bool ok = SetBrightness(0);
        return Command(12, _ => { }) != null && ok;
    }

    // S36 9.4: op 150 (0x96) switches 207 display to desktop mode; op 11 (0x0B) follows best-effort.
    public bool SwitchToDesktopMode()
    {
        if (Command(150, _ => { }) == null) return false;
        Command(11, _ => { });
        return true;
    }

    // UNVERIFIED (H-2-2): meaning of ops 11/111 unknown; no wake command is sent.
    public bool Wake() => false;

    // 207 takes encoded images, not delta payloads (use SendImage).
    public bool Send(FrameDecisionKind kind, byte[] payload) => false;

    // S01 4.5: JPEG q95 (op 101), or PNG (op 102) when videoOverlay. Over 1048576 bytes: not sent, false.
    public bool SendImage(Bgra32Image image, bool videoOverlay)
    {
        var data = videoOverlay ? _png.Encode(image) : _jpeg.Encode(image, 95);
        if (data.Length > MaxPayload) return false;
        if (!videoOverlay && data.Length > MaxJpegPayload) return false; // T969: JPEG limit 950000, original value.
        var reply = Command(videoOverlay ? (byte)102 : (byte)101, h => WriteBe(h, 8, data.Length), data);
        if (reply != null)
        {
            _failures = 0;
            return true;
        }
        _failures++;
        _device.Close();
        Connect();
        if (_failures > MaxFailures) throw new InvalidOperationException("207 connect failed");
        return false;
    }

    // S01 4.1 + 4.4 steps 1-3.
    private bool Connect()
    {
        if (!OpenDevice()) return false;
        if (!Handshake()) return false;
        var live = Command(10, _ => { });
        if (live == null || live[0] != 10)
        {
            _device.Close();
            return OpenDevice() && Handshake();
        }
        return true;
    }

    private bool OpenDevice()
    {
        if (_device.Open() && _device.Endpoint != null) return true;
        _delay.Sleep(250);
        return _device.Open() && _device.Endpoint != null;
    }

    private bool Handshake()
    {
        var r = Command(10, _ => { });
        if (r == null || r[0] != 10) return false;
        Version = Encoding.ASCII.GetString(r, 8, 32).Trim('\0', ' ', '\r', '\n', '\t');
        var parts = Version.Split('_');
        VersionSub = parts.Length >= 2 && int.TryParse(parts[^2], out var s) ? s : 0;
        VersionType = parts.Length >= 2 && int.TryParse(parts[^1], out var t) ? t : 0;
        return true;
    }

    // S01 4.4 step 4, T8: params year BE16, month, day, hour, minute, second, flag 0 at [8..15].
    private bool SendTimeSync()
    {
        var n = _clock.Now;
        return Command(51, h =>
        {
            h[8] = (byte)(n.Year >> 8);
            h[9] = (byte)n.Year;
            h[10] = (byte)n.Month;
            h[11] = (byte)n.Day;
            h[12] = (byte)n.Hour;
            h[13] = (byte)n.Minute;
            h[14] = (byte)n.Second;
            h[15] = 0;
        }) != null;
    }

    private static void WriteBe(byte[] h, int off, int v)
    {
        h[off] = (byte)(v >> 24);
        h[off + 1] = (byte)(v >> 16);
        h[off + 2] = (byte)(v >> 8);
        h[off + 3] = (byte)v;
    }

    // S01 4.2: one 512-byte packet (+ optional payload) then one 512-byte reply read. Null = failure.
    private byte[]? Command(byte op, Action<byte[]> fill, byte[]? payload = null, bool headerless = false)
    {
        var ep = _device.Endpoint;
        if (ep == null) return null;
        var plain = new byte[HeaderPlain];
        plain[0] = op;
        plain[2] = 0x1A;
        plain[3] = 0x6D;
        int ms = unchecked((int)(long)(DateTime.SpecifyKind(_clock.Now, DateTimeKind.Utc) - Epoch).TotalMilliseconds);
        plain[4] = (byte)ms;
        plain[5] = (byte)(ms >> 8);
        plain[6] = (byte)(ms >> 16);
        plain[7] = (byte)(ms >> 24);
        fill(plain);

        byte[] enc;
        using (var des = DES.Create())
        {
            des.Key = Key;
            des.IV = Key;
            des.Mode = CipherMode.CBC;
            des.Padding = PaddingMode.PKCS7;
            using var e = des.CreateEncryptor();
            enc = e.TransformFinalBlock(plain, 0, plain.Length);
        }

        var pkt = new byte[CommandSize + (payload?.Length ?? 0)];
        Array.Copy(enc, 0, pkt, 0, enc.Length);
        pkt[510] = 0xA1;
        pkt[511] = 0x1A;
        if (payload != null) Array.Copy(payload, 0, pkt, CommandSize, payload.Length);
        byte[] reply;
        lock (_io)
        {
            if (!ep.Write(pkt, TimeoutMs)) return null;
            reply = ep.Read(CommandSize, TimeoutMs);
        }
        if (headerless) return reply;
        if (reply == null || reply.Length < 9) return null;
        // S38 sec 5: [0] = op, [1] = 0xC8, [2..5] = request tag plain[4..7].
        if (reply[0] != op || reply[1] != 0xC8) return null;
        for (int i = 0; i < 4; i++)
            if (reply[2 + i] != plain[4 + i]) return null;
        return reply;
    }
}
