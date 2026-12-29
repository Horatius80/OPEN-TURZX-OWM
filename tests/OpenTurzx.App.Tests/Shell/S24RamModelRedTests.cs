// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S24 RAM header (RED). Step 1 RAM reader: production telemetry must register provider P-WMI-RAM (serves "ram.model").
// RAM header override: ModelFilterBinding.Filter("ram.model") returns the trimmed telemetry.modelOverride.ram when non-blank.
// Shares the "Views" collection: ModelFilterBinding keeps static bound state (Adapters.cs:1045).
[Collection("Views")]
public sealed class S24RamModelRedTests
{
    [Fact]
    public void Production_engine_registers_P_WMI_RAM_provider_serving_ram_model()
    {
        string root = Path.Combine(Path.GetTempPath(), "s24-ram-" + Guid.NewGuid().ToString("N"));
        string settingsDir = Directory.CreateDirectory(Path.Combine(root, "settings")).FullName;
        string libraryRoot = Directory.CreateDirectory(Path.Combine(root, "library")).FullName;
        try
        {
            using ComposedDevices pipeline = DeviceRuntimeComposer.Compose(new ComposeOptions
            {
                ForeignOwnerProbe = NeverOwnedForeignOwnerProbe.Instance,
                UsbEnumerator = new NoUsb(),
                SerialEnumerator = new NoSerial(),
                HidEnumerator = new NoHid(),
                SerialPortFactory = path => throw new InvalidOperationException("no serial port expected: " + path),
                SettingsDir = settingsDir,
                LibraryRoot = libraryRoot,
                Scheduler = new NoScheduler(),
                Clock = new FixedClock(),
                GpuVendorDevices = ComposeTestSeams.Gpu(),
            });

            Assert.NotNull(pipeline.Engine);
            ITelemetryProvider? ram = pipeline.Engine!.AvailableProviders.FirstOrDefault(p => p.Id == "P-WMI-RAM");
            Assert.NotNull(ram);
            Assert.Contains(ram!.Keys, k => k.Key == "ram.model");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ModelFilter_ram_model_returns_trimmed_override_when_non_blank()
    {
        Bind(WithRamOverride(" My RAM "));

        string? result = ModelFilterBinding.Filter("ram.model", "64G DDR5 3600");

        Assert.Equal("My RAM", result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ModelFilter_ram_model_keeps_detected_when_override_blank(string blank)
    {
        Bind(WithRamOverride(blank));

        string? result = ModelFilterBinding.Filter("ram.model", "64G DDR5 3600");

        Assert.Equal("64G DDR5 3600", result);
    }

    [Fact]
    public void ModelFilter_ram_model_keeps_detected_when_override_absent()
    {
        Bind(new SettingsModel());

        string? result = ModelFilterBinding.Filter("ram.model", "64G DDR5 3600");

        Assert.Equal("64G DDR5 3600", result);
    }

    private static void Bind(SettingsModel model) => ModelFilterBinding.Bind(model);

    private static SettingsModel WithRamOverride(string value)
    {
        var model = new SettingsModel();
        model.Set("telemetry.modelOverride.ram", JsonValue.Create(value));
        return model;
    }

    private sealed class NoScheduler : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Handle();

        private sealed class Handle : IDisposable
        {
            public void Dispose() { }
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

    private sealed class NoSerial : ISerialPortEnumerator
    {
        public IEnumerable<SerialPortEntry> Enumerate() => Array.Empty<SerialPortEntry>();
    }
}
