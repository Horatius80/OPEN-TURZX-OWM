// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 sec 5 RED: T02 (engine), T29, T31, T34-T39, T42, T43, T44, T45, T47, T48, T50, T51.
// Fake clock, scripted providers, lazy scheduler, fake OS/S07/S13 sources. Headless, no hardware.
public sealed class TelemetryModesTests
{
    private const int TickMs = 250;
    private static readonly string[] Ring0Keys = { "cpu.power", "cpu.voltage", "cpu.fan", "fan.case1", "fan.case2", "fan.pump" };
    private static readonly string[] FpsKeys = { "fps", "fps.low1", "fps.frametime", "fps.mode", "fps.target" };
    private static readonly string[] WeatherNumeric = { "weather.temp", "weather.feels", "weather.min", "weather.max", "weather.humidity", "weather.wind", "weather.beaufort", "weather.cond" };
    private static readonly string[] WeatherText = { "weather.text", "weather.windDir", "weather.icon", "weather.city", "weather.updated" };

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    // Ticket reads the provider on first poll (zero latency).
    private sealed class LazyScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub) => new LazyTicket(provider, key, sub);

        private sealed class LazyTicket : IReadTicket
        {
            private readonly ITelemetryProvider _provider;
            private readonly string _key;
            private readonly string _sub;
            private bool _done;
            private object? _value;
            private Exception? _fault;

            public LazyTicket(ITelemetryProvider provider, string key, string sub)
            {
                _provider = provider;
                _key = key;
                _sub = sub;
            }

            public bool IsCompleted
            {
                get
                {
                    if (!_done)
                    {
                        _done = true;
                        try { _value = _provider.Read(_key, _sub); }
                        catch (Exception e) { _fault = e; }
                    }
                    return true;
                }
            }

            public object? Value => _value;
            public Exception? Fault => _fault;
        }
    }

    // Scripted provider: per-key function of zero-based read index; counters for probe, init, dispose.
    private sealed class ScriptedProvider : ITelemetryProvider
    {
        public ScriptedProvider(string id, bool ring0, bool needsAdmin, params ProviderKey[] keys)
        {
            Id = id;
            IsRing0 = ring0;
            NeedsAdmin = needsAdmin;
            Keys = keys;
        }

        public string Id { get; }
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin { get; }
        public bool IsRing0 { get; }
        public int ProbeCount { get; private set; }
        public int InitCount { get; private set; }
        public int DisposeCount { get; private set; }
        public Dictionary<string, Func<int, object?>> Script { get; } = new();
        public Dictionary<string, int> ReadCounts { get; } = new();
        // Optional gate: Dispose blocks until set (hung provider, T43). Bounded at 10 s as a safety net.
        public ManualResetEventSlim? DisposeGate { get; init; }

        public ProbeResult Probe()
        {
            ProbeCount++;
            return new ProbeResult(true, string.Empty);
        }

        public void Init() => InitCount++;

        public object? Read(string key, string sub)
        {
            int index = ReadCounts.TryGetValue(key, out var n) ? n : 0;
            ReadCounts[key] = index + 1;
            return Script.TryGetValue(key, out var f) ? f(index) : null;
        }

        public void Dispose()
        {
            DisposeGate?.Wait(10000);
            DisposeCount++;
        }
    }

    // Cached OS inventory: provider keeps a snapshot until OnHardwareChanged re-enumerates it (T45).
    private sealed class FakeOs
    {
        public HashSet<string> Drives { get; } = new();
        public HashSet<string> Nics { get; } = new();
    }

    private sealed class InventoryProvider : ITelemetryProvider, IHardwareAwareProvider
    {
        private readonly FakeOs _os;
        private HashSet<string> _cachedDrives;
        private HashSet<string> _cachedNics;

        public InventoryProvider(FakeOs os)
        {
            _os = os;
            _cachedDrives = new HashSet<string>(os.Drives);
            _cachedNics = new HashSet<string>(os.Nics);
        }

        public string Id => "inventory";
        public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("disk.volume.used", 0), new ProviderKey("net.up", 0) };
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public int RefreshCount { get; private set; }

        public ProbeResult Probe() => new(true, string.Empty);
        public void Init() { }

        public object? Read(string key, string sub)
        {
            if (key == "disk.volume.used" && _cachedDrives.Contains(sub)) return 75.0;
            if (key == "net.up" && _cachedNics.Contains(sub)) return 1.0;
            return null;
        }

        public void OnHardwareChanged()
        {
            _cachedDrives = new HashSet<string>(_os.Drives);
            _cachedNics = new HashSet<string>(_os.Nics);
            RefreshCount++;
        }

        public void Dispose() { }
    }

    private sealed class FakeHardwareSource : IHardwareChangeSource
    {
        public event EventHandler? HardwareChanged;
        public void Raise() => HardwareChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeFpsSource : IFpsSource
    {
        public FpsSample Current { get; set; } = new(true, false, null, null, null, null, null);
    }

    private sealed class FakeWeatherSource : IWeatherSource
    {
        public WeatherSourceState State { get; set; } = WeatherSourceState.Ok;
        public Dictionary<string, object?> Values { get; } = new();
        public object? Read(string key) => Values.TryGetValue(key, out var v) ? v : null;
    }

    private static Func<int, object?> Seq(params object?[] values) => i => i < values.Length ? values[i] : null;

    private static TelemetryEngine Build(FakeClock clock, ITelemetryProvider[] providers, TelemetryEngineOptions? options = null)
        => new(clock, new LazyScheduler(), providers, options ?? new TelemetryEngineOptions());

    // Ticks at clock values 0, 250, ... before each advance; after Run(ms) the clock reads ms.
    private static void Run(TelemetryEngine engine, FakeClock clock, long ms)
    {
        for (long t = 0; t < ms; t += TickMs)
        {
            engine.Tick();
            clock.Advance(TickMs);
        }
    }

    // T02 engine part: StaticText is a label item, not a telemetry key. A binding to it resolves to null, status null-no-sensor.
    [Fact]
    public void T02_StaticTextBindingResolvesToNullNoSensor()
    {
        var clock = new FakeClock();
        using var engine = Build(clock, Array.Empty<ITelemetryProvider>());
        engine.SetDemand(new[] { new TelemetryBinding("StaticText") });
        Run(engine, clock, 500);

        var reading = engine.Get("StaticText", "");
        Assert.Null(reading.Value);
        Assert.Equal(TelemetryStatus.NullNoSensor, reading.Status);
    }

    // T29 history Fahrenheit: stored in Celsius; GetHistory(fahrenheit) converts each sample; null stays null.
    [Fact]
    public void T29_HistoryFahrenheitConvertsEachSampleAndKeepsNull()
    {
        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-temp", false, false, new ProviderKey("cpu.temp", 0));
        provider.Script["cpu.temp"] = Seq(60.0, 36.6, null);
        using var engine = Build(clock, new ITelemetryProvider[] { provider });
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp", "", 3) });
        Run(engine, clock, 3000);

        var celsius = engine.GetHistory("cpu.temp", "", 3);
        Assert.Equal(3, celsius.Count);
        Assert.Equal(60.0, Assert.IsType<double>(celsius[0]), 6);
        Assert.Equal(36.6, Assert.IsType<double>(celsius[1]), 6);
        Assert.Null(celsius[2]);

        var fahrenheit = engine.GetHistory("cpu.temp", "", 3, fahrenheit: true);
        Assert.Equal(3, fahrenheit.Count);
        Assert.Equal(140.0, Assert.IsType<double>(fahrenheit[0]), 6);
        Assert.Equal(97.88, Assert.IsType<double>(fahrenheit[1]), 6);
        Assert.Null(fahrenheit[2]);
    }

    // T31 null display (consumer side): a null value formats as the placeholder "--" (S03).
    [Fact]
    public void T31_NullValueFormatsAsPlaceholder()
    {
        var row = TelemetryCatalogue.Resolve("cpu.temp");
        Assert.NotNull(row);
        Assert.Equal("--", TelemetryFormatter.Format(row!, null));
    }

    // T31 null display: ring/bar rate for null is 0; null model string shows "--". Missing consumer API -> RED.
    [Fact]
    public void T31_NullBarRateIsZeroAndNullTextIsPlaceholder()
    {
        Assert.Equal(0.0, TelemetryDisplay.BarRate(null), 6);
        Assert.Equal("--", TelemetryDisplay.Text(null));
    }

    // T34 safe mode (default): a ring0 provider is never probed or initialised; safe providers still run.
    [Fact]
    public void T34_SafeModeNeverProbesOrInitsRing0Provider()
    {
        var clock = new FakeClock();
        var ring0 = new ScriptedProvider("ring0", true, false, new ProviderKey("cpu.temp", 0));
        ring0.Script["cpu.temp"] = Seq(70.0);
        var basic = new ScriptedProvider("basic", false, false, new ProviderKey("cpu.load", 0));
        basic.Script["cpu.load"] = Seq(10.0);
        using var engine = Build(clock, new ITelemetryProvider[] { ring0, basic }, new TelemetryEngineOptions(SafeMode: true));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp"), new TelemetryBinding("cpu.load") });
        Run(engine, clock, 1000);

        Assert.Equal(0, ring0.ProbeCount);
        Assert.Equal(0, ring0.InitCount);
        Assert.Equal(10.0, Assert.IsType<double>(engine.Get("cpu.load", "").Value), 6);
    }

    // T35 safe mode keys: ring0-backed keys report null-safe-mode even if a ring0 provider exists; safe-class keys are served.
    [Fact]
    public void T35_SafeModeBlocksRing0KeysAndServesSafeKeys()
    {
        var clock = new FakeClock();
        var ring0 = new ScriptedProvider("ring0", true, false, Ring0Keys.Select(k => new ProviderKey(k, 0)).ToArray());
        foreach (var k in Ring0Keys) ring0.Script[k] = Seq(1.0);
        var safe = new ScriptedProvider("safe", false, false, new ProviderKey("cpu.load", 0));
        safe.Script["cpu.load"] = Seq(55.5);
        using var engine = Build(clock, new ITelemetryProvider[] { ring0, safe });
        engine.SetDemand(Ring0Keys.Select(k => new TelemetryBinding(k)).Append(new TelemetryBinding("cpu.load")).ToArray());
        Run(engine, clock, 500);

        foreach (var k in Ring0Keys)
        {
            var reading = engine.Get(k, "");
            Assert.Null(reading.Value);
            Assert.Equal(TelemetryStatus.NullSafeMode, reading.Status);
        }
        var load = engine.Get("cpu.load", "");
        Assert.Equal(TelemetryStatus.Ok, load.Status);
        Assert.Equal(55.5, Assert.IsType<double>(load.Value), 6);
    }

    // T36 safe partial: cpu.temp with ring0 primary + thermal-zone fallback returns the fallback; with no fallback null.
    [Fact]
    public void T36_SafeModeFallsBackToThermalZoneOrNull()
    {
        var clock = new FakeClock();
        var ring0 = new ScriptedProvider("ring0", true, false, new ProviderKey("cpu.temp", 0));
        ring0.Script["cpu.temp"] = Seq(70.0);
        var zone = new ScriptedProvider("thermal-zone", false, false, new ProviderKey("cpu.temp", 1));
        zone.Script["cpu.temp"] = Seq(45.0);
        using var withFallback = Build(clock, new ITelemetryProvider[] { ring0, zone });
        withFallback.SetDemand(new[] { new TelemetryBinding("cpu.temp") });
        Run(withFallback, clock, 500);

        var reading = withFallback.Get("cpu.temp", "");
        Assert.Equal(45.0, Assert.IsType<double>(reading.Value), 6);
        Assert.Equal(TelemetryStatus.Ok, reading.Status);
        Assert.Equal("thermal-zone", reading.ProviderId);

        var noFallbackClock = new FakeClock();
        var ringOnly = new ScriptedProvider("ring0-only", true, false, new ProviderKey("cpu.temp", 0));
        ringOnly.Script["cpu.temp"] = Seq(70.0);
        using var noFallback = Build(noFallbackClock, new ITelemetryProvider[] { ringOnly });
        noFallback.SetDemand(new[] { new TelemetryBinding("cpu.temp") });
        Run(noFallback, noFallbackClock, 500);

        var none = noFallback.Get("cpu.temp", "");
        Assert.Null(none.Value);
        Assert.Equal(TelemetryStatus.NullSafeMode, none.Status);
    }

    // T37 mode switch: safe -> full inits the ring0 provider once; full -> safe disposes it; toggling twice leaks nothing.
    [Fact]
    public void T37_ModeSwitchInitsAndDisposesRing0Once()
    {
        var clock = new FakeClock();
        var ring0 = new ScriptedProvider("ring0", true, false, new ProviderKey("cpu.temp", 0));
        ring0.Script["cpu.temp"] = Seq(70.0);
        using var engine = Build(clock, new ITelemetryProvider[] { ring0 }, new TelemetryEngineOptions(SafeMode: true));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.temp") });
        Run(engine, clock, 250);
        Assert.Equal(0, ring0.InitCount);

        engine.SetSafeMode(false);
        Run(engine, clock, 250);
        Assert.Equal(1, ring0.InitCount);

        engine.SetSafeMode(true);
        Assert.Equal(1, ring0.DisposeCount);

        engine.SetSafeMode(false);
        engine.SetSafeMode(true);
        Assert.Equal(2, ring0.InitCount);
        Assert.Equal(ring0.InitCount, ring0.DisposeCount);
    }

    // T38 fresh settings -> safeMode true (engine options default).
    [Fact]
    public void T38_FreshOptionsDefaultToSafeMode()
    {
        Assert.True(new TelemetryEngineOptions().SafeMode);
    }

    // T39 admin: provider needing admin in a non-admin context -> null-needs-admin; no elevation callback.
    [Fact]
    public void T39_NeedsAdminWithoutElevationReportsNullNeedsAdmin()
    {
        var clock = new FakeClock();
        var admin = new ScriptedProvider("admin-probe", false, true, new ProviderKey("cpu.load", 0));
        admin.Script["cpu.load"] = Seq(42.0);
        int elevationRequests = 0;
        var options = new TelemetryEngineOptions(SafeMode: false, Elevated: false, RequestElevation: () => elevationRequests++);
        using var engine = Build(clock, new ITelemetryProvider[] { admin }, options);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });
        Run(engine, clock, 500);

        var reading = engine.Get("cpu.load", "");
        Assert.Null(reading.Value);
        Assert.Equal(TelemetryStatus.NullNeedsAdmin, reading.Status);
        Assert.Equal(0, elevationRequests);
    }

    // T42 smoothing ema alpha 0.5 over 100, 0, 0 -> 100, 50, 25; history stores smoothed values.
    [Fact]
    public void T42_EmaSmoothingHalvesTowardsNewSamples()
    {
        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-load", false, false, new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = Seq(100.0, 0.0, 0.0);
        var options = new TelemetryEngineOptions(SafeMode: false, Smoothing: TelemetrySmoothing.Ema(0.5));
        using var engine = Build(clock, new ITelemetryProvider[] { provider }, options);
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load", "", 3) });
        Run(engine, clock, 3000);

        var history = engine.GetHistory("cpu.load", "", 3);
        Assert.Equal(3, history.Count);
        Assert.Equal(100.0, Assert.IsType<double>(history[0]), 6);
        Assert.Equal(50.0, Assert.IsType<double>(history[1]), 6);
        Assert.Equal(25.0, Assert.IsType<double>(history[2]), 6);
        Assert.Equal(25.0, Assert.IsType<double>(engine.Get("cpu.load", "").Value), 6);
    }

    // T42 no smoothing: raw samples pass through and history holds them unchanged.
    [Fact]
    public void T42_WithoutSmoothingSamplesPassRaw()
    {
        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-load", false, false, new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = Seq(100.0, 0.0, 0.0);
        using var engine = Build(clock, new ITelemetryProvider[] { provider }, new TelemetryEngineOptions(SafeMode: false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load", "", 3) });
        Run(engine, clock, 3000);

        var history = engine.GetHistory("cpu.load", "", 3);
        Assert.Equal(3, history.Count);
        Assert.Equal(100.0, Assert.IsType<double>(history[0]), 6);
        Assert.Equal(0.0, Assert.IsType<double>(history[1]), 6);
        Assert.Equal(0.0, Assert.IsType<double>(history[2]), 6);
    }

    // T43 dispose with a hung provider returns within 2 s; second dispose is a no-op; queries after dispose are null.
    [Fact]
    public void T43_DisposeReturnsWithinTwoSecondsWithHungProvider()
    {
        var clock = new FakeClock();
        var gate = new ManualResetEventSlim(false);
        var hung = new ScriptedProvider("hung", false, false, new ProviderKey("cpu.load", 0)) { DisposeGate = gate };
        hung.Script["cpu.load"] = Seq(20.0);
        var engine = Build(clock, new ITelemetryProvider[] { hung });
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });
        Run(engine, clock, 250);

        var disposeThread = new Thread(() => engine.Dispose());
        disposeThread.Start();
        bool finished;
        try
        {
            finished = disposeThread.Join(2000);
        }
        finally
        {
            gate.Set();
        }
        Assert.True(finished, "Dispose did not return within 2 s with a hung provider.");
        Assert.True(disposeThread.Join(2000));
        bool counted = SpinWait.SpinUntil(() => hung.DisposeCount == 1, 2000);
        Assert.True(counted, "DisposeCount did not reach 1 within 2 s after gate release.");
        Assert.Equal(1, hung.DisposeCount);

        var second = new Thread(() => engine.Dispose());
        second.Start();
        Assert.True(second.Join(2000));
        Assert.Equal(1, hung.DisposeCount);

        var after = engine.Get("cpu.load", "");
        Assert.Null(after.Value);
    }

    // T44 concurrency: 8 readers x 10000 Gets during 1000 publishes. No exceptions, only published values, < 5 s.
    [Fact]
    public void T44_ConcurrentReadersOnlySeePublishedValues()
    {
        const int publishes = 1000;
        const int readers = 8;
        const int getsPerReader = 10000;

        var clock = new FakeClock();
        var provider = new ScriptedProvider("p-load", false, false, new ProviderKey("cpu.load", 0));
        provider.Script["cpu.load"] = i => (double)i;
        using var engine = Build(clock, new ITelemetryProvider[] { provider }, new TelemetryEngineOptions(SafeMode: false));
        engine.SetDemand(new[] { new TelemetryBinding("cpu.load") });

        var errors = new ConcurrentBag<string>();
        long observedNonNull = 0;
        var threads = Enumerable.Range(0, readers).Select(_ => new Thread(() =>
        {
            try
            {
                for (int g = 0; g < getsPerReader; g++)
                {
                    var reading = engine.Get("cpu.load", "");
                    if (reading.Value is null) continue;
                    Interlocked.Increment(ref observedNonNull);
                    if (reading.Value is not double d || d < 0 || d >= publishes || d != Math.Floor(d))
                    {
                        errors.Add($"unpublished value {reading.Value}");
                    }
                }
            }
            catch (Exception e)
            {
                errors.Add(e.GetType().Name + ": " + e.Message);
            }
        })).ToList();

        var sw = Stopwatch.StartNew();
        foreach (var t in threads) t.Start();
        for (int i = 0; i < publishes; i++)
        {
            engine.Tick();
            clock.Advance(TickMs);
        }
        foreach (var t in threads) t.Join();
        sw.Stop();

        Assert.Empty(errors);
        Assert.True(Interlocked.Read(ref observedNonNull) > 0, "Readers never observed a published value.");
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Concurrency run took {sw.ElapsedMilliseconds} ms.");
    }

    // T45 hardware change: device event removes drive D and adds NIC eth1; lists refresh within one tick; removed drive -> null.
    [Fact]
    public void T45_HardwareChangeRefreshesDrivesAndNicsWithinOneTick()
    {
        var clock = new FakeClock();
        var os = new FakeOs();
        os.Drives.Add("C");
        os.Drives.Add("D");
        os.Nics.Add("eth0");
        var inventory = new InventoryProvider(os);
        var hardware = new FakeHardwareSource();
        var options = new TelemetryEngineOptions(SafeMode: false, HardwareChanges: hardware);
        using var engine = Build(clock, new ITelemetryProvider[] { inventory }, options);
        engine.SetDemand(new[] { new TelemetryBinding("disk.volume.used", "D"), new TelemetryBinding("net.up", "eth1") });
        Run(engine, clock, 250);
        Assert.Equal(75.0, Assert.IsType<double>(engine.Get("disk.volume.used", "D").Value), 6);

        os.Drives.Remove("D");
        os.Nics.Add("eth1");
        hardware.Raise();
        Run(engine, clock, 250);

        Assert.Equal(1, inventory.RefreshCount);
        Assert.Null(engine.Get("disk.volume.used", "D").Value);
        Assert.Equal(1.0, Assert.IsType<double>(engine.Get("net.up", "eth1").Value), 6);
    }

    // T47 fps null vs 0: session running, no target -> fps 0; low1 and frametime null; target "" (never the literal "00").
    [Fact]
    public void T47_FpsSessionWithoutGameIsZeroNotNull()
    {
        var clock = new FakeClock();
        var source = new FakeFpsSource
        {
            Current = new FpsSample(EtwAvailable: true, SessionRunning: true, Mode: null, Target: null, Fps: 0, Low1: null, FrametimeMs: null),
        };
        using var engine = Build(clock, new ITelemetryProvider[] { new FpsProvider(source) });
        engine.SetDemand(FpsKeys.Select(k => new TelemetryBinding(k)).ToArray());
        Run(engine, clock, 250);

        var fps = engine.Get("fps", "");
        Assert.NotNull(fps.Value);
        Assert.Equal(0.0, Assert.IsType<double>(fps.Value), 6);
        Assert.Null(engine.Get("fps.low1", "").Value);
        Assert.Null(engine.Get("fps.frametime", "").Value);
        Assert.Equal(string.Empty, Assert.IsType<string>(engine.Get("fps.target", "").Value));
    }

    // T47 fps null vs 0: ETW unavailable (access denied) -> all five fps keys null with null-needs-admin.
    [Fact]
    public void T47_FpsEtwUnavailableReportsAllNullNeedsAdmin()
    {
        var clock = new FakeClock();
        var source = new FakeFpsSource
        {
            Current = new FpsSample(EtwAvailable: false, SessionRunning: false, Mode: null, Target: null, Fps: null, Low1: null, FrametimeMs: null),
        };
        using var engine = Build(clock, new ITelemetryProvider[] { new FpsProvider(source) });
        engine.SetDemand(FpsKeys.Select(k => new TelemetryBinding(k)).ToArray());
        Run(engine, clock, 250);

        foreach (var k in FpsKeys)
        {
            var reading = engine.Get(k, "");
            Assert.Null(reading.Value);
            Assert.Equal(TelemetryStatus.NullNeedsAdmin, reading.Status);
        }
    }

    // T48 fps safe mode: safeMode=true with a fake ring0 provider present -> five fps keys served; ring0 probe/init stay 0.
    [Fact]
    public void T48_FpsServedInSafeModeWithoutRing0()
    {
        var clock = new FakeClock();
        var ring0 = new ScriptedProvider("ring0", true, false, new ProviderKey("cpu.temp", 0));
        ring0.Script["cpu.temp"] = Seq(70.0);
        var source = new FakeFpsSource
        {
            Current = new FpsSample(EtwAvailable: true, SessionRunning: true, Mode: "D3D", Target: "Game.exe", Fps: 60.0, Low1: 55.0, FrametimeMs: 16.7),
        };
        using var engine = Build(clock, new ITelemetryProvider[] { ring0, new FpsProvider(source) }, new TelemetryEngineOptions(SafeMode: true));
        engine.SetDemand(FpsKeys.Select(k => new TelemetryBinding(k)).ToArray());
        Run(engine, clock, 250);

        Assert.Equal(60.0, Assert.IsType<double>(engine.Get("fps", "").Value), 6);
        Assert.Equal(55.0, Assert.IsType<double>(engine.Get("fps.low1", "").Value), 6);
        Assert.Equal(16.7, Assert.IsType<double>(engine.Get("fps.frametime", "").Value), 6);
        Assert.Equal("D3D", Assert.IsType<string>(engine.Get("fps.mode", "").Value));
        Assert.Equal("Game.exe", Assert.IsType<string>(engine.Get("fps.target", "").Value));
        Assert.Equal(0, ring0.ProbeCount);
        Assert.Equal(0, ring0.InitCount);
    }

    // T50 weather null: fake S07 state no-key -> numeric weather.* keys null; weather.text is "".
    [Fact]
    public void T50_WeatherNoKeyGivesNullNumericAndEmptyText()
    {
        var clock = new FakeClock();
        var source = new FakeWeatherSource { State = WeatherSourceState.NoKey };
        using var engine = Build(clock, new ITelemetryProvider[] { new WeatherProvider(source) });
        engine.SetDemand(WeatherNumeric.Concat(WeatherText).Select(k => new TelemetryBinding(k)).ToArray());
        Run(engine, clock, 500);

        foreach (var k in WeatherNumeric)
        {
            Assert.Null(engine.Get(k, "").Value);
        }
        Assert.Equal(string.Empty, Assert.IsType<string>(engine.Get("weather.text", "").Value));
    }

    // T50 weather null: fake S07 state stale -> last values served unchanged.
    [Fact]
    public void T50_WeatherStaleServesLastValuesUnchanged()
    {
        var clock = new FakeClock();
        var source = new FakeWeatherSource { State = WeatherSourceState.Stale };
        source.Values["weather.temp"] = 21.5;
        source.Values["weather.text"] = "Cloudy";
        using var engine = Build(clock, new ITelemetryProvider[] { new WeatherProvider(source) });
        engine.SetDemand(new[] { new TelemetryBinding("weather.temp"), new TelemetryBinding("weather.text") });
        Run(engine, clock, 500);
        Run(engine, clock, 1000);

        Assert.Equal(21.5, Assert.IsType<double>(engine.Get("weather.temp", "").Value), 6);
        Assert.Equal("Cloudy", Assert.IsType<string>(engine.Get("weather.text", "").Value));
    }

    // T51 weather safe mode: safeMode=true with a fake ring0 provider present -> all 13 weather.* keys served; ring0 probe/init stay 0.
    [Fact]
    public void T51_WeatherServedInSafeModeWithoutRing0()
    {
        var clock = new FakeClock();
        var ring0 = new ScriptedProvider("ring0", true, false, new ProviderKey("cpu.temp", 0));
        ring0.Script["cpu.temp"] = Seq(70.0);
        var source = new FakeWeatherSource { State = WeatherSourceState.Ok };
        foreach (var k in WeatherNumeric) source.Values[k] = 1.0;
        foreach (var k in WeatherText) source.Values[k] = "x";
        using var engine = Build(clock, new ITelemetryProvider[] { ring0, new WeatherProvider(source) }, new TelemetryEngineOptions(SafeMode: true));
        engine.SetDemand(WeatherNumeric.Concat(WeatherText).Select(k => new TelemetryBinding(k)).ToArray());
        Run(engine, clock, 500);

        foreach (var k in WeatherNumeric.Concat(WeatherText))
        {
            Assert.NotNull(engine.Get(k, "").Value);
        }
        Assert.Equal(0, ring0.ProbeCount);
        Assert.Equal(0, ring0.InitCount);
    }
}
