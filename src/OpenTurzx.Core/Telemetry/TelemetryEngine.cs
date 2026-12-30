// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenTurzx.Core.Telemetry;

// S06 sec 3-4 sampling engine.

// Time seam. Fake clock in tests; real impl wraps Stopwatch. Monotonic, in ms.
public interface ITimeSource
{
    long MonotonicMs { get; }
}

// Result of one provider read ticket. Engine polls IsCompleted on each tick; never blocks.
public interface IReadTicket
{
    bool IsCompleted { get; }
    object? Value { get; }
    Exception? Fault { get; }
}

// Read scheduler seam (S06 4): runs provider.Read off the tick thread.
// Real impl: thread pool task. Test impl: completes the ticket when the fake clock reaches start + latency,
// so 500 ms timeouts and slow providers are deterministic without real waiting.
public interface IReadScheduler
{
    IReadTicket Start(ITelemetryProvider provider, string key, string sub);
}

// Key served by a provider. Order 0 = primary, 1.. = fallbacks (S06 3.1).
public sealed record ProviderKey(string Key, int Order);

public sealed record ProbeResult(bool Available, string Reason);

// Sentinel returned by Read when a rate/counter source has no second sample yet (S06 4 startup).
// Engine maps it to status null-not-ready, not to an error. No exceptions for normal states.
public static class TelemetryReadSignal
{
    public static readonly object NotReady = new();
    // Returned by Read when the source needs elevation (e.g. ETW access denied). Engine maps it to null-needs-admin.
    public static readonly object NeedsAdmin = new();
}

// Optional: engine calls BeginTick once per tick before any read, so a provider can take one snapshot (S06 2.5).
public interface ITickAwareProvider
{
    void BeginTick();
}

public interface ITelemetryProvider : IDisposable
{
    string Id { get; }
    IReadOnlyList<ProviderKey> Keys { get; }
    bool NeedsAdmin { get; }
    bool IsRing0 { get; }
    // Cheap, side-effect free availability check.
    ProbeResult Probe();
    void Init();
    // Returns value or null. May throw (circuit breaker, S06 3.1) or be slow (scheduler timeout, S06 4).
    object? Read(string key, string sub);
}

public enum TelemetryStatus
{
    Ok,
    NullNoSensor,
    NullSafeMode,
    NullError,
    NullNeedsAdmin,
    NullNotReady,
}

public sealed record TelemetryReading(object? Value, TelemetryStatus Status, string? ProviderId);

// One demanded (key, sub) pair with its history length (S03 2..512, default 10).
public sealed record TelemetryBinding(string Key, string Sub = "", int History = 10);

// RED stubs (S06 T37, T39, T42, T45): Smoothing, HardwareChanges, Elevated, RequestElevation are accepted but not applied yet.
public sealed record TelemetryEngineOptions(
    bool SafeMode = true,
    TelemetrySmoothing? Smoothing = null,
    IHardwareChangeSource? HardwareChanges = null,
    bool Elevated = false,
    Action? RequestElevation = null,
    Func<string, string?, string?>? ModelFilter = null,
    long ReadTimeoutMs = 500,
    int TimeoutTripThreshold = 1,
    long TimeoutBreakerMs = 30000,
    long StaleMinMs = 3000);

public sealed class TelemetryEngine : IDisposable
{
    private const long BreakerMs = 30000;
    private const long FreeAfterMs = 10000;

    private readonly long _readTimeoutMs;
    private readonly int _timeoutTripThreshold;
    private readonly long _timeoutBreakerMs;
    private readonly long _staleMinMs;

    private sealed class ProviderState
    {
        public ProviderState(ITelemetryProvider provider) => Provider = provider;
        public ITelemetryProvider Provider { get; }
        public bool Available { get; set; }
        public bool SkippedRing0 { get; set; }
        public bool AdminBlocked { get; set; }
        public bool Initialized { get; set; }
        public long DisabledUntil { get; set; } = -1;
        public int ConsecutiveTimeouts { get; set; }
    }

