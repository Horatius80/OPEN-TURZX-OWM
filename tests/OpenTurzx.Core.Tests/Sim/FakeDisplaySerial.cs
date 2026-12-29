// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.Core.Tests.Sim;

// T170 (S01 2.2-2.3, 5.1-5.9): serial display sim. Models protocol order and device state, not panel output.
// UNVERIFIED sim choices: op 120 gives no reply for a missing file, op 130 only counts, op 150 while playing gives no reply.
public sealed class FakeDisplaySerial : ISerialPort
{
    private const int Packet = 250, Data = 249, Reply = 1024;

    private sealed class Folder
    {
        public List<string> Dirs { get; } = new();
        public List<string> Files { get; } = new();
    }

    private readonly Dictionary<string, long> _sizes = new();
    private readonly Dictionary<string, Folder> _folders = new();
    private readonly Queue<byte[]> _replies = new();
    private readonly List<byte> _bulk = new();
    private byte _bulkOp;
    private string _bulkPath = string.Empty;
    private int _bulkLen, _bulkPackets;
    private byte[] _bulkHeader = Array.Empty<byte>();

    public FakeDisplaySerial()
    {
        Seed("/mnt/UDISK/video/", new[]
        {
            ("earth.mp4", 2514374L), ("AresClip.mp431111130.mp4", 125694L), ("8.8APEX_2.mp4", 2259535L),
            ("2.mp4", 20973939L), ("8.8s.mp4", 859364L), ("AMD.mp4", 4079432L), ("test.mp4", 96404L),
            ("AresAnim.gif31111555.mp4", 228103L), ("m04.mp424045157.mp4", 841053L),
        });
        Seed("/root/video/", Array.Empty<(string, long)>());
        _folders["/mnt/UDISK/"] = Dirs("img", "video");
        _folders["/root/"] = Dirs("img", "video");
        _folders["/tmp/"] = Dirs("video", "lock");
    }

    public int OpenCount { get; private set; }
    public int CloseCount { get; private set; }
    public List<byte[]> Commands { get; } = new();
    public List<byte> OpLog { get; } = new();
    public bool Playing { get; private set; }
    public string PlayPath { get; private set; } = string.Empty;
    public int PlayRequests { get; private set; }
    public IReadOnlyDictionary<string, long> FileSizes => _sizes;
    public byte[]? LastUploadBytes { get; private set; }
    public int DeleteCount { get; private set; }
    public int Brightness { get; private set; }
    public byte[] Cfg5 { get; private set; } = new byte[5];
    public int FramesReadyCount { get; private set; }
    public int RestartCount { get; private set; }
    public int FullFrames { get; private set; }
    public int DeltaFrames { get; private set; }
    public byte[] LastFullFramePayload { get; private set; } = Array.Empty<byte>();
    public int LastDeltaSeq { get; private set; }
    public int RenderCount { get; set; }
    public bool NeedResend { get; set; }
    public string StorageReply { get; set; } = "68024-30524-34012-0-0-0";
    public bool RejectCreate { get; set; }
    public bool WithholdDone { get; set; }
    public bool StopNeverCompletes { get; set; }
    public int StopPolls { get; private set; }

    public bool Open(SerialPortSettings settings)
    {
        OpenCount++;
        return true;
    }

    public void Close() => CloseCount++;

    public byte[] Read(int length, int timeoutMs) => _replies.Count == 0 ? Array.Empty<byte>() : _replies.Dequeue();

    public bool Write(byte[] data, int timeoutMs)
    {
        if (_bulkPackets > 0)
        {
            int take = Math.Min(Data, _bulkLen - _bulk.Count);
            _bulk.AddRange(data.Take(take));
            if (--_bulkPackets == 0) FinishBulk();
            return true;
        }
        if (data.Length != Packet || data[1] != 0xEF || data[2] != 0x69) return true;
        Handle((byte[])data.Clone());
        return true;
    }

    private static Folder Dirs(params string[] dirs)
    {
        var f = new Folder();
        f.Dirs.AddRange(dirs);
        return f;
    }

    private void Seed(string folder, IEnumerable<(string Name, long Size)> files)
    {
        var f = new Folder();
        foreach (var (name, size) in files)
        {
            f.Files.Add(name);
            _sizes[folder + name] = size;
        }
        _folders[folder] = f;
    }

