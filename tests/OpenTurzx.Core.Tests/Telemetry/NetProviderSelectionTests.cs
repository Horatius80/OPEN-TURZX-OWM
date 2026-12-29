// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// T11a RED: NetProvider 3rd ctor param Func<string,string?> readSetting (key telemetry.netcard). Spec S35 ticket 1, S08:142.
public sealed class NetProviderSelectionTests
{
    private const int TickMs = 250;

    private sealed class Clock : ITimeSource
    {
        public long MonotonicMs { get; private set; }
        public void Advance(long ms) => MonotonicMs += ms;
        public long DedicatedUsedMb { get; }
    }

    private sealed class NetIf : INetInterface
    {
        private readonly Clock _clock;
        private readonly double _rxPerMs;

        public NetIf(Clock clock, string name, bool up, bool loopback, bool tunnel, double rxPerMs)
        {
            _clock = clock;
            Name = name;
            IsUp = up;
            IsLoopback = loopback;
            IsTunnel = tunnel;
            _rxPerMs = rxPerMs;
        }

        public string Name { get; }
        public bool IsUp { get; }
        public bool IsLoopback { get; }
        public bool IsTunnel { get; }
        public long BytesReceived => (long)(_rxPerMs * _clock.MonotonicMs);
        public long BytesSent => BytesReceived / 2;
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

    private sealed class Ifs : INetInterfaces
    {
        public List<INetInterface> Items { get; } = new();
        public IReadOnlyList<INetInterface> Interfaces => Items;
    }

    // Mutable setting cell captured by the reader lambda.
    private sealed class Cell
    {
        public string? V;
        public int Reads;
    }

    private sealed class Rig
    {
        public Clock Clock = new();
        public Ifs Ifs = new();
        public Cell Cell = new();
        public TelemetryEngine Engine = null!;
        public NetProvider Provider = null!;

        public void Run(long ms)
        {
            for (long t = 0; t < ms; t += TickMs)
            {
                Engine.Tick();
                Clock.Advance(TickMs);
            }
        }

        public double? Down() => (double?)Engine.Get("net.down", "").Value;
        public TelemetryStatus DownStatus() => Engine.Get("net.down", "").Status;
    }

    private static NetProvider Make(Clock clock, Ifs ifs, Func<string, string?> reader)
    {
        return new NetProvider(clock, ifs, reader);
    }

    // Ethernet 1024 B/ms (1000 KB/s), Wi-Fi 2048 B/ms (2000 KB/s).
    private static Rig Build(string? value, Action<Rig>? extra = null)
    {
        var r = new Rig();
        r.Cell.V = value;
        r.Ifs.Items.Add(new NetIf(r.Clock, "Ethernet", true, false, false, 1024));
        r.Ifs.Items.Add(new NetIf(r.Clock, "Wi-Fi", true, false, false, 2048));
        extra?.Invoke(r);
        var provider = Make(r.Clock, r.Ifs, key =>
        {
            Assert.Equal("telemetry.netcard", key);
            r.Cell.Reads++;
            return r.Cell.V;
        });
        r.Provider = provider;
        r.Engine = new TelemetryEngine(r.Clock, new ImmediateScheduler(), new ITelemetryProvider[] { provider });
        r.Engine.SetDemand(new List<TelemetryBinding> { new("net.down", ""), new("net.up", "") });
        return r;
    }

    [Fact]
    public void Ctor_With_ReadSetting_Exists()
    {
        Assert.NotNull(typeof(NetProvider).GetConstructor(new[] { typeof(ITimeSource), typeof(INetInterfaces), typeof(Func<string, string?>) }));
    }

    [Fact]
    public void Selected_Adapter_Only_Down()
    {
        var r = Build("Wi-Fi");
        r.Run(1250);
        Assert.Equal(2000.0, r.Down());
    }

    [Fact]
    public void Selected_Adapter_Only_Up()
    {
        var r = Build("Ethernet");
        r.Run(1250);
        Assert.Equal(500.0, (double?)r.Engine.Get("net.up", "").Value);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("AUTO")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(null)]
    [InlineData("zzz")]
    public void Auto_Blank_Null_Unknown_Sum_Both(string? value)
    {
        var r = Build(value);
        r.Run(1250);
        Assert.Equal(3000.0, r.Down());
    }

    [Fact]
    public void Selection_Is_Case_Insensitive()
    {
        var r = Build("wi-fi");
        r.Run(1250);
        Assert.Equal(2000.0, r.Down());
    }

    [Fact]
    public void Live_Change_Follows_After_One_NotReady_Tick()
    {
        var r = Build("Wi-Fi");
        r.Run(1250);
        Assert.Equal(2000.0, r.Down());

        // First read after a flip is NotReady (fresh rate baseline). The engine serves last-good for
        // max(3*interval, 3000) ms, so NotReady is asserted on the provider directly.
        r.Cell.V = "Ethernet";
        Assert.Same(TelemetryReadSignal.NotReady, r.Provider.Read("net.down", ""));
        r.Run(1000);
        Assert.Equal(1000.0, r.Down());

        r.Cell.V = "auto";
        Assert.Same(TelemetryReadSignal.NotReady, r.Provider.Read("net.down", ""));
        r.Run(1000);
        Assert.Equal(3000.0, r.Down());
        Assert.True(r.Cell.Reads > 1);
    }

