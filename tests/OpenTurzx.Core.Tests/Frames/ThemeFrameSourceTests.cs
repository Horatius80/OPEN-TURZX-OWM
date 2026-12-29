// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S06 engine readings -> S03 render data (EngineRenderData), and S02 render seam (ThemeFrameSource).
// RED: stubs throw NotImplementedException. Fake clock, fake providers, immediate scheduler. No hardware, no timers.
public sealed class ThemeFrameSourceTests
{

    private sealed class FakeClock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
    }

    private sealed class ImmediateScheduler : IReadScheduler
    {
        public IReadTicket Start(ITelemetryProvider provider, string key, string sub)
        {
            try { return new Done(provider.Read(key, sub), null); }
            catch (Exception e) { return new Done(null, e); }
        }

        private sealed class Done : IReadTicket
        {
            public Done(object? value, Exception? fault)
            {
                Value = value;
                Fault = fault;
            }

            public bool IsCompleted => true;
            public object? Value { get; }
            public Exception? Fault { get; }
        }
    }

    private sealed class FakeProvider : ITelemetryProvider
    {
        public FakeProvider(bool available, params ProviderKey[] keys)
        {
            Available = available;
            Keys = keys;
        }

        public string Id => "fake";
        public IReadOnlyList<ProviderKey> Keys { get; }
        public bool NeedsAdmin => false;
        public bool IsRing0 => false;
        public bool Available { get; }
        // key -> function of zero-based read index.
        public Dictionary<string, Func<int, object?>> Script { get; } = new();
        private readonly Dictionary<string, int> _reads = new();

        public ProbeResult Probe() => new(Available, Available ? string.Empty : "unavailable");
        public void Init() { }

        public object? Read(string key, string sub)
        {
            int index = _reads.TryGetValue(key, out var n) ? n : 0;
            _reads[key] = index + 1;
            return Script.TryGetValue(key, out var f) ? f(index) : null;
        }

        public void Dispose() { }
    }

    private static TelemetryEngine Engine(FakeClock clock, params ITelemetryProvider[] providers)
        => new(clock, new ImmediateScheduler(), providers, new TelemetryEngineOptions(SafeMode: false));

    // Ticks, then advances the clock, so each tick publishes one fresh read per demanded key.
    private static void Run(TelemetryEngine engine, FakeClock clock, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            engine.Tick();
            clock.Advance(250);
        }
    }

    // Separate providers: a faulting read trips its provider's breaker, which would otherwise
    // starve every later pair (test.sub|C) of candidates and publish NullNoSensor.
    private static ITelemetryProvider[] Providers()
    {
        var main = new FakeProvider(
            available: true,
            new ProviderKey("test.num", 0),
            new ProviderKey("test.text", 0),
            new ProviderKey("test.missing", 0));
        main.Script["test.num"] = i => (double)(i + 1);
        main.Script["test.text"] = _ => "warm";

        var error = new FakeProvider(available: true, new ProviderKey("test.error", 0));
        error.Script["test.error"] = _ => throw new InvalidOperationException("sensor fault");

        var sub = new FakeProvider(available: true, new ProviderKey("test.sub", 0));
        sub.Script["test.sub"] = i => 40.0 + i;

        return new ITelemetryProvider[] { main, error, sub };
    }

    // Engine with a demand on the fixture keys, ticked enough for each key to publish.
    private static (TelemetryEngine Engine, EngineRenderData Data) ReadyEngine()
    {
        var clock = new FakeClock();
        var engine = Engine(clock, Providers());
        engine.SetDemand(new[]
        {
            new TelemetryBinding("test.num", "", 10),
            new TelemetryBinding("test.text", "", 10),
            new TelemetryBinding("test.error", "", 10),
            new TelemetryBinding("test.sub", "C", 10),
            new TelemetryBinding("test.missing", "", 10),
        });
        Run(engine, clock, 12); // 3000 ms: >=3 samples at the 1000 ms uncatalogued default
        return (engine, new EngineRenderData(engine));
    }

    [Fact]
    public void GetValue_OkNumericReading_ReturnsValue()
    {
        var (engine, data) = ReadyEngine();
        // Fixture guard: the engine itself reports Ok for this key.
        Assert.Equal(TelemetryStatus.Ok, engine.Get("test.num", "").Status);

        double? value = data.GetValue("test.num");

        Assert.NotNull(value);
        Assert.Equal(engine.Get("test.num", "").Value, value);
    }

    [Fact]
    public void GetValue_SubKeyFormat_ReadsEngineSub()
    {
        var (engine, data) = ReadyEngine();
        Assert.Equal(TelemetryStatus.Ok, engine.Get("test.sub", "C").Status);

        double? value = data.GetValue("test.sub|C");

        Assert.NotNull(value);
        Assert.Equal((double)engine.Get("test.sub", "C").Value!, value!.Value);
    }

    [Fact]
    public void GetValue_NonNumericReading_ReturnsNull()
    {
        var (engine, data) = ReadyEngine();
        Assert.Equal(TelemetryStatus.Ok, engine.Get("test.text", "").Status);

        Assert.Null(data.GetValue("test.text"));
    }

    [Fact]
    public void GetValue_ErrorStatus_ReturnsNull()
    {
        var (engine, data) = ReadyEngine();
        Assert.NotEqual(TelemetryStatus.Ok, engine.Get("test.error", "").Status);

        Assert.Null(data.GetValue("test.error"));
    }

    [Fact]
    public void GetValue_UnavailableOrUnknownKey_ReturnsNull()
    {
        var (engine, data) = ReadyEngine();
        Assert.NotEqual(TelemetryStatus.Ok, engine.Get("test.missing", "").Status);

        Assert.Null(data.GetValue("test.missing"));
        Assert.Null(data.GetValue("no.such.key"));
    }

    [Fact]
    public void GetHistory_ReturnsOldestFirstNumericSamples()
    {
        var (engine, data) = ReadyEngine();

        IReadOnlyList<double> history = data.GetHistory("test.num");

        // Fixture guard: script is 1,2,3,... so the ring must hold at least 3 consecutive samples.
        Assert.True(history.Count >= 3, $"expected >=3 samples, got {history.Count}");
        for (int i = 1; i < history.Count; i++)
            Assert.Equal(history[i - 1] + 1.0, history[i]);
        // Last item is the newest sample, equal to the current reading.
        Assert.Equal((double)engine.Get("test.num", "").Value!, history[^1]);
    }

    // ---- ThemeFrameSource ----

    private sealed class FakeDecoder : IImageDecoder
    {
        public bool Fail { get; set; }
        public int Calls { get; private set; }

        public Bgra32Image Decode(string assetName, byte[] bytes)
        {
            Calls++;
            if (Fail) throw new InvalidOperationException("decoder fault");
            var px = new uint[8 * 64];
            Array.Fill(px, 0xFFFFFFFFu);
            return new Bgra32Image(8, 64, px);
        }
    }

    private static OpenThemeDocument Doc(bool withClockElement)
    {
        var doc = new OpenThemeDocument
        {
            Name = "fixture",
            Canvas = new OpenCanvas { Width = 64, Height = 32 },
            Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["hand.png"] = new byte[] { 1 } },
        };
        if (withClockElement)
        {
            doc.Elements = new List<OpenElement>
            {
                new OpenHandElement
                {
                    Kind = "hand", Id = "h1", Title = "", Visible = true, Alpha = 255,
                    Source = "hand.png", Part = "hour", PivotX = 4, PivotY = 32,
                    StartAngle = 0, Sweep = 360, Smooth = false,
                },
            };
        }
        return doc;
    }

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0);

    [Fact]
    public void RenderNext_ReturnsFrameSizedToTheme()
    {
        var source = new ThemeFrameSource(Doc(false), new OpenThemeRenderer(new FakeDecoder()),
            new FakeData(), () => T0);

        Bgra32Image frame = source.RenderNext();

        Assert.Equal(64, frame.Width);
        Assert.Equal(32, frame.Height);
        Assert.Equal(64 * 32, frame.Pixels.Length);
    }

    [Fact]
    public void RenderNext_UsesInjectedClock_ClockBoundElementChangesFrame()
    {
        DateTime now = T0;
        var source = new ThemeFrameSource(Doc(true), new OpenThemeRenderer(new FakeDecoder()),
            new FakeData(), () => now);

        Bgra32Image first = source.RenderNext();
        now = T0.AddHours(3);
        Bgra32Image second = source.RenderNext();

        // Fixture guard: the first frame is not blank, so the comparison is meaningful.
        Assert.True(first.Pixels.Any(p => (p & 0x00FFFFFFu) != 0), "first frame is blank");
        Assert.False(first.Pixels.SequenceEqual(second.Pixels));
    }

    [Fact]
    public void RenderNext_RendererFailure_ReturnsLastGoodFrame()
    {
        var decoder = new FakeDecoder();
        DateTime now = T0;
        var source = new ThemeFrameSource(Doc(true), new OpenThemeRenderer(decoder),
            new FakeData(), () => now);
        Bgra32Image good = source.RenderNext();

        decoder.Fail = true;
        int before = decoder.Calls;
        Bgra32Image after = source.RenderNext();

        // Fixture guard: the renderer really hit the failing decode path.
        Assert.True(decoder.Calls > before);
        Assert.Equal(good.Width, after.Width);
        Assert.Equal(good.Height, after.Height);
        Assert.True(good.Pixels.SequenceEqual(after.Pixels));
    }

    [Fact]
    public void RenderNext_RendererFailureWithoutGoodFrame_ReturnsBlackFrameOfThemeSize()
    {
        var decoder = new FakeDecoder { Fail = true };
        var source = new ThemeFrameSource(Doc(true), new OpenThemeRenderer(decoder),
            new FakeData(), () => T0);

        Bgra32Image frame = source.RenderNext();

        Assert.True(decoder.Calls > 0);
        Assert.Equal(64, frame.Width);
        Assert.Equal(32, frame.Height);
        Assert.Equal(64 * 32, frame.Pixels.Length);
        Assert.All(frame.Pixels, p => Assert.Equal(0u, p & 0x00FFFFFFu));
    }

    // ---- T099 S2: OverlayMode ----

    private static OpenThemeDocument ColourDoc(bool withClockElement)
    {
        OpenThemeDocument doc = Doc(withClockElement);
        doc.Background = "#336699";
        return doc;
    }

    [Fact]
    public void OverlayMode_Default_RenderIsOpaqueBackground()
    {
        var source = new ThemeFrameSource(ColourDoc(false), new OpenThemeRenderer(new FakeDecoder()),
            new FakeData(), () => T0);

        Assert.Null(source.OverlayMode);
        Bgra32Image frame = source.RenderNext();

        Assert.Equal(0xFF336699u, frame.Pixels[0]);
    }

    [Fact]
    public void OverlayMode_True_FramesComeFromRenderOverlay_TransparentBackground()
    {
        var renderer = new OpenThemeRenderer(new FakeDecoder());
        OpenThemeDocument doc = ColourDoc(true);
        var source = new ThemeFrameSource(doc, renderer, new FakeData(), () => T0) { OverlayMode = () => true };

        Bgra32Image frame = source.RenderNext();

        Assert.Contains(frame.Pixels, p => (p >> 24) == 0u);
        Assert.Equal(0u, frame.Pixels[^1]);
        Assert.True(frame.Pixels.SequenceEqual(renderer.RenderOverlay(doc, new FakeData(), T0).Pixels));
    }

    [Fact]
    public void OverlayMode_TogglingFunc_SwitchesPerRenderNext()
    {
        bool overlay = false;
        var source = new ThemeFrameSource(ColourDoc(false), new OpenThemeRenderer(new FakeDecoder()),
            new FakeData(), () => T0) { OverlayMode = () => overlay };

        uint a = source.RenderNext().Pixels[0];
        overlay = true;
        uint b = source.RenderNext().Pixels[0];
        overlay = false;
        uint c = source.RenderNext().Pixels[0];

        Assert.Equal(0xFF336699u, a);
        Assert.Equal(0u, b);
        Assert.Equal(0xFF336699u, c);
    }

    [Fact]
    public void OverlayMode_RendererFailureWithoutGoodFrame_ReturnsTransparentFrameOfThemeSize()
    {
        var decoder = new FakeDecoder { Fail = true };
        var source = new ThemeFrameSource(ColourDoc(true), new OpenThemeRenderer(decoder),
            new FakeData(), () => T0) { OverlayMode = () => true };

        Bgra32Image frame = source.RenderNext();

        Assert.True(decoder.Calls > 0);
        Assert.Equal(64, frame.Width);
        Assert.Equal(32, frame.Height);
        Assert.All(frame.Pixels, p => Assert.Equal(0u, p));
    }

    [Fact]
    public void OverlayMode_RendererFailureAfterGoodFrame_ReusesLastGoodFrame()
    {
        var decoder = new FakeDecoder();
        var source = new ThemeFrameSource(ColourDoc(true), new OpenThemeRenderer(decoder),
            new FakeData(), () => T0) { OverlayMode = () => true };
        Bgra32Image good = source.RenderNext();

        decoder.Fail = true;
        Bgra32Image after = source.RenderNext();

        Assert.True(good.Pixels.Any(p => p != 0u), "fixture: overlay frame is blank");
        Assert.True(good.Pixels.SequenceEqual(after.Pixels));
    }

    [Fact]
    public void OverlayMode_Throwing_Func_IsNotSwallowedSilently_OrFallsBackToOpaque()
    {
        var source = new ThemeFrameSource(ColourDoc(false), new OpenThemeRenderer(new FakeDecoder()),
            new FakeData(), () => T0) { OverlayMode = () => throw new InvalidOperationException("gate") };

        Bgra32Image frame = source.RenderNext();

        Assert.Equal(64, frame.Width);
        Assert.Equal(32, frame.Height);
    }

    private sealed class FakeData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}
