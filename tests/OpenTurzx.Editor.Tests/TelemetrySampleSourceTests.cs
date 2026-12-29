// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A24 (E29) S11 4.1 fake generator, freeze, manual override, Real source. RED in E4a.
public sealed class TelemetrySampleSourceTests
{
    [Fact]
    public void A24_FakeGenerator_SameKeyAndTime_GivesSameValue()
    {
        var first = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        var second = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        DateTimeOffset t = PreviewTestKit.T0;

        double? v1 = first.Sample("cpu.load", t);
        double? v2 = first.Sample("cpu.load", t);
        double? v3 = second.Sample("cpu.load", t);

        Assert.NotNull(v1);
        Assert.Equal(v1, v2);
        Assert.Equal(v1, v3);
    }

    [Fact]
    public void A24_FakeGenerator_DifferentKeysAtSameTime_DifferByPhase()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        DateTimeOffset t = PreviewTestKit.T0;

        double? cpu = source.Sample("cpu.load", t);
        double? fan = source.Sample("fan.cpu", t);

        Assert.NotNull(cpu);
        Assert.NotNull(fan);
        Assert.NotEqual(cpu, fan);
    }

    [Fact]
    public void A24_Freeze_HoldsValueWhenTimeAdvances()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };
        double? before = source.GetValue("disk.activity");
        Assert.NotNull(before);

        source.Freeze(true);
        Assert.True(source.IsFrozen);
        source.T = PreviewTestKit.T0.AddSeconds(3);

        Assert.Equal(before, source.GetValue("disk.activity"));

        source.Freeze(false);
        Assert.False(source.IsFrozen);
        Assert.NotEqual(before, source.GetValue("disk.activity"));
    }

    [Fact]
    public void A24_ManualOverride_AppliesToGetValue()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };

        source.SetOverride("cpu.load", 42.5);

        Assert.Equal(1, source.OverrideCount);
        Assert.Equal(42.5, source.GetValue("cpu.load"));

        source.ClearOverride("cpu.load");
        Assert.Equal(0, source.OverrideCount);
        Assert.NotNull(source.GetValue("cpu.load"));
        Assert.NotEqual(42.5, source.GetValue("cpu.load"));
    }

    [Fact]
    public void A24_RealSource_ShowsProviderValue()
    {
        var source = new TelemetrySampleSource(
            TelemetrySourceMode.Real,
            key => key == "cpu.load" ? 37.0 : null);

        Assert.True(source.HasRealProvider);
        Assert.Equal(TelemetrySourceMode.Real, source.Mode);
        Assert.Equal(37.0, source.GetValue("cpu.load"));
        Assert.Null(source.GetValue("unknown.key"));
    }

    [Theory]
    [InlineData("CPUTEMP", 88)]
    [InlineData("cpu.temp", 88)]
    [InlineData("GPUTEMP", 88)]
    [InlineData("HDDTEMP|3", 88)]
    [InlineData("CPUFAN", 1888)]
    [InlineData("GPUFAN", 1888)]
    [InlineData("CASEFAN1", 1888)]
    [InlineData("CASEFAN2", 1888)]
    [InlineData("RAM", 8888)]
    [InlineData("GPURAM", 8888)]
    [InlineData("GPUCLOCK", 8888)]
    [InlineData("UPSPEED", 888)]
    [InlineData("DOWNDSPEED", 888)]
    [InlineData("FPS", 800)]
    [InlineData("CPULOAD", 88)]
    [InlineData("GPULOAD", 88)]
    [InlineData("CPUCLOCK", 4800)]
    [InlineData("CPUPWR", 200)]
    [InlineData("GPUPWR", 200)]
    [InlineData("CPUVOLTAGE", 1.8)]
    [InlineData("GPUVOLTAGE", 1.8)]
    [InlineData("Volume", 100)]
    public void T419_Fake_FixedOriginalValues(string key, double expected)
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        Assert.Equal(expected, source.GetValue(key));
        source.T = PreviewTestKit.T0.AddSeconds(7);
        Assert.Equal(expected, source.GetValue(key));
    }

    [Theory]
    [InlineData(true, "JZ2Level")]
    [InlineData(false, "NE2Level")]
    public void T368_Fake_WeatherText_WindNameSource_HonoredElseCode(bool withSource, string expected)
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        if (withSource) source.WindNameSource = c => c == "NE" ? "JZ" : c;
        Assert.Contains(expected, source.GetText("weather.text"));
    }

    [Fact]
    public void T419_Fake_FixedTexts_AndOverrides()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);
        Assert.Equal("I9 10900K", source.GetText("CPUMODEL"));
        Assert.Equal("RTX3080TI", source.GetText("gpu.model"));
        Assert.Contains("Sunny", source.GetText("weather.text"));
        Assert.Contains("20", source.GetText("weather.text"));
        Assert.Equal("2020-12-31", source.GetText("clock.date"));
        Assert.Equal("12:00:00", source.GetText("clock.time"));
        Assert.Equal("Sat", source.GetText("clock.day"));
        source.SetOverride("CPUTEMP", 70);
        Assert.Equal(70, source.GetValue("CPUTEMP"));
        source.ClearOverride("CPUTEMP");
        Assert.Equal(88, source.GetValue("CPUTEMP"));
        source.SetTextOverride("cpu.model", "X");
        Assert.Equal("X", source.GetText("cpu.model"));
        source.ClearTextOverride("cpu.model");
        Assert.Equal("I9 10900K", source.GetText("cpu.model"));
        source.T = PreviewTestKit.T0;
        Assert.Equal("2026-11-15", source.GetText("clock.date"));
    }

    [Fact]
    public void GetHistory_Fake_Returns_512_Samples_Newest_Last()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };

        IReadOnlyList<double> h = source.GetHistory("net.up");

        Assert.Equal(512, h.Count);
        Assert.Equal(source.Sample("net.up", PreviewTestKit.T0) ?? 0, h[^1]);
        Assert.Equal(source.Sample("net.up", PreviewTestKit.T0.AddSeconds(-1)) ?? 0, h[^2]);
    }

    [Fact]
    public void GetHistory_Fake_Last48_Match_Binding_History_Window()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };
        IReadOnlyList<double> h = source.GetHistory("net.down");

        Assert.True(h.Count >= 48);
        for (int i = 0; i < 48; i++)
        {
            double expected = source.Sample("net.down", PreviewTestKit.T0.AddSeconds(-(47 - i))) ?? 0;
            Assert.Equal(expected, h[h.Count - 48 + i]);
        }
    }

    [Fact]
    public void GetHistory_Frozen_Is_Stable()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };
        source.Freeze(true);
        IReadOnlyList<double> before = source.GetHistory("net.up").ToArray();
        source.T = PreviewTestKit.T0.AddSeconds(100);

        Assert.Equal(before, source.GetHistory("net.up"));
    }

    [Fact]
    public void HistoryOverride_Returns_Exact_List_And_Copies_Input()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };
        var input = new double[] { 1, 2, 3 };

        source.SetHistoryOverride("UPSPEED", input);
        input[0] = 99;

        Assert.Equal(new double[] { 1, 2, 3 }, source.GetHistory("UPSPEED"));
        Assert.Equal(0, source.OverrideCount);
        Assert.Equal(512, source.GetHistory("DOWNDSPEED").Count);
    }

    [Fact]
    public void HistoryOverride_Wins_In_Real_Mode_And_When_Frozen_And_Clear_Restores_Default()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };
        source.SetHistoryOverride("UPSPEED", new double[] { 7, 8 });
        source.Freeze(true);
        source.T = PreviewTestKit.T0.AddSeconds(100);
        Assert.Equal(new double[] { 7, 8 }, source.GetHistory("UPSPEED"));

        source.Freeze(false);
        source.SetMode(TelemetrySourceMode.Real);
        Assert.Equal(new double[] { 7, 8 }, source.GetHistory("UPSPEED"));
        source.ClearHistoryOverride("UPSPEED");
        Assert.Empty(source.GetHistory("UPSPEED"));

        source.SetMode(TelemetrySourceMode.Fake);
        Assert.Equal(512, source.GetHistory("UPSPEED").Count);
        source.ClearHistoryOverride("never-set");
    }

    [Fact]
    public void HistoryOverride_Null_Arguments_Throw_And_Empty_Is_Allowed()
    {
        var source = new TelemetrySampleSource(TelemetrySourceMode.Fake);

        Assert.Throws<ArgumentNullException>(() => source.SetHistoryOverride(null!, new double[] { 1 }));
        Assert.Throws<ArgumentNullException>(() => source.SetHistoryOverride("UPSPEED", null!));
        source.SetHistoryOverride("UPSPEED", Array.Empty<double>());
        Assert.Empty(source.GetHistory("UPSPEED"));
    }
}