    private sealed class Pair
    {
        public string Key = "";
        public string Sub = "";
        public int IntervalMs;
        public HistoryRing Ring = new(10);
        public long NextDue;
        public long RemovedAt = -1;
        public List<ProviderState> Candidates = new();
        public int CandidateIndex;
        public IReadTicket? Ticket;
        public long TicketStart;
        public bool SawError;
        public object? Good;
        public long GoodAt = long.MinValue;
        public string? GoodProvider;
        public TelemetryStatus LastStatus = TelemetryStatus.NullNotReady;
        public bool Published;
        public double? Ema;
    }

    private readonly object _gate = new();
    private readonly ITimeSource _time;
    private readonly IReadScheduler _scheduler;
    private readonly List<ProviderState> _providers = new();
    private readonly Dictionary<(string, string), Pair> _pairs = new();
    private readonly long _start;
    private bool _disposed;
    private bool _safe;
    private readonly bool _elevated;
    private readonly TelemetrySmoothing? _smoothing;
    private readonly IHardwareChangeSource? _hardware;
    private volatile bool _hardwarePending;

    // Diagnostic: fired when the engine unloads ring-0 providers on a full -> safe switch.
    public event EventHandler? DriverUnloaded;

    /// <summary>Providers the engine currently considers available (probe ok, not skipped or admin-blocked).</summary>
    public IReadOnlyList<ITelemetryProvider> AvailableProviders =>
        _providers.Where(p => p.Available).Select(p => p.Provider).ToList();

    private readonly Func<string, string?, string?>? _modelFilter;

    public TelemetryEngine(
        ITimeSource time,
        IReadScheduler scheduler,
        IEnumerable<ITelemetryProvider> providers,
        TelemetryEngineOptions? options = null)
    {
        _time = time;
        _scheduler = scheduler;
        _start = time.MonotonicMs;
        options ??= new TelemetryEngineOptions();
        bool safe = options.SafeMode;
        _safe = safe;
        _elevated = options.Elevated;
        _modelFilter = options.ModelFilter;
        _readTimeoutMs = Math.Max(50, options.ReadTimeoutMs);
        _timeoutTripThreshold = Math.Max(1, options.TimeoutTripThreshold);
        _timeoutBreakerMs = Math.Max(500, options.TimeoutBreakerMs);
        _staleMinMs = Math.Max(500, options.StaleMinMs);
        _smoothing = options.Smoothing is { Kind: TelemetrySmoothingKind.Ema } ? options.Smoothing : null;
        foreach (var p in providers)
        {
            var st = new ProviderState(p);
            _providers.Add(st);
            if (safe && p.IsRing0)
            {
                st.SkippedRing0 = true;
            }
            else
            {
                Activate(st);
            }
        }
        _hardware = options.HardwareChanges;
        if (_hardware != null) _hardware.HardwareChanged += OnHardwareChanged;
    }

    private void Activate(ProviderState st)
    {
        st.SkippedRing0 = false;
        st.AdminBlocked = st.Provider.NeedsAdmin && !_elevated;
        if (st.AdminBlocked) return;
        st.Available = SafeProbe(st.Provider);
        if (st.Available)
        {
            st.Provider.Init();
            st.Initialized = true;
        }
    }

    private void OnHardwareChanged(object? sender, EventArgs e) => _hardwarePending = true;

    private static bool SafeModeBlocked(Pair pair)
        => pair.Candidates.Count > 0 && pair.Candidates.TrueForAll(c => c.SkippedRing0);

    private static bool AdminBlocked(Pair pair)
        => pair.Candidates.Count > 0 && pair.Candidates.TrueForAll(c => c.SkippedRing0 || c.AdminBlocked);

    private static bool SafeProbe(ITelemetryProvider p)
    {
        try { return p.Probe().Available; }
        catch { return false; }
    }

