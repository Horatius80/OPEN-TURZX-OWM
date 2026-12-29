// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T733: MainWindowHost.Compose wires known devices + SettingsStore.ForgetDevice into the device source.
[Collection("Views")]
public sealed class DeviceForgetWiringTests : IDisposable
{
    private const string LiveId = "Serial:1D6B:A068@COM7";
    private const string GoneId = "Serial:GONE";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "t733-" + Guid.NewGuid().ToString("N"));
    private readonly string _settingsDir;
    private readonly string _libraryRoot;
    private readonly ScriptedPort _port = new();
    private readonly ManualScheduler _scheduler = new();
    private readonly FixedClock _clock = new();

    public DeviceForgetWiringTests()
    {
        _settingsDir = Directory.CreateDirectory(Path.Combine(_root, "settings")).FullName;
        _libraryRoot = Directory.CreateDirectory(Path.Combine(_root, "library")).FullName;
        Directory.CreateDirectory(Path.Combine(_libraryRoot, "t1"));
        File.WriteAllText(Path.Combine(_libraryRoot, "t1", "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},\"background\":\"#102030\",\"elements\":[]}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string DevicesPath => Path.Combine(_settingsDir, "devices.json");

    [Fact]
    public void Forget_absent_known_device_removes_it_from_devices_json_and_keeps_the_others()
    {
        using ComposedDevices pipeline = ConnectLive();
        IDeviceSource source = Source(pipeline);

        Assert.True(source.Forget(GoneId));

        string json = File.ReadAllText(DevicesPath);
        Assert.DoesNotContain(GoneId, json);
        Assert.Contains(LiveId, json);
    }

    [Fact]
    public void Forget_attached_device_returns_false_and_changes_nothing()
    {
        using ComposedDevices pipeline = ConnectLive();
        IDeviceSource source = Source(pipeline);
        int changed = 0;
        source.Changed += (_, _) => changed++;
        byte[] before = File.ReadAllBytes(DevicesPath);

        Assert.False(source.Forget(LiveId));

        Assert.Equal(before, File.ReadAllBytes(DevicesPath));
        Assert.Equal(0, changed);
    }

    [Fact]
    public void Known_absent_device_is_listed_as_disconnected_until_forgotten()
    {
        using ComposedDevices pipeline = ConnectLive();
        IDeviceSource source = Source(pipeline);

        Assert.Equal(2, source.Devices.Count);
        Assert.Equal(DeviceConnectionState.Connected, source.Devices.Single(d => d.Id == LiveId).State);
        DeviceInfo gone = source.Devices.Single(d => d.Id == GoneId);
        Assert.Equal(DeviceConnectionState.Disconnected, gone.State);
        Assert.Equal("Old panel", gone.Name);

        source.Forget(GoneId);

        Assert.Equal(LiveId, Assert.Single(source.Devices).Id);
    }

    [Theory]
    [InlineData("Serial:NEVER")]
    [InlineData("")]
    public void Forget_unknown_or_empty_id_returns_false_and_leaves_devices_json_unchanged(string id)
    {
        using ComposedDevices pipeline = ConnectLive();
        IDeviceSource source = Source(pipeline);
        byte[] before = File.ReadAllBytes(DevicesPath);

        Assert.False(source.Forget(id));

        Assert.Equal(before, File.ReadAllBytes(DevicesPath));
    }

    private IDeviceSource Source(ComposedDevices pipeline)
    {
        MainWindowHost host = MainWindowHost.Compose(_settingsDir, "en", noActivate: true, autostart: null, pipeline, useRealLibrary: false);
        System.Reflection.FieldInfo field = typeof(MainWindowHost).GetField("_deviceSource",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        return Assert.IsType<RuntimeDeviceSource>(field.GetValue(host));
    }

    // Live pipeline for LiveId plus one known-but-absent record in devices.json.
    private ComposedDevices ConnectLive()
    {
        File.WriteAllText(DevicesPath,
            "{\"devices\":[{\"id\":\"" + LiveId + "\",\"activeThemeId\":\"t1\",\"rotation\":0,\"sleepMode\":false},"
            + "{\"id\":\"" + GoneId + "\",\"name\":\"Old panel\",\"rotation\":0}]}");
        ComposedDevices pipeline = DeviceRuntimeComposer.Compose(new ComposeOptions
        {
            ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
            UsbEnumerator = new NoUsb(),
            SerialEnumerator = new FixedSerial(new SerialPortEntry("COM7", @"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2")),
            HidEnumerator = new NoHid(),
            SerialPortFactory = _ => _port,
            SettingsDir = _settingsDir,
            LibraryRoot = _libraryRoot,
            Scheduler = _scheduler,
            Clock = _clock,
            GpuVendorDevices = ComposeTestSeams.Gpu(),
        });
        pipeline.Runtime.StartDiscovery();
        for (int i = 0; i < 3; i++) { _clock.MonotonicMs += 1000; _scheduler.Tick(); }
        Assert.Contains(_port.Writes, w => w.Length > 0 && w[0] == 0x01);
        return pipeline;
    }

    private sealed class ScriptedPort : ISerialPort
    {
        private readonly Queue<byte[]> _replies = new();

        public List<byte[]> Writes { get; } = new();

        public bool Open(SerialPortSettings settings) => true;

        public void Close() { }

        public bool Write(byte[] data, int timeoutMs)
        {
            Writes.Add((byte[])data.Clone());
            if (data.Length > 0 && data[0] == 0x01) _replies.Enqueue(Encoding.UTF8.GetBytes("x chs_5inch.dev1 rom1.92"));
            return true;
        }

        public byte[] Read(int length, int timeoutMs) => _replies.Count > 0 ? _replies.Dequeue() : Array.Empty<byte>();
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new Handle(() => _ticks.Remove(tick));
        }

        public void Tick()
        {
            foreach (Action t in _ticks.ToArray()) t();
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _off;
            public Handle(Action off) => _off = off;
            public void Dispose() => _off();
        }
    }

    private sealed class FixedClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class NoUsb : IUsbDeviceEnumerator
    {
        public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>();
    }

    private sealed class NoHid : IHidEnumerator
    {
        public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>();
    }

    private sealed class FixedSerial : ISerialPortEnumerator
    {
        private readonly SerialPortEntry[] _items;
        public FixedSerial(params SerialPortEntry[] items) => _items = items;
        public IEnumerable<SerialPortEntry> Enumerate() => _items;
    }
}
