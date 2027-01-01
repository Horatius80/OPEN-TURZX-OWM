// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Transports.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 2.1 settings and S12 D2 (SerialPortAdapter over System.IO.Ports). No hardware: the port used is
// asserted absent from the SetupAPI COM list before any Open call, so no real COM port is touched.
// RED: SerialPortAdapter.cs is signature-only; tests are expected to fail with NotImplementedException.
public class SerialPortAdapterTests
{
    private const string MissingPort = "COM250";

    private static readonly SerialPortSettings Line = new(115200, 8, SerialParity.None, 1, true, true);

    // Precondition via the existing SetupAPI enumerator (lists COM names only, opens nothing).
    private static void AssertPortAbsent() =>
        Assert.DoesNotContain(new SerialPortEnumerator().Enumerate(), e => e.PortName == MissingPort);

    [Fact]
    public void Open_on_missing_port_returns_false_without_throwing()
    {
        AssertPortAbsent();
        var adapter = new SerialPortAdapter(MissingPort);

        bool opened = true;
        var ex = Record.Exception(() => opened = adapter.Open(Line));

        Assert.Null(ex);
        Assert.False(opened);
    }

    [Fact]
    public void Write_and_Read_before_Open_return_false_and_empty_without_throwing()
    {
        AssertPortAbsent();
        var adapter = new SerialPortAdapter(MissingPort);

        bool wrote = true;
        byte[] read = new byte[] { 0xFF };
        var ex = Record.Exception(() =>
        {
            wrote = adapter.Write(new byte[] { 0x01, 0x02 }, 10);
            read = adapter.Read(16, 10);
        });

        Assert.Null(ex);
        Assert.False(wrote);
        Assert.Empty(read);
    }

    [Fact]
    public void Close_twice_does_not_throw()
    {
        AssertPortAbsent();
        var adapter = new SerialPortAdapter(MissingPort);

        var ex = Record.Exception(() =>
        {
            adapter.Close();
            adapter.Close();
        });

        Assert.Null(ex);
    }

    [Fact]
    public void Configure_returns_S01_2_1_line_settings()
    {
        var cfg = SerialPortAdapter.Configure(Line);

        Assert.Equal(115200, cfg.BaudRate);
        Assert.Equal(8, cfg.DataBits);
        Assert.Equal(SerialParity.None, cfg.Parity);
        Assert.Equal(1, cfg.StopBits);
        Assert.True(cfg.DtrEnable);
        Assert.True(cfg.RtsEnable);
        Assert.Equal(SerialHandshake.None, cfg.Handshake);
        Assert.Equal(100, cfg.ReadTimeoutMs);
        Assert.Equal(5000, cfg.WriteTimeoutMs);
    }

    [Fact]
    public void Configure_takes_DTR_and_RTS_from_settings_not_hard_coded()
    {
        var off = new SerialPortSettings(115200, 8, SerialParity.None, 1, false, false);

        var cfg = SerialPortAdapter.Configure(off);

        Assert.False(cfg.DtrEnable);
        Assert.False(cfg.RtsEnable);
    }

    private static (Func<int, int, byte[]> Reader, System.Collections.Generic.List<(int Max, int Timeout)> Calls) Script(params byte[][] chunks)
    {
        var calls = new System.Collections.Generic.List<(int Max, int Timeout)>();
        var q = new System.Collections.Generic.Queue<byte[]>(chunks);
        return ((max, timeout) => { calls.Add((max, timeout)); return q.Count > 0 ? q.Dequeue() : Array.Empty<byte>(); }, calls);
    }

    private sealed class Clock
    {
        public long Now;
        public int Slept;
        public int MaxStep;
        public void Sleep(int ms) { Slept += ms; Now += ms; MaxStep = Math.Max(MaxStep, ms); }
    }

    [Fact]
    public void ReadUntil_InstantEmptyThenData_ReturnsDataBeforeDeadline()
    {
        var (r, _) = Script(Array.Empty<byte>(), Array.Empty<byte>(), new byte[20]);
        var c = new Clock();

        var res = SerialPortAdapter.ReadUntil(1024, 3000, SerialPortAdapter.QuietGapMs, r, () => c.Now, c.Sleep, () => null);

        Assert.Equal(20, res.Length);
        Assert.True(c.Slept > 0 && c.Slept < 3000);
    }

    [Fact]
    public void ReadUntil_AlwaysEmpty_StopsAtDeadline_NoMoreThanTimeoutSleep()
    {
        var (r, _) = Script();
        var c = new Clock();

        var res = SerialPortAdapter.ReadUntil(1024, 100, SerialPortAdapter.QuietGapMs, r, () => c.Now, c.Sleep, () => null);

        Assert.Empty(res);
        Assert.Equal(100, c.Slept);
        Assert.True(c.MaxStep <= 10);
    }