    // Replaces the demand set. Capacity per (key, sub) = max History over its bindings, clamped 2..512.
    public void SetDemand(IEnumerable<TelemetryBinding> bindings)
    {
        lock (_gate)
        {
            long now = _time.MonotonicMs;
            var caps = new Dictionary<(string, string), int>();
            foreach (var b in bindings)
            {
                var id = (Canon(b.Key), b.Sub ?? string.Empty);
                caps[id] = caps.TryGetValue(id, out var c) ? Math.Max(c, b.History) : b.History;
            }
            foreach (var (id, cap) in caps)
            {
                if (!_pairs.TryGetValue(id, out var pair))
                {
                    pair = NewPair(id.Item1, id.Item2, cap, now);
                    _pairs[id] = pair;
                }
                else
                {
                    pair.Ring.SetCapacity(cap);
                }
                pair.RemovedAt = -1;
            }
            foreach (var pair in _pairs.Values)
            {
                if (!caps.ContainsKey((pair.Key, pair.Sub)) && pair.RemovedAt < 0)
                {
                    pair.RemovedAt = now;
                    pair.Ticket = null;
                }
            }
        }
    }

    private Pair NewPair(string key, string sub, int cap, long now)
    {
        var pair = new Pair
        {
            Key = key,
            Sub = sub,
            IntervalMs = TelemetryCatalogue.Resolve(key)?.IntervalMs ?? DefaultExtraIntervalMs(key),
            Ring = new HistoryRing(cap),
            NextDue = now,
        };
        foreach (var st in _providers)
        {
            foreach (var k in st.Provider.Keys)
            {
                if (k.Key == key)
                {
                    pair.Candidates.Add(st);
                    break;
                }
            }
        }
        pair.Candidates.Sort((a, b) => OrderOf(a, key).CompareTo(OrderOf(b, key)));
        return pair;
    }