    [Fact]
    public void Switch_Back_To_Auto_After_Aggregate_Primed_Is_NotReady_Then_Sum()
    {
        var r = Build("auto");
        r.Run(1250);
        Assert.Equal(3000.0, r.Down());

        r.Cell.V = "Ethernet";
        r.Run(1250);
        Assert.Equal(1000.0, r.Down());

        // Aggregate baseline from the earlier auto phase is stale: must not be gap-averaged.
        r.Cell.V = "auto";
        Assert.Same(TelemetryReadSignal.NotReady, r.Provider.Read("net.down", ""));
        r.Run(1000);
        Assert.Equal(3000.0, r.Down());
    }

    [Fact]
    public void Selected_Adapter_Vanishes_After_Aggregate_Primed_Fallback_Is_NotReady_Then_Sum()
    {
        var r = Build("auto");
        r.Run(1250);
        Assert.Equal(3000.0, r.Down());

        r.Cell.V = "Wi-Fi";
        r.Run(1250);
        Assert.Equal(2000.0, r.Down());

        r.Ifs.Items.RemoveAll(i => i.Name == "Wi-Fi");
        Assert.Same(TelemetryReadSignal.NotReady, r.Provider.Read("net.down", ""));
        r.Run(1000);
        Assert.Equal(1000.0, r.Down());
    }

    [Fact]
    public void Selected_Adapter_Removed_Falls_Back_To_Sum_Without_Negative_Rate()
    {
        var r = Build("Wi-Fi");
        r.Run(1250);
        r.Ifs.Items.RemoveAll(i => i.Name == "Wi-Fi");
        r.Run(1250);
        double? v = r.Down();
        Assert.NotNull(v);
        Assert.True(v >= 0.0);
        Assert.Equal(1000.0, v);
    }

    [Fact]
    public void Selected_Adapter_Down_Falls_Back_To_Remaining_Up()
    {
        var r = Build("Wi-Fi");
        r.Run(1250);
        r.Ifs.Items.RemoveAll(i => i.Name == "Wi-Fi");
        r.Ifs.Items.Add(new NetIf(r.Clock, "Wi-Fi", false, false, false, 2048));
        r.Run(1250);
        double? v = r.Down();
        Assert.NotNull(v);
        Assert.True(v >= 0.0);
        Assert.Equal(1000.0, v);
    }

    [Theory]
    [InlineData("Loopback Pseudo-Interface 1", false)]
    [InlineData("Teredo Tunneling Pseudo-Interface", true)]
    public void Loopback_Or_Tunnel_Selection_Not_Matched_Sum(string name, bool tunnel)
    {
        var r = Build(name, x => x.Ifs.Items.Add(new NetIf(x.Clock, name, true, !tunnel, tunnel, 9216)));
        r.Run(1250);
        Assert.Equal(3000.0, r.Down());
    }

    [Fact]
    public void Renamed_Adapter_Old_Name_Sum()
    {
        var r = Build("Wi-Fi 2");
        r.Run(1250);
        Assert.Equal(3000.0, r.Down());
    }

    [Fact]
    public void Two_Adapters_Same_Name_Summed()
    {
        var r = Build("Dup", x =>
        {
            x.Ifs.Items.Clear();
            x.Ifs.Items.Add(new NetIf(x.Clock, "Dup", true, false, false, 1024));
            x.Ifs.Items.Add(new NetIf(x.Clock, "Dup", true, false, false, 2048));
            x.Ifs.Items.Add(new NetIf(x.Clock, "Other", true, false, false, 4096));
        });
        r.Run(1250);
        Assert.Equal(3000.0, r.Down());
    }

    [Fact]
    public void Named_Sub_Ignores_Setting()
    {
        var r = Build("Wi-Fi");
        r.Engine.SetDemand(new List<TelemetryBinding> { new("net.down", "Ethernet") });
        r.Run(1250);
        Assert.Equal(1000.0, (double?)r.Engine.Get("net.down", "Ethernet").Value);
    }

    [Fact]
    public void Counter_Reset_Yields_Zero_Not_Negative()
    {
        var r = Build("Wi-Fi");
        r.Run(1250);
        r.Ifs.Items.Clear();
        r.Ifs.Items.Add(new NetIf(r.Clock, "Wi-Fi", true, false, false, 0));
        r.Run(1250);
        double? v = r.Down();
        Assert.NotNull(v);
        Assert.True(v >= 0.0);
    }

    [Fact]
    public void TwoArg_Ctor_Unchanged_Sum()
    {
        var clock = new Clock();
        var ifs = new Ifs();
        ifs.Items.Add(new NetIf(clock, "Ethernet", true, false, false, 1024));
        ifs.Items.Add(new NetIf(clock, "Wi-Fi", true, false, false, 2048));
        var engine = new TelemetryEngine(clock, new ImmediateScheduler(), new ITelemetryProvider[] { new NetProvider(clock, ifs) });
        engine.SetDemand(new List<TelemetryBinding> { new("net.down", "") });
        for (long t = 0; t < 1250; t += TickMs) { engine.Tick(); clock.Advance(TickMs); }
        Assert.Equal(3000.0, (double?)engine.Get("net.down", "").Value);
    }
}
