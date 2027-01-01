// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Fps;

namespace OpenTurzx.Core.Helper;

// S08 sec 2.2.1 HLP4 (dispatch), HLP5 (nonce), HLP7 (10 s watchdog), HLP9 (cleanup). HLP-I2.

public sealed record HelperServerOptions(string Nonce, int ParentPid, string UserSid, int HelperPid, string Build);

// Seam: one ETW session owned by the helper. Dispose runs on every exit path (HLP9).
public interface IHelperEtwSession : IDisposable
{
    TraceStartResult Start(string mode);
    void Stop();
}

public interface IHelperEtwSessionFactory
{
    IHelperEtwSession Create(string name);
}

// Seam: FPS reading for one pid (HLP4 fps). Null = no target (state no-target).
public sealed record HelperFpsReading(double? Fps, string State, int Seq);

public interface IHelperFpsPipeline
{
    HelperFpsReading? Read(int pid);
}

public sealed class HelperServer : IDisposable
{
    public const string SessionName = "OpenTURZX-FPS-helper";
    public const long WatchdogMs = 10_000;

    private readonly HelperServerOptions _options;
    private readonly IHelperEtwSessionFactory _sessions;
    private readonly ITraceSessionRegistry _registry;
    private readonly IHelperFpsPipeline _pipeline;
    private readonly IFpsClock _clock;
    private readonly IFanReader? _fans;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _fansStop = new();
    private readonly ManualResetEventSlim _fansFirst = new(false);
    private FanResponse? _fansCache;
    private bool _fansStarted;
    private IHelperEtwSession? _session;
    private Stream? _pipe;
    private long _lastRequestMs;
    private bool _greeted;
    private bool _exited;

    public HelperServer(
        HelperServerOptions options,
        IHelperEtwSessionFactory sessions,
        ITraceSessionRegistry registry,
        IHelperFpsPipeline pipeline,
        IFpsClock clock,
        IFanReader? fans = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(clock);
        _options = options;
        _sessions = sessions;
        _registry = registry;
        _pipeline = pipeline;
        _clock = clock;
        _fans = fans;
        _lastRequestMs = clock.NowMs;
    }

    // Raised once when the helper exits (pipe close, watchdog, stop + close, or parent exit).
    public event Action? Exited;

    public bool HasExited
    {
        get
        {
            lock (_gate)
            {
                return _exited;
            }
        }
    }

    // Serves one connection on the duplex pipe stream until it closes or the helper exits. Never throws.
    public Task RunAsync(Stream pipe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pipe);
        lock (_gate)
        {
            _pipe = pipe;
            _lastRequestMs = _clock.NowMs;
            if (_fans != null && !_fansStarted)
            {
                _fansStarted = true;
                _ = Task.Run(() => FansWorker(_fansStop.Token));
            }
        }