    // Global vendor-agnostic refresh tiers for non-catalogue keys (static HW info = 60s, extra.* CPU/GPU = 250ms, RAM/Net = 500ms, rest = 1000ms).
    internal static int DefaultExtraIntervalMs(string key)
    {
        if (string.IsNullOrEmpty(key)) return 1000;
        if (key is "cpu.model.full" or "gpu.model.full" or "ram.modules" or "ram.parts" or "net.adapters" or "disk.info")
            return 60000;
        if (!key.StartsWith("extra.", StringComparison.OrdinalIgnoreCase)) return 1000;
        string rest = key.Substring(6);
        if (rest.StartsWith("amdcpu", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("intelcpu", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("cpu", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("gpu", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("nv", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("amdgpu", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("intelgpu", StringComparison.OrdinalIgnoreCase))
            return 250;
        if (rest.StartsWith("ram", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("memory", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("nic", StringComparison.OrdinalIgnoreCase)
            || rest.StartsWith("net", StringComparison.OrdinalIgnoreCase))
            return 500;
        return 1000;
    }

    private static int OrderOf(ProviderState st, string key)
    {
        foreach (var k in st.Provider.Keys)
            if (k.Key == key) return k.Order;
        return int.MaxValue;
    }

    // One poller step at the current time: starts due reads, collects finished ones, publishes, pushes history.
    public void Tick()
    {
        lock (_gate)
        {
            if (_disposed) return;
            long now = _time.MonotonicMs;
            if (_hardwarePending)
            {
                _hardwarePending = false;
                foreach (var st in _providers)
                {
                    if (st.Available && st.Provider is IHardwareAwareProvider hw)
                    {
                        try { hw.OnHardwareChanged(); } catch { }
                    }
                }
                foreach (var pair in _pairs.Values) { pair.Good = null; pair.NextDue = now; }
            }
            foreach (var st in _providers)
            {
                if (st.DisabledUntil >= 0 && now >= st.DisabledUntil)
                {
                    st.DisabledUntil = -1;
                    st.Available = SafeProbe(st.Provider);
                }
            }
            foreach (var st in _providers)
            {
                if (st.Available && st.Provider is ITickAwareProvider ta) ta.BeginTick();
            }
            List<(string, string)>? free = null;
            foreach (var (id, pair) in _pairs)
            {
                if (pair.RemovedAt >= 0)
                {
                    if (now - pair.RemovedAt >= FreeAfterMs) (free ??= new()).Add(id);
                    continue;
                }
                Step(pair, now);
            }
            if (free != null) foreach (var id in free) _pairs.Remove(id);
        }
    }

    private void Step(Pair pair, long now)
    {
        if (pair.Ticket == null)
        {
            if (now < pair.NextDue) return;
            pair.NextDue = _start + ((now - _start) / pair.IntervalMs + 1) * pair.IntervalMs;
            pair.CandidateIndex = -1;
            pair.SawError = false;
            if (!StartNext(pair, now)) return;
        }
        while (pair.Ticket != null)
        {
            var t = pair.Ticket;
            var st = pair.Candidates[pair.CandidateIndex];
            if (t.IsCompleted)
            {
                pair.Ticket = null;
                if (t.Fault != null)
                {
                    st.ConsecutiveTimeouts = 0;
                    Trip(st, now, BreakerMs);
                    pair.SawError = true;
                }
                else if (ReferenceEquals(t.Value, TelemetryReadSignal.NotReady))
                {
                    st.ConsecutiveTimeouts = 0;
                    Publish(pair, null, TelemetryStatus.NullNotReady, st.Provider.Id, now);
                    pair.NextDue = now; // not ready: retry on the next tick, do not wait a full interval
                    return;
                }
                else if (ReferenceEquals(t.Value, TelemetryReadSignal.NeedsAdmin))
                {
                    st.ConsecutiveTimeouts = 0;
                    Publish(pair, null, TelemetryStatus.NullNeedsAdmin, st.Provider.Id, now);
                    return;
                }
                else if (t.Value != null)
                {
                    st.ConsecutiveTimeouts = 0;
                    Publish(pair, t.Value, TelemetryStatus.Ok, st.Provider.Id, now);
                    return;
                }
                if (!StartNext(pair, now)) return;
            }
            else if (now - pair.TicketStart >= _readTimeoutMs)
            {
                pair.Ticket = null;
                if (++st.ConsecutiveTimeouts >= _timeoutTripThreshold)
                {
                    st.ConsecutiveTimeouts = 0;
                    Trip(st, now, _timeoutBreakerMs);
                }
                pair.SawError = true;
                if (!StartNext(pair, now)) return;
            }
            else
            {
                return;
            }
        }
    }

    // Starts the next usable candidate; publishes the terminal null state and returns false when none is left.
    private bool StartNext(Pair pair, long now)
    {
        while (++pair.CandidateIndex < pair.Candidates.Count)
        {
            var st = pair.Candidates[pair.CandidateIndex];
            if (!st.Available || st.SkippedRing0 || st.DisabledUntil >= 0) continue;
            pair.Ticket = _scheduler.Start(st.Provider, pair.Key, pair.Sub);
            pair.TicketStart = now;
            return true;
        }
        var status = pair.SawError ? TelemetryStatus.NullError
            : SafeModeBlocked(pair) ? TelemetryStatus.NullSafeMode
            : AdminBlocked(pair) ? TelemetryStatus.NullNeedsAdmin
            : TelemetryStatus.NullNoSensor;
        Publish(pair, null, status, null, now);
        return false;
    }

    private static void Trip(ProviderState st, long now, long breakerMs)
    {
        st.Available = false;
        st.DisabledUntil = now + breakerMs;
    }

    private void Publish(Pair pair, object? value, TelemetryStatus status, string? providerId, long now)
    {
        pair.Published = true;
        pair.LastStatus = status;
        if (value is double d && _smoothing != null)
        {
            double a = _smoothing.Alpha;
            d = pair.Ema is double prev ? a * d + (1 - a) * prev : d;
            pair.Ema = d;
            value = d;
        }
        pair.Ring.Add(value);
        if (value != null)
        {
            pair.Good = value;
            pair.GoodAt = now;
            pair.GoodProvider = providerId;
        }
    }

    private static string Canon(string key) => TelemetryCatalogue.Resolve(key)?.NeutralId ?? key;

    public TelemetryReading Get(string key, string sub = "")
    {
        key = Canon(key);
        var r = GetRaw(key, sub);
        return _modelFilter != null && r.Status == TelemetryStatus.Ok && key is "cpu.model" or "gpu.model" or "ram.model" && r.Value is string m
            ? r with { Value = _modelFilter(key, m) }
            : r;
    }

    private TelemetryReading GetRaw(string key, string sub)
    {
        lock (_gate)
        {
            if (!_pairs.TryGetValue((key, sub ?? string.Empty), out var pair) || !pair.Published)
            {
                if (pair != null && SafeModeBlocked(pair)) return new(null, TelemetryStatus.NullSafeMode, null);
                return new(null, pair == null ? TelemetryStatus.NullNoSensor : TelemetryStatus.NullNotReady, null);
            }
            long limit = Math.Max(3L * pair.IntervalMs, _staleMinMs);
            if (pair.Good != null && _time.MonotonicMs - pair.GoodAt <= limit)
                return new(pair.Good, TelemetryStatus.Ok, pair.GoodProvider);
            var status = pair.LastStatus == TelemetryStatus.Ok ? TelemetryStatus.NullError : pair.LastStatus;
            return new(null, status, null);
        }
    }

    // Returns min(n, stored) newest samples, oldest first. Nulls are kept.
    public IReadOnlyList<object?> GetHistory(string key, string sub, int n, bool fahrenheit = false)
    {
        key = Canon(key);
        lock (_gate)
        {
            if (!_pairs.TryGetValue((key, sub ?? string.Empty), out var pair)) return Array.Empty<object?>();
            var items = pair.Ring.Newest(n);
            if (!fahrenheit || key is not ("cpu.temp" or "gpu.temp" or "disk.temp")) return items;
            var list = new object?[items.Count];
            for (int i = 0; i < list.Length; i++)
                list[i] = items[i] is double c ? TelemetryTransforms.Fahrenheit(c) : items[i];
            return list;
        }
    }

    // S06 T37: safe -> full probes+inits ring-0 providers once; full -> safe disposes them and raises DriverUnloaded.
    public void SetSafeMode(bool safe)
    {
        bool unloaded = false;
        lock (_gate)
        {
            if (_disposed || safe == _safe) return;
            _safe = safe;
            foreach (var st in _providers)
            {
                if (!st.Provider.IsRing0) continue;
                if (!safe)
                {
                    Activate(st);
                    st.DisabledUntil = -1;
                }
                else
                {
                    if (st.Initialized)
                    {
                        try { st.Provider.Dispose(); } catch { }
                        unloaded = true;
                    }
                    st.Initialized = false;
                    st.Available = false;
                    st.SkippedRing0 = true;
                }
            }
        }
        if (unloaded) DriverUnloaded?.Invoke(this, EventArgs.Empty);
    }

    private const int DisposeBudgetMs = 1500;

    // Disposes providers off-thread; waits at most DisposeBudgetMs so a hung provider cannot block shutdown (T43).
    public void Dispose()
    {
        List<ITelemetryProvider> toDispose;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            if (_hardware != null) _hardware.HardwareChanged -= OnHardwareChanged;
            toDispose = new();
            foreach (var st in _providers)
                if (!(st.Provider.IsRing0 && !st.Initialized)) toDispose.Add(st.Provider);
            _pairs.Clear();
        }
        var worker = new System.Threading.Thread(() =>
        {
            foreach (var p in toDispose)
            {
                try { p.Dispose(); } catch { }
            }
        }) { IsBackground = true };
        worker.Start();
        worker.Join(DisposeBudgetMs);
    }
}
