// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Frames;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S02 sec 4 (per-device session settings); S08 4.3 (devices.json per-device: activeThemeId, rotation,
// sleepMode, startMode, offlineMode, rotationMode; defaults rotation 0, sleepMode false); S08 5.1 (theme library folder
// per id with theme.json); C7 (no theme = black).
// RED: DeviceSessionConfigProvider is a throwing stub.
public sealed class DeviceSessionConfigProviderTests : IDisposable
{
    private const string ValidTheme = """{"schemaVersion":"1.0","name":"Theme One","canvas":{"width":64,"height":64},"elements":[]}""";
    private const string BrokenTheme = """{"schemaVersion":"1.0","canvas":{"width":64,"height":64}""";

    private readonly string _dir;
    private readonly string _settingsDir;
    private readonly string _libraryRoot;

    public DeviceSessionConfigProviderTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-session-cfg-tests", Guid.NewGuid().ToString("N"));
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

    private void WriteTheme(string id, string json)
    {
        string folder = Path.Combine(_libraryRoot, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "theme.json"), json);
    }

    // S02 4 / S08 4.3 / 5.1: activeThemeId resolves to the theme document in the library; rotation and settings are mapped.
    [Fact]
    public void Get_device_with_active_theme_and_rotation_returns_theme_doc_rotation_and_settings()
    {
        WriteTheme("t1", ValidTheme);
        WriteDevices("""{"devices":{"DEV-1":{"id":"DEV-1","activeThemeId":"t1","rotation":90,"sleepMode":true,"startMode":1,"offlineMode":2,"rotationMode":"host"}}}""");

        DeviceSessionConfig? cfg = NewProvider().Get("DEV-1");

        Assert.NotNull(cfg);
        Assert.NotNull(cfg!.Theme);
        Assert.Equal("Theme One", cfg.Theme!.Name);
        Assert.Equal(90, cfg.RotationDegrees);
        Assert.Equal(new FrameDeviceSettings(StartMode: 1, OfflineMode: 2, SleepMode: true, RotationMode: RotationMode.Host), cfg.Settings);
    }

    // C7: a device without activeThemeId has no theme (black), rotation from the record.
    [Fact]
    public void Get_device_without_activeThemeId_returns_null_theme()
    {
        WriteDevices("""{"devices":{"DEV-2":{"id":"DEV-2","rotation":180}}}""");

        DeviceSessionConfig? cfg = NewProvider().Get("DEV-2");

        Assert.NotNull(cfg);
        Assert.Null(cfg!.Theme);
        Assert.Equal(180, cfg.RotationDegrees);
        Assert.Equal(new FrameDeviceSettings(), cfg.Settings);
    }

    // S08 4.3 defaults (rotation 0, sleepMode false, null activeThemeId) for a device id that is not in devices.json.
    [Fact]
    public void Get_unknown_device_returns_default_config_with_null_theme_and_rotation_zero()
    {
        WriteDevices("""{"devices":{"DEV-1":{"id":"DEV-1","activeThemeId":"t1","rotation":90}}}""");
        WriteTheme("t1", ValidTheme);

        DeviceSessionConfig? cfg = NewProvider().Get("NO-SUCH-DEVICE");

        Assert.NotNull(cfg);
        Assert.Null(cfg!.Theme);
        Assert.Equal(0, cfg.RotationDegrees);
        Assert.Equal(new FrameDeviceSettings(), cfg.Settings);
    }

    // S08 5.1: activeThemeId pointing at a missing theme folder degrades to null theme, no throw.
    [Fact]
    public void Get_active_theme_missing_from_library_returns_null_theme_without_throwing()
    {
        WriteDevices("""{"devices":{"DEV-3":{"id":"DEV-3","activeThemeId":"gone","rotation":270}}}""");

        DeviceSessionConfig? cfg = NewProvider().Get("DEV-3");

        Assert.NotNull(cfg);
        Assert.Null(cfg!.Theme);
        Assert.Equal(270, cfg.RotationDegrees);
    }

    // S08 5.1: activeThemeId pointing at a theme whose theme.json is broken degrades to null theme, no throw.
    [Fact]
    public void Get_active_theme_with_broken_theme_json_returns_null_theme_without_throwing()
    {
        WriteTheme("bad", BrokenTheme);
        WriteDevices("""{"devices":{"DEV-4":{"id":"DEV-4","activeThemeId":"bad","rotation":0}}}""");

        DeviceSessionConfig? cfg = NewProvider().Get("DEV-4");

        Assert.NotNull(cfg);
        Assert.Null(cfg!.Theme);
        Assert.Equal(0, cfg.RotationDegrees);
    }

    // S02 4 / S08 4.3: sleepMode of a device feeds DeviceRuntimeOptions.SleepModeLookup; unknown ids are false.
    [Fact]
    public void SleepModeLookup_returns_devices_sleepMode_and_false_for_unknown_or_absent()
    {
        WriteDevices("""{"devices":{"DEV-ON":{"id":"DEV-ON","sleepMode":true},"DEV-OFF":{"id":"DEV-OFF","sleepMode":false},"DEV-NONE":{"id":"DEV-NONE"}}}""");
        DeviceSessionConfigProvider provider = NewProvider();

        Func<string, bool> lookup = provider.SleepModeLookup;

        Assert.True(lookup("DEV-ON"));
        Assert.False(lookup("DEV-OFF"));
        Assert.False(lookup("DEV-NONE"));
        Assert.False(lookup("UNKNOWN"));
    }

    // T999: stored brightness, clamped; null when absent; the lookup rewrites nothing.
    [Fact]
    public void BrightnessLookup_returns_clamped_stored_value_and_null_for_unknown_or_absent()
    {
        WriteDevices("""{"devices":{"DEV-3P":{"id":"DEV-3P","brightness":3},"DEV-HI":{"id":"DEV-HI","brightness":150},"DEV-LO":{"id":"DEV-LO","brightness":-4},"DEV-NONE":{"id":"DEV-NONE"}}}""");
        string before = File.ReadAllText(Path.Combine(_settingsDir, "devices.json"));
        DeviceSessionConfigProvider provider = NewProvider();

        Func<string, int?> lookup = provider.BrightnessLookup;

        Assert.Equal(3, lookup("DEV-3P"));
        Assert.Equal(100, lookup("DEV-HI"));
        Assert.Equal(0, lookup("DEV-LO"));
        Assert.Null(lookup("DEV-NONE"));
        Assert.Null(lookup("UNKNOWN"));
        Assert.Equal(before, File.ReadAllText(Path.Combine(_settingsDir, "devices.json")));
    }
    // Gap 1: devices.json `flip` (S02 sec 4) reaches the session config; default 0.
    [Fact]
    public void Get_maps_flip_field_and_defaults_to_zero()
    {
        WriteDevices("""{"devices":{"F":{"id":"F","flip":3},"G":{"id":"G"}}}""");
        Assert.Equal(3, NewProvider().Get("F")!.Flip);
        Assert.Equal(0, NewProvider().Get("G")!.Flip);
    }

    // T147: devices.json `sleepDelayMin` reaches the session config raw; missing or non-int -> 0.
    [Fact]
    public void Get_maps_sleepDelayMin_and_defaults_to_zero_for_missing_or_non_int()
    {
        WriteDevices("""{"devices":{"A":{"id":"A","sleepDelayMin":15},"B":{"id":"B"},"C":{"id":"C","sleepDelayMin":"x"}}}""");
        Assert.Equal(15, NewProvider().Get("A")!.SleepDelayMin);
        Assert.Equal(0, NewProvider().Get("B")!.SleepDelayMin);
        Assert.Equal(0, NewProvider().Get("C")!.SleepDelayMin);
    }

    // Gap 2: schedule rows (S02 sec 4, DD3) become session windows: off and dim with percent.
    [Fact]
    public void Get_maps_schedule_rows_to_off_and_dim_windows()
    {
        WriteDevices("""{"devices":{"S":{"id":"S","schedule":[{"from":"22:00","to":"07:00","action":"off"},{"from":"12:30","to":"13:15","action":"dim","percent":30}]}}}""");

        var w = NewProvider().Get("S")!.Schedule!;

        Assert.Equal(2, w.Count);
        Assert.Equal(new ScheduleWindow(new TimeSpan(22, 0, 0), new TimeSpan(7, 0, 0), true), w[0]);
        Assert.Equal(new ScheduleWindow(new TimeSpan(12, 30, 0), new TimeSpan(13, 15, 0), false, 30), w[1]);
    }

    [Fact]
    public void Get_without_schedule_has_no_windows()
    {
        WriteDevices("""{"devices":{"S":{"id":"S"}}}""");
        Assert.Empty(NewProvider().Get("S")!.Schedule!);
    }

    // Invalid rows are ignored; valid ones kept; exactly one Warn log per Get.
    [Fact]
    public void Get_ignores_invalid_schedule_rows_with_one_warn()
    {
        string logDir = Path.Combine(_dir, "log");
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        WriteDevices("""{"devices":{"S":{"id":"S","schedule":[{"from":"25:00","to":"07:00","action":"off"},{"from":"01:00","to":"02:00","action":"nap"},{"from":"01:00","to":"02:00","action":"dim","percent":300},"x",{"from":"08:00","to":"09:00","action":"off"}]}}}""");

        var w = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot, log).Get("S")!.Schedule!;
        log.Dispose();

        Assert.Equal(new[] { new ScheduleWindow(new TimeSpan(8, 0, 0), new TimeSpan(9, 0, 0), true) }, w);
        string text = string.Concat(Directory.GetFiles(logDir).Select(File.ReadAllText));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "WARN"));
    }

    // Changes written through SettingsStore (what DevicesJsonDeviceSettingsStore.Save does) show up on the next Get.
    [Fact]
    public void Saved_flip_and_schedule_are_picked_up_on_next_get()
    {
        WriteDevices("""{"devices":{"S":{"id":"S","flip":0}}}""");
        var provider = NewProvider();
        Assert.Equal(0, provider.Get("S")!.Flip);

        var store = new OpenTurzx.Core.Settings.SettingsStore(_settingsDir);
        store.Load();
        store.SetDeviceField("S", "flip", System.Text.Json.Nodes.JsonValue.Create(2));
        store.SetDeviceField("S", "schedule", System.Text.Json.Nodes.JsonNode.Parse("""[{"from":"00:00","to":"06:00","action":"off"}]"""));
        store.Save();

        var cfg = provider.Get("S")!;
        Assert.Equal(2, cfg.Flip);
        Assert.Single(cfg.Schedule!);
    }

    // T871: activeThemeId of a theme stored only in a <W>x<H> resolution folder is loaded.
    [Fact]
    public void Get_theme_stored_in_resolution_folder_is_loaded()
    {
        string sized = Path.Combine(_libraryRoot, "480x1920", "sized-theme");
        Directory.CreateDirectory(sized);
        File.WriteAllText(Path.Combine(sized, "theme.json"), ValidTheme);
        WriteDevices("""{"devices":{"DEV-SIZED":{"id":"DEV-SIZED","activeThemeId":"sized-theme"}}}""");

        DeviceSessionConfig? cfg = NewProvider().Get("DEV-SIZED");

        Assert.NotNull(cfg);
        Assert.NotNull(cfg!.Theme);
        Assert.Equal("Theme One", cfg.Theme!.Name);
    }

    [Fact]
    public void T1300_UnreadableDevicesJson_IsLogged_AndDefaultsAreUsed()
    {
        string logDir = Path.Combine(_dir, "log");
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        WriteDevices("{not json");

        DeviceSessionConfig? cfg = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot, log).Get("DEV-1");
        log.Dispose();

        Assert.NotNull(cfg);
        Assert.Equal(67, cfg!.Brightness);
        string text = string.Concat(Directory.GetFiles(logDir).Select(File.ReadAllText));
        Assert.Contains("devices.json unreadable", text);
    }

    // T871: missing theme -> null + exactly one Warn (component device, theme id, exception type).
    [Fact]
    public void Get_missing_theme_returns_null_theme_and_logs_one_warn()
    {
        string logDir = Path.Combine(_dir, "log");
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        WriteDevices("""{"devices":{"DEV-GONE":{"id":"DEV-GONE","activeThemeId":"gone"}}}""");

        DeviceSessionConfig? cfg = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot, log).Get("DEV-GONE");
        log.Dispose();

        Assert.NotNull(cfg);
        Assert.Null(cfg!.Theme);
        string text = string.Concat(Directory.GetFiles(logDir).Select(File.ReadAllText));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "WARN"));
        Assert.Contains("gone", text);
        Assert.Contains("OpenThemeLoadException", text);
    }

    // T871: broken theme -> null + exactly one Warn (component device, theme id, exception type).
    [Fact]
    public void Get_broken_theme_returns_null_theme_and_logs_one_warn()
    {
        string logDir = Path.Combine(_dir, "log");
        var log = new OpenTurzx.Core.Logging.RollingLog(new OpenTurzx.Core.Logging.RollingLogOptions { Directory = logDir });
        WriteTheme("bad", BrokenTheme);
        WriteDevices("""{"devices":{"DEV-BAD":{"id":"DEV-BAD","activeThemeId":"bad"}}}""");

        DeviceSessionConfig? cfg = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot, log).Get("DEV-BAD");
        log.Dispose();

        Assert.NotNull(cfg);
        Assert.Null(cfg!.Theme);
        string text = string.Concat(Directory.GetFiles(logDir).Select(File.ReadAllText));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "WARN"));
        Assert.Contains("bad", text);
        Assert.Contains("OpenThemeLoadException", text);
    }
}