    [Fact]
    public void ReadUntil_DataFirst_NoSleep_SingleCoalesce()
    {
        var (r, calls) = Script(new byte[] { 1, 2 });
        var c = new Clock();

        var res = SerialPortAdapter.ReadUntil(1024, 3000, SerialPortAdapter.QuietGapMs, r, () => c.Now, c.Sleep, () => null);

        Assert.Equal(new byte[] { 1, 2 }, res);
        Assert.Equal(0, c.Slept);
        Assert.Equal(new[] { 3000, 50 }, calls.ConvertAll(x => x.Timeout));
    }

    [Fact]
    public void ReadUntil_ReceivesRemainingTimeoutOnRetry()
    {
        var (r, calls) = Script(Array.Empty<byte>(), new byte[] { 7 });
        var c = new Clock();

        SerialPortAdapter.ReadUntil(1024, 3000, SerialPortAdapter.QuietGapMs, r, () => c.Now, c.Sleep, () => null);

        Assert.Equal(3000, calls[0].Timeout);
        Assert.Equal(3000 - c.Slept, calls[1].Timeout);
    }

    [Fact]
    public void ReadUntil_ZeroTimeout_OneAttempt()
    {
        var (r, calls) = Script();
        var c = new Clock();

        var res = SerialPortAdapter.ReadUntil(1024, 0, SerialPortAdapter.QuietGapMs, r, () => c.Now, c.Sleep, () => null);

        Assert.Empty(res);
        Assert.Single(calls);
        Assert.Equal(0, c.Slept);
    }

    [Fact]
    public void ReadUntil_FaultOnOtherInstance_DoesNotChangeDecision()
    {
        string? faultA = "IOException";
        string? faultB = null;
        var (ra, callsA) = Script();
        var (rb, callsB) = Script();
        var ca = new Clock();
        var cb = new Clock();

        SerialPortAdapter.ReadUntil(1024, 100, SerialPortAdapter.QuietGapMs, ra, () => ca.Now, ca.Sleep, () => faultA);
        SerialPortAdapter.ReadUntil(1024, 100, SerialPortAdapter.QuietGapMs, rb, () => cb.Now, cb.Sleep, () => faultB);

        Assert.Single(callsA);
        Assert.Equal(0, ca.Slept);
        Assert.True(callsB.Count > 1);
        Assert.Equal(100, cb.Slept);
    }

    [Fact]
    public void ReadUntil_ZeroRemaining_ChunkTimeoutAtLeastOne()
    {
        var (r, calls) = Script();
        var c = new Clock();

        SerialPortAdapter.ReadUntil(1024, 0, SerialPortAdapter.QuietGapMs, r, () => c.Now, c.Sleep, () => null);

        Assert.True(calls[0].Timeout >= 1);
    }

    [Fact]
    public void Coalesce_SplitReplyOneByteThenRest_ReturnsWholeReply()
    {
        var (r, _) = Script(new byte[1] { 54 }, new byte[22]);

        Assert.Equal(23, SerialPortAdapter.Coalesce(1024, 1000, SerialPortAdapter.QuietGapMs, r).Length);
    }

    [Fact]
    public void Coalesce_ReplyOverThreeChunks_Concatenated()
    {
        var (r, _) = Script(new byte[] { 1 }, new byte[] { 2, 3 }, new byte[] { 4 });

        Assert.Equal(new byte[] { 1, 2, 3, 4 }, SerialPortAdapter.Coalesce(1024, 1000, SerialPortAdapter.QuietGapMs, r));
    }

    [Fact]
    public void Coalesce_WholeReplyInOneChunk_OneExtraQuietRead()
    {
        var (r, calls) = Script(new byte[] { 1, 2, 3 });

        var res = SerialPortAdapter.Coalesce(1024, 1000, SerialPortAdapter.QuietGapMs, r);

        Assert.Equal(new byte[] { 1, 2, 3 }, res);
        Assert.Equal(2, calls.Count);
        Assert.Equal(SerialPortAdapter.QuietGapMs, calls[1].Timeout);
    }

    [Fact]
    public void Coalesce_NoReply_ReturnsEmpty_SingleRead()
    {
        var (r, calls) = Script();

        Assert.Empty(SerialPortAdapter.Coalesce(1024, 1000, SerialPortAdapter.QuietGapMs, r));
        Assert.Single(calls);
        Assert.Equal(1000, calls[0].Timeout);
    }

    [Fact]
    public void Coalesce_CapsAtLength_NeverExceeds1024()
    {
        var (r, calls) = Script(new byte[1000], new byte[100]);

        var res = SerialPortAdapter.Coalesce(1024, 1000, SerialPortAdapter.QuietGapMs, r);

        Assert.Equal(1024, res.Length);
        Assert.Equal(24, calls[1].Max);
    }

    [Fact]
    public void Coalesce_ReplyExactlyLength_NoFurtherRead()
    {
        var (r, calls) = Script(new byte[16]);

        Assert.Equal(16, SerialPortAdapter.Coalesce(16, 1000, SerialPortAdapter.QuietGapMs, r).Length);
        Assert.Single(calls);
    }

