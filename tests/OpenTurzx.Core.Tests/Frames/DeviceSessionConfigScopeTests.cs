// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Settings;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S08 4.5 SCOPE8 / A43: DeviceSessionConfigProvider.Get(id) resolves brightness and per-device render options
// for each id independently; Fahrenheit is always the global display.fahrenheit (SCOPE11: a record `fahrenheit` is ignored).
// RED (SCOPE11): the provider still derives Fahrenheit from display.fahrenheit, not display.units.
public sealed class DeviceSessionConfigScopeTests : IDisposable
{
    private readonly string _dir;
    private readonly string _settingsDir;
    private readonly string _libraryRoot;

    public DeviceSessionConfigScopeTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-session-scope-tests", Guid.NewGuid().ToString("N"));
        _settingsDir = Path.Combine(_dir, "settings");
        _libraryRoot = Path.Combine(_dir, "themes");
        Directory.CreateDirectory(_settingsDir);
        Directory.CreateDirectory(_libraryRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private DeviceSessionConfigProvider NewProvider() => new(_settingsDir, _libraryRoot);

    private void WriteDevices(string json) => File.WriteAllText(Path.Combine(_settingsDir, "devices.json"), json);

    private void WriteAppUnits(string units)
    {
        var store = new SettingsStore(_settingsDir);
        store.Load();
        store.Model.Set("display.units", JsonValue.Create(units));
        store.Save();
    }

    // S08 4.3 / 4.5 / SCOPE11: brightness and hideData/offlineClock/burnPrevent are read per device id.
    // Units are global: a record `fahrenheit` field is ignored, every session uses display.fahrenheit.
    [Fact]
    public void Get_resolves_brightness_and_render_options_per_device_id()
    {
        WriteAppUnits("imperial");
        WriteDevices("""
            {"devices":{
              "DEV-1":{"id":"DEV-1","brightness":40,"hideData":true,"offlineClock":false,"burnPrevent":false,"fahrenheit":false},
              "DEV-2":{"id":"DEV-2","brightness":75,"hideData":false,"offlineClock":true,"burnPrevent":true,"fahrenheit":false}
            }}
            """);
        DeviceSessionConfigProvider provider = NewProvider();

        DeviceSessionConfig? cfg1 = provider.Get("DEV-1");
        DeviceSessionConfig? cfg2 = provider.Get("DEV-2");

        Assert.NotNull(cfg1);
        Assert.NotNull(cfg2);
        Assert.Equal(40, cfg1!.Brightness);
        Assert.Equal(75, cfg2!.Brightness);
        Assert.NotNull(cfg1.RenderOptions);
        Assert.NotNull(cfg2.RenderOptions);
        Assert.Equal(new FrameRenderOptions(HideData: true, Fahrenheit: true, OfflineClock: false, BurnPrevent: false), cfg1.RenderOptions);
        Assert.Equal(new FrameRenderOptions(HideData: false, Fahrenheit: true, OfflineClock: true, BurnPrevent: true), cfg2.RenderOptions);
        Assert.True(cfg1.Settings.HideData);
        Assert.Null(cfg1.Settings.Fahrenheit);
    }

    // SCOPE11: Fahrenheit comes only from the global display.fahrenheit; a record `fahrenheit` value (true or false,
    // or absent) never changes it. Both sessions below must report the global value true.
    [Fact]
    public void Fahrenheit_is_global_for_every_session_and_record_value_is_ignored()
    {
        WriteAppUnits("imperial");
        WriteDevices("""{"devices":{"DEV-3":{"id":"DEV-3"},"DEV-4":{"id":"DEV-4","fahrenheit":false}}}""");
        DeviceSessionConfigProvider provider = NewProvider();

        DeviceSessionConfig? inherit = provider.Get("DEV-3");
        DeviceSessionConfig? recordFalse = provider.Get("DEV-4");

        Assert.NotNull(inherit);
        Assert.NotNull(recordFalse);
        Assert.NotNull(inherit!.RenderOptions);
        Assert.NotNull(recordFalse!.RenderOptions);
        Assert.True(inherit.RenderOptions!.Fahrenheit, "absent record field must use global display.fahrenheit true");
        Assert.True(recordFalse.RenderOptions!.Fahrenheit, "record fahrenheit false is ignored; global true wins (SCOPE11)");
        Assert.Null(recordFalse.Settings.Fahrenheit);
    }

    // A43 isolation: an id's brightness never leaks to another id; an unknown id gets spec defaults (brightness 67 = 170 of 255).
    [Fact]
    public void Unknown_device_id_gets_spec_defaults_and_never_another_devices_values()
    {
        WriteAppUnits("metric"); // region-independent: seed display.units explicitly (no OS-region first-run seed)
        WriteDevices("""{"devices":{"DEV-5":{"id":"DEV-5","brightness":10,"hideData":true}}}""");
        DeviceSessionConfigProvider provider = NewProvider();

        DeviceSessionConfig? known = provider.Get("DEV-5");
        DeviceSessionConfig? unknown = provider.Get("DEV-6");

        Assert.NotNull(known);
        Assert.NotNull(unknown);
        Assert.Equal(10, known!.Brightness);
        Assert.Equal(67, unknown!.Brightness);
        Assert.NotNull(unknown.RenderOptions);
        Assert.False(unknown.RenderOptions!.HideData, "hideData must not leak from DEV-5 to DEV-6");
        Assert.False(unknown.RenderOptions.Fahrenheit, "no app default set: fahrenheit defaults to false");
    }
}
