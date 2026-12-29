// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.Core.Tests.Sim;

// Dev207 firmware simulator (S38 sec 2-10): bulk device + endpoint in one object.
public sealed class FakeDisplay207 : IBulkDevice, IBulkEndpoint
{
    private static readonly byte[] Key = { 0x73, 0x6C, 0x76, 0x33, 0x74, 0x75, 0x7A, 0x78 };
    private readonly Queue<byte[]> _replies = new();

    public int Backlight { get; private set; } = 60;
    public int StoredBrightness { get; private set; } = 60;
    public int Rotation { get; private set; }
    public byte[] Cfg { get; } = new byte[132];
    public int IntervalUs { get; private set; } = 33333;
    public int SaveCount { get; private set; }
    public int JpegFrames { get; private set; }
    public int PngFrames { get; private set; }
    public byte[] LastFrame { get; private set; } = Array.Empty<byte>();
    public bool Halted { get; private set; }
    public int RebootCount { get; private set; }
    public List<byte> OpLog { get; } = new();
    public List<byte[]> Requests { get; } = new();
    public int OpenCount { get; private set; }
    public int CloseCount { get; private set; }
    public byte[] ChipId { get; set; } = new byte[16];
    public int Group { get; set; }
    public int Position { get; set; }
    public int StorageTotalKiB { get; set; }
    public int StorageAvailKiB { get; set; }
    public IReadOnlyDictionary<string, byte[]> Files => _files;
    private readonly Dictionary<string, byte[]> _files = new();
    private System.IO.MemoryStream? _handle;
    private readonly HashSet<string> _dirs = new();
    public IReadOnlyCollection<string> Dirs => _dirs;
    public bool MkdirFails { get; set; }
    public bool Playing { get; private set; }
    public string PlayPath { get; private set; } = "";
    public int IgnoredPlayCount { get; private set; }
    public int StopPollsToZero { get; set; } = 2;
    private int _stopPending;
    public int ListOffset { get; private set; }
    private readonly byte[] _list = new byte[0x2800];

    public FakeDisplay207() => Cfg[0] = 0x80;

    public bool Open()
    {
        OpenCount++;
        return true;
    }

    public void Close() => CloseCount++;

    public IBulkEndpoint? Endpoint => this;

    public bool Write(byte[] data, int timeoutMs)
    {
        if (Halted || data.Length < 512) return true;
        if (data[510] != 0xA1 || data[511] != 0x1A) return true;
        byte[] pt;
        using (var des = DES.Create())
        {
            des.Key = Key;
            des.IV = Key;
            des.Mode = CipherMode.CBC;
            des.Padding = PaddingMode.None;
            using var dec = des.CreateDecryptor();
            pt = dec.TransformFinalBlock(data, 0, 504);
        }
        int pad = pt[503];
        if (pad >= 9) return true;
        if (pt[2] != 0x1A || pt[3] != 0x6D) return true;
        pt = pt[..(504 - pad)];
        OpLog.Add(pt[0]);
        Requests.Add(pt);
        var reply = new byte[512];
        reply[0] = pt[0];
        reply[1] = 0xC8;
        Array.Copy(pt, 4, reply, 2, 4);
        Handle(pt, data, reply);
        _replies.Enqueue(reply);
        return true;
    }

    public byte[] Read(int length, int timeoutMs) =>
        _replies.Count > 0 ? _replies.Dequeue() : Array.Empty<byte>();