    [Fact]
    public void Coalesce_FirstReadUsesCallerTimeout_FollowUpsUseQuietGap()
    {
        var (r, calls) = Script(new byte[] { 1 }, new byte[] { 2 });

        SerialPortAdapter.Coalesce(1024, 2000, SerialPortAdapter.QuietGapMs, r);

        Assert.Equal(new[] { 2000, 50, 50 }, calls.ConvertAll(c => c.Timeout));
    }

    [Fact]
    public void Coalesce_TrailingNul_PreservedInBytes()
    {
        var (r, _) = Script(new byte[] { 65 }, new byte[] { 0 });

        Assert.Equal(new byte[] { 65, 0 }, SerialPortAdapter.Coalesce(1024, 1000, SerialPortAdapter.QuietGapMs, r));
    }

    // T1211 R1-A3: denial must propagate so DeviceRuntime can map it to Busy; every other error stays false.
    // The real SerialPort cannot throw on a free port, so the propagating path is asserted at the seam the
    // runtime consumes (fake ISerialPort -> DeviceRuntime), mirroring the contract SerialPortAdapter.Open must keep.
    [Fact]
    public void T1211_Open_access_denied_propagates_to_runtime_as_Busy_without_usb_restart()
    {
        var sched = new DenialScheduler();
        var link = new DenyingPort();
        DeviceRuntime rt = new(() => new[] { DenialCandidate() }, _ => link, sched);

        rt.StartDiscovery();

        Assert.Equal(DeviceRuntimeState.Busy, SingleState(rt));
        Assert.Equal(0, link.Restarts);
        Assert.Equal(1, link.OpenCalls);
    }

    [Fact]
    public void T1211_Open_port_free_again_connects_on_next_try()
    {
        var sched = new DenialScheduler();
        var link = new DenyingPort();
        DeviceRuntime rt = new(() => new[] { DenialCandidate() }, _ => link, sched);

        rt.StartDiscovery();
        Assert.Equal(DeviceRuntimeState.Busy, SingleState(rt));

        link.Denied = false;
        sched.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(DeviceRuntimeState.Connected, SingleState(rt));
        Assert.Equal(2, link.OpenCalls);
        Assert.Equal(0, link.Restarts);
    }

    [Fact]
    public void T1211_Open_other_errors_still_return_false_without_throwing()
    {
        AssertPortAbsent();
        var adapter = new SerialPortAdapter(MissingPort);

        bool opened = true;
        var ex = Record.Exception(() => opened = adapter.Open(Line));

        Assert.Null(ex);
        Assert.False(opened);
    }

    private static DeviceCandidate DenialCandidate() =>
        new(TransportChoice.Serial, 0x1234, 0x5678, "SN-T1211", @"\\?\usb#vid_1234&pid_5678#SN-T1211");

    private static DeviceRuntimeState SingleState(DeviceRuntime rt) =>
        Assert.Single(rt.Devices).State;

    // Fake IDeviceLink that refuses Open with access-denied while Denied is true (the seam DeviceRuntime consumes).
    private sealed class DenyingPort : IDeviceLink
    {
        public bool Denied { get; set; } = true;
        public int OpenCalls { get; private set; }
        public int Restarts { get; private set; }

        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;

        public bool Open()
        {
            OpenCalls++;
            if (Denied) throw new UnauthorizedAccessException("Access to the port is denied.");
            return true;
        }

        public void Close() { }
        public bool SetBrightness(int percent) => true;
        public bool SetRotation(int degrees) => true;
        public bool PowerOff() => true;
        public bool Wake() => true;
        public bool Send(FrameDecisionKind kind, byte[] payload) => true;
    }

    // Minimal scheduler: RunFirst runs inline; Every ticks fire once per Advance (periodic like the real one).
    private sealed class DenialScheduler : IDeviceScheduler
    {
        private readonly List<(TimeSpan Due, Action Tick)> _jobs = new();
        public TimeSpan Now { get; private set; } = TimeSpan.Zero;

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _jobs.Add((Now + period, tick));
            return new NoopHandle();
        }

        public Task RunFirst(Action work) { work(); return Task.CompletedTask; }

        public void Advance(TimeSpan by)
        {
            TimeSpan end = Now + by;
            bool fired = true;
            while (fired)
            {
                fired = false;
                foreach (var job in _jobs.Where(j => j.Due <= end).OrderBy(j => j.Due).ToList())
                {
                    int idx = _jobs.IndexOf(job);
                    var (due, tick) = job;
                    Now = due;
                    tick();
                    _jobs[idx] = (due.Add(TimeSpan.FromSeconds(10)), tick);
                    fired = true;
                }
            }
        }

        private sealed class NoopHandle : IDisposable { public void Dispose() { } }
    }
}