        return Task.Run(() =>
        {
            try
            {
                StopStale();
                Loop(pipe, cancellationToken);
            }
            catch (Exception ex)
            {
                // Never throw out of the loop on a bad client (HLP4).
                System.Diagnostics.Trace.TraceError("helper server failed: " + ex.GetType().Name);
            }
            finally
            {
                Exit();
            }
        });
    }

    // Evaluates the watchdog against the injected clock (HLP7: no complete request for 10 s).
    public void CheckWatchdog()
    {
        bool fire;
        lock (_gate)
        {
            fire = !_exited && _clock.NowMs - _lastRequestMs >= WatchdogMs;
        }

        if (fire)
        {
            Exit();
        }
    }

    private void StopStale()
    {
        try
        {
            if (_registry.ActiveSessionNames().Contains(SessionName))
            {
                _registry.Stop(SessionName);
            }
        }
        catch
        {
            // Best effort (HLP9).
        }
    }

    private void Loop(Stream pipe, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && !HasExited)
        {
            byte[] payload;
            try
            {
                payload = FrameCodec.ReadFrame(pipe);
            }
            catch (FrameException ex)
            {
                if (!HasExited)
                {
                    TryWrite(pipe, Err(0, ex.Code));
                }

                return;
            }
            catch (Exception ex)
            {
                // A read error after Exit() or cancel is the normal end of the loop.
                if (!HasExited && !ct.IsCancellationRequested)
                {
                    System.Diagnostics.Trace.TraceWarning("helper pipe read failed: " + ex.GetType().Name);
                }

                return;
            }

            lock (_gate)
            {
                _lastRequestMs = _clock.NowMs;
            }

            var bad = HelperProtocol.CheckVersion(payload);
            if (bad != null)
            {
                TryWrite(pipe, bad);
                return;
            }

            if (!Handle(pipe, payload))
            {
                return;
            }
        }
    }

    // Returns false when the connection must close.
    private bool Handle(Stream pipe, byte[] payload)
    {
        var id = 0;
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            TryWrite(pipe, Err(0, HelperCodes.BadRequest));
            return true;
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            TryWrite(pipe, Err(0, HelperCodes.BadRequest));
            return true;
        }

        if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var idv))
        {
            id = idv;
        }

        var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

        if (type == "hello")
        {
            var nonce = root.TryGetProperty("nonce", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            if (nonce == null || !string.Equals(nonce, _options.Nonce, StringComparison.Ordinal))
            {
                TryWrite(pipe, Err(id, HelperCodes.BadNonce));
                return false;
            }

            _greeted = true;
            TryWrite(pipe, new HelloResponse
            {
                Id = id,
                Ok = true,
                HelperPid = _options.HelperPid,
                Nonce = _options.Nonce,
                Protocol = HelperProtocol.Version,
                Build = _options.Build,
            });
            return true;
        }

        if (!_greeted)
        {
            TryWrite(pipe, Err(id, HelperCodes.NotGreeted));
            return true;
        }

        try
        {
            switch (type)
            {
                case "status":
                    TryWrite(pipe, new StatusResponse { Id = id, Ok = true, Session = HasSession() ? "running" : "none", Etw = "ok" });
                    break;
                case "start":
                    TryWrite(pipe, Start(id, root));
                    break;
                case "stop":
                    StopSession();
                    TryWrite(pipe, new HelperResponse { Id = id, Ok = true });
                    break;
                case "fps":
                    TryWrite(pipe, Fps(id, root));
                    break;
                case "fans":
                    if (_fans == null)
                    {
                        TryWrite(pipe, Err(id, HelperCodes.BadRequest));
                        break;
                    }

                    var cached = CachedFans();
                    cached.Id = id;
                    TryWrite(pipe, cached);
                    break;
                case "heartbeat":
                    TryWrite(pipe, new HelperResponse { Id = id, Ok = true });
                    break;
                default:
                    TryWrite(pipe, Err(id, HelperCodes.BadRequest));
                    break;
            }
        }
        catch
        {
            TryWrite(pipe, Err(id, HelperCodes.Internal));
        }

        return true;
    }

    // Starts the refresh worker lazily; the pipe thread only reads the cache (waits at most 1.5 s for the first reading).
    private FanResponse CachedFans()
    {
        lock (_gate)
        {
            if (!_fansStarted)
            {
                _fansStarted = true;
                _ = Task.Run(() => FansWorker(_fansStop.Token));
            }
        }

        _fansFirst.Wait(1200);
        var c = Volatile.Read(ref _fansCache);
        return new FanResponse { Ok = true, Driver = c?.Driver ?? "warming", Fans = c?.Fans ?? Array.Empty<HelperFan>(), Volts = c?.Volts ?? Array.Empty<HelperVolt>(), CpuTemp = c?.CpuTemp, CpuPower = c?.CpuPower, Sensors = c?.Sensors ?? Array.Empty<HelperSensor>() };
    }

    private void FansWorker(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            FanResponse r;
            try
            {
                r = _fans!.Read();
            }
            catch
            {
                r = new FanResponse { Ok = true, Driver = "error" };
            }

            Volatile.Write(ref _fansCache, r);
            _fansFirst.Set();
            if (ct.WaitHandle.WaitOne(250))
            {
                return;
            }
        }
    }

    public void Dispose() => _fansStop.Cancel();

    private bool HasSession()
    {
        lock (_gate)
        {
            return _session != null;
        }
    }

    private HelperResponse Start(int id, JsonElement root)
    {
        var mode = root.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        if (string.IsNullOrEmpty(mode))
        {
            return Err(id, HelperCodes.BadRequest);
        }

        lock (_gate)
        {
            if (_session != null)
            {
                return new HelperResponse { Id = id, Ok = true };
            }

            var session = _sessions.Create(SessionName);
            var result = session.Start(mode);
            if (result == TraceStartResult.Ok)
            {
                _session = session;
                return new HelperResponse { Id = id, Ok = true };
            }

            session.Dispose();
            return Err(id, result == TraceStartResult.AccessDenied ? HelperCodes.NeedsAdmin : HelperCodes.SessionError);
        }
    }

    private HelperResponse Fps(int id, JsonElement root)
    {
        if (!root.TryGetProperty("pid", out var p) || p.ValueKind != JsonValueKind.Number || !p.TryGetInt32(out var pid) || pid <= 0)
        {
            return Err(id, HelperCodes.BadRequest);
        }

        var r = _pipeline.Read(pid);
        return r == null
            ? new FpsResponse { Id = id, Ok = true, Pid = pid, Fps = null, State = "no-target", Seq = 0 }
            : new FpsResponse { Id = id, Ok = true, Pid = pid, Fps = r.Fps, State = r.State, Seq = r.Seq };
    }

    private void StopSession()
    {
        IHelperEtwSession? s;
        lock (_gate)
        {
            s = _session;
            _session = null;
        }

        if (s != null)
        {
            try
            {
                s.Stop();
            }
            finally
            {
                s.Dispose();
            }
        }
    }

    private void Exit()
    {
        Stream? pipe;
        lock (_gate)
        {
            if (_exited)
            {
                return;
            }

            _exited = true;
            pipe = _pipe;
        }

        _fansStop.Cancel();
        try
        {
            StopSession();
        }
        catch
        {
            // Continue cleanup.
        }

        try
        {
            _registry.Stop(SessionName);
        }
        catch
        {
            // Best effort.
        }

        try
        {
            pipe?.Dispose();
        }
        catch
        {
            // Ignore.
        }

        Exited?.Invoke();
    }

    private static HelperResponse Err(int id, string code) => new() { Id = id, Ok = false, Code = code };

    private static void TryWrite(Stream pipe, HelperResponse message)
    {
        try
        {
            var json = message switch
            {
                FpsResponse f => HelperProtocol.ToJson(f),
                FanResponse fr => HelperProtocol.ToJson(fr),
                HelloResponse h => HelperProtocol.ToJson(h),
                StatusResponse st => HelperProtocol.ToJson(st),
                _ => HelperProtocol.ToJson(message),
            };
            FrameCodec.WriteFrame(pipe, Encoding.UTF8.GetBytes(json));
        }
        catch
        {
            // Client gone.
        }
    }

    private static void TryWrite(Stream pipe, BadVersionResponse message)
    {
        try
        {
            FrameCodec.WriteFrame(pipe, Encoding.UTF8.GetBytes(HelperProtocol.ToJson(message)));
        }
        catch
        {
            // Client gone.
        }
    }
}