    private void Handle(byte[] req, byte[] data, byte[] reply)
    {
        switch (req[0])
        {
            case 0x0a:
                var ver = System.Text.Encoding.ASCII.GetBytes("turzx_0001_0015");
                Array.Copy(ver, 0, reply, 8, ver.Length);
                break;
            case 0x6e:
                if (Playing) IgnoredPlayCount++;
                else if (_files.ContainsKey(ReadPath(req)))
                {
                    Playing = true;
                    PlayPath = ReadPath(req);
                }
                break;
            case 0x6f:
                if (Playing) _stopPending = StopPollsToZero;
                break;
            case 0x70:
                reply[8] = (byte)(Playing ? 1 : 0);
                if (Playing && _stopPending > 0 && --_stopPending == 0 && StopPollsToZero != int.MaxValue)
                    Playing = false;
                break;
            case 0x0b: RebootCount++; break;
            case 0x0c: Halted = true; break;
            case 0x0d:
                Rotation = req[8] > 3 ? 0 : req[8];
                Cfg[3] = req[8];
                SaveCount++;
                break;
            case 0x0e:
                if (req[8] == 0) { Backlight = 0; break; }
                Backlight = StoredBrightness = Math.Min((int)req[8], 100);
                break;
            case 0x0f:
                if (req[8] != 0) IntervalUs = 1000000 / req[8];
                break;
            case 0x26:
                _handle = new System.IO.MemoryStream();
                _files[ReadPath(req)] = Array.Empty<byte>();
                _openPath = ReadPath(req);
                break;
            case 0x27:
                if (_handle == null || _openPath == null) break;
                int raw = BeCount(req, 8), w = Math.Min(BeCount(req, 12), raw);
                _handle.Write(data, 512, w);
                _files[_openPath] = _handle.ToArray();
                if (req[16] == 1) { _handle = null; _openPath = null; }
                break;
            case 0x62:
                PutLe(reply, 8, _files.TryGetValue(ReadPath(req), out var f) ? f.Length : 0);
                break;
            case 0x2a:
                DeleteTree(ReadPath(req));
                break;
            case 0x63:
                if (ListOffset == 0)
                {
                    Array.Clear(_list);
                    BuildListing(ReadPath(req));
                }
                Array.Copy(_list, ListOffset, reply, 0, 512);
                ListOffset += 512;
                if (ListOffset >= 0x2800) ListOffset = 0;
                break;
            case 0x64:
                PutLe(reply, 8, StorageTotalKiB);
                PutLe(reply, 12, StorageTotalKiB - StorageAvailKiB);
                PutLe(reply, 16, StorageAvailKiB);
                break;
            case 0x65:
            case 0x66:
                if (req[0] == 0x65) JpegFrames++; else PngFrames++;
                int len = (req[8] << 24) | (req[9] << 16) | (req[10] << 8) | req[11];
                LastFrame = data[512..(512 + len)];
                break;
            case 0x7d:
                Array.Copy(req, 8, Cfg, 0, 6);
                SaveCount++;
                break;
            case 0xc9:
                reply[8] = (byte)Group;
                reply[9] = (byte)Position;
                break;
            case 0xf0:
                Array.Copy(ChipId, 0, reply, 8, 16);
                break;
        }
    }

    private string? _openPath;

    private static string Trim(string path) => path.EndsWith('/') ? path[..^1] : path;

    private bool DirExists(string dir) =>
        _dirs.Contains(dir) || _files.Keys.Any(k => k.StartsWith(dir + "/")) || _dirs.Any(k => k.StartsWith(dir + "/"));

    private void DeleteTree(string path)
    {
        path = Trim(path);
        if (_files.Remove(path) || !DirExists(path)) return;
        foreach (var k in _files.Keys.Where(k => k.StartsWith(path + "/")).ToList()) _files.Remove(k);
        _dirs.RemoveWhere(k => k.StartsWith(path + "/"));
        _dirs.Add(path);
    }

    private void BuildListing(string dir)
    {
        dir = Trim(dir);
        if (!DirExists(dir))
        {
            if (!MkdirFails) _dirs.Add(dir);
            var msg = System.Text.Encoding.ASCII.GetBytes(MkdirFails ? "result:nodir-createfailed" : "result:nodir-createdone");
            msg.CopyTo(_list, 0);
            return;
        }
        var subs = new SortedSet<string>(StringComparer.Ordinal);
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var k in _files.Keys.Where(k => k.StartsWith(dir + "/")))
        {
            var rest = k[(dir.Length + 1)..];
            int slash = rest.IndexOf('/');
            if (slash < 0) files.Add(rest); else subs.Add(rest[..slash]);
        }
        foreach (var k in _dirs.Where(k => k.StartsWith(dir + "/")))
            subs.Add(k[(dir.Length + 1)..].Split('/')[0]);
        string Part(IEnumerable<string> names)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var n in names)
            {
                if (sb.Length + n.Length + 1 >= 0x200) break;
                sb.Append(n).Append('/');
            }
            return sb.ToString();
        }
        System.Text.Encoding.ASCII.GetBytes("result:dir:" + Part(subs) + "file:" + Part(files)).CopyTo(_list, 0);
    }

    private static int BeCount(byte[] b, int off) => (b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3];

    private static string ReadPath(byte[] req) =>
        System.Text.Encoding.UTF8.GetString(req, 16, Math.Min(BeCount(req, 8), req.Length - 16));

    private static void PutLe(byte[] b, int off, int v)
    {
        b[off] = (byte)v;
        b[off + 1] = (byte)(v >> 8);
        b[off + 2] = (byte)(v >> 16);
        b[off + 3] = (byte)(v >> 24);
    }
}
