// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.ViewModels;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S30 app wiring (RED): 2 fake GPUs (#0 integrated Intel, #1 PCIe NVIDIA). Automatic = PCIe first; a stored
// "GPU #N: <model>" selects card N for ALL gpu.* reads through the engine. Stale/unknown value -> Automatic.
// Seams ComposeOptions.GpuAdapters and ComposeOptions.GpuSettingRead are set directly (object initializer).
// The Info/SysInfo view models are built directly over the composed engine (no window).
// Headless: no window, no input APIs, no screen capture.
public sealed class S30AppWiringTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ot-s30wire-" + Guid.NewGuid().ToString("N"));
    private readonly FixedClock _clock = new();
    private readonly ManualScheduler _scheduler = new();
    private string? _stored;

    public S30AppWiringTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "settings"));
        Directory.CreateDirectory(Path.Combine(_root, "library"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // (a) Automatic (null and "auto") -> PCIe NVIDIA #1 values for temp, fan, load, model.
    [Fact]
    public void S30_SettingNull_AutomaticReadsPcieCard()
    {
        _stored = null;
        using ComposedDevices pipeline = Compose();
        AssertCardValues(pipeline, NvidiaExpected);

        _stored = "auto";
        AssertCardValues(pipeline, NvidiaExpected);
    }

    // (b) Stored "GPU #0: <model as formatter outputs>" -> integrated Intel #0 values.
    [Fact]
    public void S30_SettingSelectsCard0_ReadsIntelValues()
    {
        _stored = "GPU #0: " + ComposeTestSeams.IntelModel;
        using ComposedDevices pipeline = Compose();
        AssertCardValues(pipeline, IntelExpected);
    }

    // (c) Stale "GPU #3: x" (no such card) -> Automatic PCIe #1.
    [Fact]
    public void S30_StaleSetting_FallsBackToAutomaticPcieCard()
    {
        _stored = "GPU #3: x";
        using ComposedDevices pipeline = Compose();
        AssertCardValues(pipeline, NvidiaExpected);
    }

    // (d) Runtime change: next reads follow the new stored value without recomposing.
    [Fact]
    public void S30_SettingChangedAtRuntime_NextReadFollows()
    {
        _stored = null;
        using ComposedDevices pipeline = Compose();
        AssertCardValues(pipeline, NvidiaExpected);

        _clock.MonotonicMs += 61_000; // engine re-reads only when the interval is due; the model name is read every 60 s
        _stored = "GPU #0: " + ComposeTestSeams.IntelModel;
        AssertCardValues(pipeline, IntelExpected);

        _clock.MonotonicMs += 61_000;
        _stored = null;
        AssertCardValues(pipeline, NvidiaExpected);
    }

    // S30 RED: the background GPU-selection reader is telemetry. It must never move, delete or rewrite user files.
    [Fact]
    public void S30_SettingsReader_CorruptSettings_NeverTouchesUserFiles()
    {
        string dir = Path.Combine(_root, "reader-settings");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        string bad = path + ".bad";

        File.WriteAllText(path, "{\"telemetry\":{\"sensor\":{\"gpu\":\"GPU #0: X\"}}}");
        Func<string?> read = AppGpuSelection.SettingsReader(dir);
        Assert.Equal("GPU #0: X", read());

        const string corrupt = "{\"telemetry\": {not json";
        File.WriteAllText(path, corrupt);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("GPU #0: X", read());
        Assert.True(File.Exists(path), "settings.json was moved away by the background reader");
        Assert.False(File.Exists(bad), "settings.json.bad was created by the background reader");
        Assert.Equal(corrupt, File.ReadAllText(path));

        File.WriteAllText(path, "{\"telemetry\":{\"sensor\":{\"gpu\":\"GPU #1: Y\"}}}");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
        Assert.Equal("GPU #1: Y", read());
    }

    // S30 RED: settings.json locked (FileShare.None) while it changes to "GPU #1: ...". While locked the reader
    // keeps the last good value; once the lock is released (no new write) it must re-read the changed file.
    [Fact]
    public void S30_SettingsReader_LockedDuringChange_RereadsAfterRelease()
    {
        string dir = Path.Combine(_root, "reader-lock");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{\"telemetry\":{\"sensor\":{\"gpu\":\"GPU #0: X\"}}}");
        Func<string?> read = AppGpuSelection.SettingsReader(dir);
        Assert.Equal("GPU #0: X", read());

        byte[] changed = Encoding.UTF8.GetBytes("{\"telemetry\":{\"sensor\":{\"gpu\":\"GPU #1: Yy\"}}}");
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            locked.SetLength(0);
            locked.Write(changed, 0, changed.Length);
            locked.Flush();
            Assert.Equal("GPU #0: X", read());
        }

        Assert.Equal("GPU #1: Yy", read());
    }

    // S30 RED: a deleted settings.json means no stored selection -> Automatic (null), not the last value.
    [Fact]
    public void S30_SettingsReader_FileDeleted_ReturnsNullAutomatic()
    {
        string dir = Path.Combine(_root, "reader-missing");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{\"telemetry\":{\"sensor\":{\"gpu\":\"GPU #0: X\"}}}");
        Func<string?> read = AppGpuSelection.SettingsReader(dir);
        Assert.Equal("GPU #0: X", read());

        File.Delete(path);
        Assert.Null(read());
    }

    // T1608: one running composed engine. The choice is saved through the real SettingsStore (settings.json on disk) and
    // read back by the production SettingsReader. Each switch advances the fake clock by 61 s (60 s refresh tier of
    // gpu.model / gpu.model.full). The engine is never recomposed.
    [Fact]
    public void S30_GpuSwitchSavedThroughStore_TakesEffectWithoutRecompose()
    {
        string settingsDir = Path.Combine(_root, "settings");
        using ComposedDevices pipeline = Compose(() => AppGpuSelection.SettingsReader(settingsDir)());
        TelemetryEngine engine = pipeline.Engine!;
        AssertAllGpuKeys(engine, NvidiaExpected);

        SaveGpuSelection(settingsDir, "GPU #0: " + ComposeTestSeams.IntelModel);
        _clock.MonotonicMs += 61_000;
        AssertAllGpuKeys(engine, IntelExpected);

        SaveGpuSelection(settingsDir, "GPU #1: " + ComposeTestSeams.NvidiaModel);
        _clock.MonotonicMs += 61_000;
        AssertAllGpuKeys(engine, NvidiaExpected);

        SaveGpuSelection(settingsDir, null);
        _clock.MonotonicMs += 61_000;
        AssertAllGpuKeys(engine, NvidiaExpected);
    }

    // T1611: a GPU picked in Settings reaches the already open Info and System info pages without a restart.
    // T1614: the GPU name follows within the same 2 s as temperature, load and fan.
    [Fact]
    public async Task S30_GpuChosenInSettings_OpenInfoPagesFollow()
    {
        string settingsDir = Path.Combine(_root, "settings");
        using ComposedDevices pipeline = Compose(() => AppGpuSelection.SettingsReader(settingsDir)());
        TelemetryEngine engine = pipeline.Engine!;
        engine.SetDemand(new[] { new TelemetryBinding("gpu.temp"), new TelemetryBinding("gpu.fan"), new TelemetryBinding("gpu.load"),
            new TelemetryBinding("gpu.model"), new TelemetryBinding("gpu.model.full") });

        var store = new SettingsStore(settingsDir);
        store.Load();
        var dialogs = new FakeDialogService();
        var settings = new SettingsViewModel(new SettingsStoreAdapter(store), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var source = new EngineInfoSource(engine);
        var tick = new ManualTick();
        var info = new InfoViewModel(source, tick);
        var sysInfo = new SysInfoViewModel(source, tick, key => key);
        AssertOpenPagesShow(engine, tick, info, sysInfo, NvidiaExpected);

        Assert.True(settings.TrySet("Set.Sensors.Gpu", "GPU #0: " + ComposeTestSeams.IntelModel).Accepted);
        await settings.FlushAsync();
        AssertOpenPagesShow(engine, tick, info, sysInfo, IntelExpected);

        Assert.True(settings.TrySet("Set.Sensors.Gpu", "GPU #1: " + ComposeTestSeams.NvidiaModel).Accepted);
        await settings.FlushAsync();
        AssertOpenPagesShow(engine, tick, info, sysInfo, NvidiaExpected);
        Assert.Empty(dialogs.Requests);
    }

    private void AssertOpenPagesShow(TelemetryEngine engine, ManualTick tick, InfoViewModel info, SysInfoViewModel sysInfo,
        (double Temp, double Fan, double Load, string Model) expected)
    {
        _clock.MonotonicMs += 2_000;
        ReadSettled(engine, "gpu.temp", expected.Temp);
        ReadSettled(engine, "gpu.fan", expected.Fan);
        ReadSettled(engine, "gpu.load", expected.Load);
        ReadSettled(engine, "gpu.model", expected.Model);
        ReadSettled(engine, "gpu.model.full", expected.Model);
        tick.Raise();

        string temp = expected.Temp.ToString(CultureInfo.InvariantCulture);
        string fan = expected.Fan.ToString(CultureInfo.InvariantCulture);
        string load = expected.Load.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(temp + "\u00b0", info.GpuTempText);
        Assert.Equal(load + "%", info.GpuLoadText);
        Assert.Equal(fan + "R", info.GpuFanText);
        Assert.Equal(expected.Model, info.GpuModelText);
        Assert.Equal(expected.Model, info.GpuTipText);
        IReadOnlyList<SysInfoRow> rows = sysInfo.Groups.Single(g => g.TitleKey == "sysinfo.group.gpu").Rows;
        Assert.StartsWith(expected.Model, rows.Single(r => r.LabelKey == null).Number);
        Assert.Equal(temp, rows.Single(r => r.LabelKey == "sysinfo.label.temp").Number);
        Assert.Equal(load, rows.Single(r => r.LabelKey == "sysinfo.label.load").Number);
        Assert.Equal(fan, rows.Single(r => r.LabelKey == "sysinfo.label.fanpct").Number);
    }

    private sealed class ManualTick : IUiTick
    {
        public event EventHandler? Tick;
        public void Raise() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private static void SaveGpuSelection(string settingsDir, string? entry)
    {
        var store = new SettingsStore(settingsDir);
        store.Load();
        store.Model.Set("telemetry.sensor.gpu", entry is null ? null : JsonValue.Create(entry));
        Assert.True(store.Save(), "SettingsStore.Save failed");
    }

    // Every GPU key the app shows: vendor (temp, fan, load), Info page short model, sysinfo/tooltip full model, theme GPUMODEL.
    private static void AssertAllGpuKeys(TelemetryEngine engine, (double Temp, double Fan, double Load, string Model) expected)
    {
        engine.SetDemand(new[]
        {
            new TelemetryBinding("gpu.temp"),
            new TelemetryBinding("gpu.fan"),
            new TelemetryBinding("gpu.load"),
            new TelemetryBinding("gpu.model"),
            new TelemetryBinding("gpu.model.full"),
        });
        object? temp = ReadSettled(engine, "gpu.temp", expected.Temp);
        object? fan = ReadSettled(engine, "gpu.fan", expected.Fan);
        object? load = ReadSettled(engine, "gpu.load", expected.Load);
        object? model = ReadSettled(engine, "gpu.model", expected.Model);
        object? full = ReadSettled(engine, "gpu.model.full", expected.Model);
        object? theme = ReadSettled(engine, "GPUMODEL", expected.Model);

        Assert.NotNull(temp);
        Assert.NotNull(fan);
        Assert.NotNull(load);
        Assert.NotNull(model);
        Assert.NotNull(full);
        Assert.NotNull(theme);
        Assert.Equal(expected.Temp, Convert.ToDouble(temp, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Fan, Convert.ToDouble(fan, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Load, Convert.ToDouble(load, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Model, Convert.ToString(model, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Model, Convert.ToString(full, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Model, Convert.ToString(theme, CultureInfo.InvariantCulture));
    }

    private static readonly (double Temp, double Fan, double Load, string Model) NvidiaExpected = (67.0, 1450.0, 88.0, ComposeTestSeams.NvidiaModel);
    private static readonly (double Temp, double Fan, double Load, string Model) IntelExpected = (55.0, 900.0, 12.0, ComposeTestSeams.IntelModel);

    private static void AssertCardValues(ComposedDevices pipeline, (double Temp, double Fan, double Load, string Model) expected)
    {
        Assert.NotNull(pipeline.Engine);
        TelemetryEngine engine = pipeline.Engine!;
        engine.SetDemand(new[]
        {
            new TelemetryBinding("gpu.temp"),
            new TelemetryBinding("gpu.fan"),
            new TelemetryBinding("gpu.load"),
            new TelemetryBinding("gpu.model.full"),
        });
        object? temp = ReadSettled(engine, "gpu.temp", expected.Temp);
        object? fan = ReadSettled(engine, "gpu.fan", expected.Fan);
        object? load = ReadSettled(engine, "gpu.load", expected.Load);
        object? model = ReadSettled(engine, "gpu.model.full", expected.Model);

        Assert.NotNull(temp);
        Assert.NotNull(fan);
        Assert.NotNull(load);
        Assert.NotNull(model);
        Assert.Equal(expected.Temp, Convert.ToDouble(temp, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Fan, Convert.ToDouble(fan, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Load, Convert.ToDouble(load, CultureInfo.InvariantCulture));
        Assert.Equal(expected.Model, Convert.ToString(model, CultureInfo.InvariantCulture));
    }

    // Ticks the engine on a fake clock and polls (bounded) until the key has the wanted value: a read finishes on another
    // thread, so the previous value may still be served for a few ticks.
    private static object? ReadSettled(TelemetryEngine engine, string key, object wanted)
    {
        object? value = null;
        for (int i = 0; i < 200 && !Equals(value, wanted); i++)
        {
            engine.Tick();
            value = engine.Get(key).Value;
            if (!Equals(value, wanted)) Thread.Sleep(5);
        }
        return value;
    }

    private ComposedDevices Compose(Func<string?>? read = null)
    {
        var options = new ComposeOptions
        {
            UsbEnumerator = new NoUsb(),
            SerialEnumerator = new NoSerial(),
            HidEnumerator = new NoHid(),
            SerialPortFactory = path => throw new NotSupportedException("no serial ports in S30 test: " + path),
            SettingsDir = Path.Combine(_root, "settings"),
            LibraryRoot = Path.Combine(_root, "library"),
            Scheduler = _scheduler,
            Clock = _clock,
            GpuVendorDevices = new IGpuVendorDevices[] { new FakeGpuVendor(ComposeTestSeams.TwoGpuVendorDevices()) },
            GpuAdapters = ComposeTestSeams.TwoGpuAdapters(),
            GpuSettingRead = read ?? (() => _stored),
        };
        return DeviceRuntimeComposer.Compose(options);
    }

    private sealed class FixedClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class ManualScheduler : IDeviceScheduler
    {
        private readonly List<Action> _ticks = new();

        public IDisposable Every(TimeSpan period, Action tick)
        {
            _ticks.Add(tick);
            return new Handle(() => _ticks.Remove(tick));
        }

        private sealed class Handle : IDisposable
        {
            private readonly Action _off;
            public Handle(Action off) => _off = off;
            public void Dispose() => _off();
        }
    }

    private sealed class NoUsb : IUsbDeviceEnumerator
    {
        public IEnumerable<UsbDeviceEntry> Enumerate() => Array.Empty<UsbDeviceEntry>();
    }

    private sealed class NoHid : IHidEnumerator
    {
        public IEnumerable<HidEntry> Enumerate() => Array.Empty<HidEntry>();
    }

    private sealed class NoSerial : ISerialPortEnumerator
    {
        public IEnumerable<SerialPortEntry> Enumerate() => Array.Empty<SerialPortEntry>();
    }
}
