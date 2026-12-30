// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.Core.Helper;

public enum HelperLinkState { Disconnected, Connected, HelperUnavailable }

public interface IHelperChannel : IDisposable
{
    string? Exchange(string requestJson, TimeSpan timeout);
}

public sealed record HelperPipeConnection(IHelperChannel Channel, int ServerProcessId);

public interface IHelperPipeConnector
{
    HelperPipeConnection? Connect(string pipeName, TimeSpan timeout);
}

public interface IElevatedProcess
{
    int ProcessId { get; }
    void Kill();
}

// HLP9: optional exit wait on the launched process (2 s grace before Kill).
public interface IElevatedProcessExit
{
    bool WaitForExit(TimeSpan timeout);
}

// ForceRunas: skip the permanent task and use the per-start runas path (S34 one-shot fallback).
public sealed record ElevatedLaunchRequest(string FilePath, string Arguments, bool ForceRunas = false);

// ViaTask: the helper was started by the permanent task (S34): the pipe client verifies the server identity.
public sealed record ElevatedLaunchResult(IElevatedProcess? Process, int Win32Error, bool ViaTask = false);

public interface IElevatedLauncher
{
    ElevatedLaunchResult Launch(ElevatedLaunchRequest request);
}

// S08 sec 2.2.1 HLP2/HLP6/HLP7: IFpsSource over the helper pipe; PID + nonce verification; tick = heartbeat.
public sealed class HelperFpsClient : IFpsSource, IFanSensors, IExtraSensorSource
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(2);
    private const int MaxConsecutiveTimeouts = 2;

    private readonly IHelperPipeConnector _connector;
    private IElevatedProcess _process;
    private string _pipeName;
    private string _nonce;
    private readonly object _gate = new();
    private readonly object _stateGate = new();
    private IHelperChannel? _channel;
    private int _nextId;
    private int _timeouts;
    private FpsSample _current = Unavailable;
    private FanSnapshot _fans = UnavailableFans;
    private double? _cpuTemp;
    private double? _cpuPower;
    private IReadOnlyList<ExtraSensor> _sensors = Array.Empty<ExtraSensor>();
    private IReadOnlyDictionary<string, double?> _extraValues = new Dictionary<string, double?>(StringComparer.Ordinal);

    public HelperFpsClient(IHelperPipeConnector connector, IElevatedProcess process, string pipeName, string nonce)
    {
        _connector = connector;
        _process = process;
        _pipeName = pipeName;
        _nonce = nonce;
    }

    // Unbound client (the launcher binds it on launch): lets fan status exist before any helper process.
    public HelperFpsClient(IHelperPipeConnector connector)
        : this(connector, null!, string.Empty, string.Empty) { }

    // Launcher: attach the freshly launched helper to this (possibly pre-created) client.
    public void Bind(IElevatedProcess process, string pipeName, string nonce)
    {
        lock (_gate) { _process = process; _pipeName = pipeName; _nonce = nonce; }
    }

    // Launcher: no helper link (e.g. UAC declined); reported through IFanSensors.Current.
    public void SetFanStatus(FanStatus status)
    {
        lock (_stateGate)
        {
            _fans = new FanSnapshot(status, Array.Empty<FanSensor>());
            ClearSensors();
        }
    }

    private static FpsSample Unavailable { get; } = new(false, false, null, null, null, null, null);

    private static FanSnapshot UnavailableFans { get; } = new(FanStatus.Unavailable, Array.Empty<FanSensor>());

    // S26 B2: set before Connect; fans are polled iff FanDemand.
    private volatile bool _fanDemand;
    // S34 Design 5: when set, a hello build that differs fails the connect (BuildMismatch) before any start request.
    public string? ExpectedBuild { get; set; }
    public bool BuildMismatch { get; private set; }

    public bool FanDemand { get => _fanDemand; set => _fanDemand = value; }

    // Set before Connect; the ETW fps mode starts iff FpsDemand (default true), independent of FanDemand.
    private volatile bool _fpsDemand = true;
    public bool FpsDemand { get => _fpsDemand; set => _fpsDemand = value; }
    private bool _fpsStarted;

    FanSnapshot IFanSensors.Current
    {
        get { lock (_stateGate) return _fans; }
    }

    // Latest CPU Tctl/Tdie temp (deg C) and package power (W) from the fans poll; null when the helper omits them or the fan link is not Ok.
    public double? CpuTemp
    {
        get { lock (_stateGate) return _fans.Status == FanStatus.Ok ? _cpuTemp : null; }
    }

    public double? CpuPower
    {
        get { lock (_stateGate) return _fans.Status == FanStatus.Ok ? _cpuPower : null; }
    }

    // Extra sensors of the last fans poll; empty when the fan link is not Ok.
    public IReadOnlyList<ExtraSensor> Sensors
    {
        get { lock (_stateGate) return _sensors; }
    }

    // Latest values of Sensors, keyed by sensor id.
    public IReadOnlyDictionary<string, double?> ExtraValues
    {
        get { lock (_stateGate) return _extraValues; }
    }

    public HelperLinkState State { get; private set; } = HelperLinkState.Disconnected;

    public FpsSample Current
    {
        get { lock (_stateGate) return _current; }
    }

    public bool Connect()
    {
        lock (_gate)
        {
            // One attempt only: no retry on another pipe (HLP6).
            var connection = _connector.Connect(_pipeName, ConnectTimeout);
            if (connection is null) return Fail();
            _channel = connection.Channel;
            if (connection.ServerProcessId != _process.ProcessId) return Fail();

            var hello = Send(new HelloRequest { Id = NextId(), Nonce = _nonce });
            if (hello is null) return Fail();
            HelloResponse? reply;
            try { reply = HelperProtocol.FromJson<HelloResponse>(hello); }
            catch (JsonException) { return Fail(); }
            if (!reply.Ok || reply.HelperPid != _process.ProcessId || !string.Equals(reply.Nonce, _nonce, StringComparison.Ordinal))
                return Fail();

            BuildMismatch = false;
            if (ExpectedBuild is not null && !string.Equals(reply.Build, ExpectedBuild, StringComparison.Ordinal))
            {
                BuildMismatch = true;
                return Fail();
            }

            if (FpsDemand)
            {
                var startJson = Send(new StartRequest { Id = NextId(), Mode = "fps" });
                if (startJson is null) return Fail();
                try
                {
                    if (!HelperProtocol.FromJson<HelperResponse>(startJson).Ok) return Fail();
                }
                catch (JsonException) { return Fail(); }
            }

            _timeouts = 0;
            _fpsStarted = FpsDemand;
            State = HelperLinkState.Connected;
            return true;
        }
    }

    public void Tick(int? targetPid)
    {
        lock (_gate)
        {
            if (State != HelperLinkState.Connected || _channel is null) return;
            HelperRequest request = targetPid is int pid
                ? new FpsRequest { Id = NextId(), Pid = pid }
                : new HeartbeatRequest { Id = NextId() };
            var json = Send(request);
            if (json is null)
            {
                if (++_timeouts >= MaxConsecutiveTimeouts) Fail();
                return;
            }

            if (FpsDemand != _fpsStarted) SyncFpsMode();
            if (FanDemand) TickFans();

            _timeouts = 0;
            try
            {
                if (targetPid is null)
                {
                    var hb = HelperProtocol.FromJson<HelperResponse>(json);
                    var next = hb.Ok
                        ? new FpsSample(true, true, null, string.Empty, 0.0, null, null)
                        : MapError(hb.Code);
                    lock (_stateGate) _current = next;
                    return;
                }

                var r = HelperProtocol.FromJson<FpsResponse>(json);
                var sample = r.Ok
                    ? new FpsSample(true, true, null, string.Equals(r.State, "no-target", StringComparison.Ordinal) ? string.Empty : targetPid.ToString(), r.Fps ?? 0, null, null)
                    : MapError(r.Code);
                lock (_stateGate) _current = sample;
            }
            catch (JsonException)
            {
                Fail();
            }
        }
    }

    // Late FPS demand flip on a connected client: start/stop ETW once; failures leave the flag so the next tick retries.
    private void SyncFpsMode()
    {
        HelperRequest req = FpsDemand ? new StartRequest { Id = NextId(), Mode = "fps" } : new StopRequest { Id = NextId() };
        if (Send(req) is not null) _fpsStarted = FpsDemand;
    }

    private void TickFans()
    {
        var fj = Send(new FanRequest { Id = NextId() });
        if (fj is null)
        {
            lock (_stateGate)
            {
                _fans = UnavailableFans;
                ClearSensors();
            }
            return;
        }

        try
        {
            var r = HelperProtocol.FromJson<FanResponse>(fj);
            var nextFans = !r.Ok
                ? UnavailableFans
                : new FanSnapshot(
                    r.Driver switch { "ok" => FanStatus.Ok, "missing" => FanStatus.Missing, "warming" => FanStatus.Unavailable, _ => FanStatus.Error },
                    r.Fans.Select(f => new FanSensor(f.Id, f.Name, f.Rpm)).ToList(),
                    (r.Volts ?? Array.Empty<HelperVolt>()).Select(v => new VoltSensor(v.Id, v.Name, v.Volts)).ToList());
            lock (_stateGate)
            {
                _fans = nextFans;
                _cpuTemp = r.CpuTemp;
                _cpuPower = r.CpuPower;
                if (_fans.Status == FanStatus.Ok) SetSensors(r.Sensors ?? Array.Empty<HelperSensor>());
                else ClearSensors();
            }
        }
        catch (JsonException)
        {
            lock (_stateGate)
            {
                _fans = UnavailableFans;
                ClearSensors();
            }
        }
    }

    private void SetSensors(IReadOnlyList<HelperSensor> sensors)
    {
        _sensors = sensors.Select(s => new ExtraSensor(s.Id, s.Name, ExtraSensorProvider.BuildKey(s.Id), s.Unit, true)).ToList();
        var values = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var s in sensors) values[s.Id] = s.Value;
        _extraValues = values;
    }

    private void ClearSensors() => SetSensors(Array.Empty<HelperSensor>());

    // Sends stop (best effort, 2 s) and closes the pipe (HLP9).
    public void Stop()
    {
        lock (_gate)
        {
            if (State == HelperLinkState.Connected && _channel is not null)
                Send(new StopRequest { Id = NextId() });
        }

        Close();
    }

    public void Close()
    {
        lock (_gate)
        {
            _channel?.Dispose();
            _channel = null;
            State = HelperLinkState.Disconnected;
            lock (_stateGate)
            {
                _current = Unavailable;
                _fans = UnavailableFans;
                ClearSensors();
            }
        }
    }

    private static FpsSample MapError(string code) =>
        code is HelperCodes.NeedsAdmin or HelperCodes.SessionError or HelperCodes.UnsupportedOs
            ? Unavailable
            : new FpsSample(true, true, null, null, 0, null, null);

    private int NextId() => ++_nextId;

    private string? Send(HelperRequest request) =>
        _channel!.Exchange(request is HelloRequest h ? HelperProtocol.ToJson(h)
            : request is FpsRequest f ? HelperProtocol.ToJson(f)
            : request is StopRequest s ? HelperProtocol.ToJson(s)
            : request is StartRequest st ? HelperProtocol.ToJson(st)
            : request is FanRequest fr ? HelperProtocol.ToJson(fr)
            : HelperProtocol.ToJson((HeartbeatRequest)request), RequestTimeout);

    private bool Fail()
    {
        _channel?.Dispose();
        _channel = null;
        State = HelperLinkState.HelperUnavailable;
        lock (_stateGate)
        {
            _current = Unavailable;
            _fans = UnavailableFans;
            ClearSensors();
        }
        return false;
    }
}