    private static string Cut(string path) => path[..(path.LastIndexOf('/') + 1)];

    private static string PathOf(byte[] c, int arg) => Encoding.ASCII.GetString(c, 10, arg);

    private void Say(string text, bool pad)
    {
        var b = Encoding.ASCII.GetBytes(text);
        if (pad) Array.Resize(ref b, Reply);
        _replies.Enqueue(b);
    }

    private void StartBulk(byte op, int length, string path, byte[] header)
    {
        _bulkOp = op;
        _bulkLen = length;
        _bulkPath = path;
        _bulkHeader = header;
        _bulk.Clear();
        _bulkPackets = (length + Data - 1) / Data;
        if (_bulkPackets == 0) FinishBulk();
    }

    private void FinishBulk()
    {
        var bytes = _bulk.ToArray();
        _bulkPackets = 0;
        switch (_bulkOp)
        {
            case 111:
                _sizes[_bulkPath] = bytes.Length;
                LastUploadBytes = bytes;
                if (!WithholdDone) Say("file_rev_done", false);
                break;
            case 200:
                FullFrames++;
                LastFullFramePayload = bytes;
                break;
            case 204:
                DeltaFrames++;
                LastDeltaSeq = (_bulkHeader[0] << 24) | (_bulkHeader[1] << 16) | (_bulkHeader[2] << 8) | _bulkHeader[3];
                break;
        }
    }

    private void Handle(byte[] c)
    {
        byte op = c[0];
        int arg = (c[3] << 24) | (c[4] << 16) | (c[5] << 8) | c[6];
        Commands.Add(c);
        OpLog.Add(op);
        switch (op)
        {
            case 1:
                Say("chs_88inch.dev1_rom1.90\0", false);
                break;
            case 100:
                Say(StorageReply, false);
                break;
            case 101:
                List(PathOf(c, arg));
                break;
            case 102:
                Delete(PathOf(c, arg));
                break;
            case 110:
                Say(_sizes.TryGetValue(PathOf(c, arg), out var size) ? size.ToString() : "0", true);
                break;
            case 111:
                Create(c, arg);
                break;
            case 120:
                Play(PathOf(c, arg));
                break;
            case 121:
                Playing = false;
                break;
            case 123:
                Brightness = c[10];
                break;
            case 125:
                Cfg5 = c.Skip(10).Take(5).ToArray();
                break;
            case 130:
                RestartCount++;
                break;
            case 134:
                FramesReadyCount++;
                break;
            case 150:
                StopPolls++;
                if (!Playing && !StopNeverCompletes) Say("media_stop", false);
                break;
            case 200:
            case 202:
            case 208:
                StartBulk(op, arg, string.Empty, Array.Empty<byte>());
                break;
            case 204:
                StartBulk(op, arg, string.Empty, c.Skip(10).Take(4).ToArray());
                break;
            case 207:
                Say($"needReSend:{(NeedResend ? 1 : 0)}|renderCnt:{RenderCount}", true);
                break;
        }
    }

    private void List(string folder)
    {
        if (!_folders.TryGetValue(folder, out var f))
        {
            _folders[folder] = new Folder();
            Say("result:nodir-createdone", false);
            return;
        }
        Say("result:dir:" + string.Concat(f.Dirs.Select(d => d + "/")) + "file:" + string.Concat(f.Files.Select(n => n + "/")), false);
    }

    private void Delete(string path)
    {
        DeleteCount++;
        _sizes.Remove(path);
        if (_folders.TryGetValue(Cut(path), out var f)) f.Files.Remove(path[Cut(path).Length..]);
    }

    private void Create(byte[] c, int arg)
    {
        if (RejectCreate) return;
        string path = PathOf(c, arg);
        int size = c[10 + arg] | (c[11 + arg] << 8) | (c[12 + arg] << 16) | (c[13 + arg] << 24);
        if (!_folders.TryGetValue(Cut(path), out var f)) _folders[Cut(path)] = f = new Folder();
        string name = path[Cut(path).Length..];
        if (!f.Files.Contains(name)) f.Files.Add(name);
        Say("create_success", false);
        StartBulk(111, size, path, Array.Empty<byte>());
    }

    private void Play(string path)
    {
        PlayRequests++;
        if (!_sizes.ContainsKey(path)) return;
        Playing = true;
        PlayPath = path;
        Say("play_video_success", true);
    }
}
