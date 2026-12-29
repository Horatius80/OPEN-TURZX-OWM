// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Frames;
using Xunit;

namespace OpenTurzx.Core.Tests.Frames;

// S08 sec 4.5 SCOPE4 / A44: randomThemeAtStart picks once per app start at the device's first connect (Get),
// never overrides a manual Apply, and never writes when the switch is off. SCOPE9: a disconnected device stays editable.
// RED: DeviceSessionConfigProvider.NotifyManualApply is a compile-only no-op stub; test 2 fails by assertion.
public sealed class RandomThemeAtStartWiringTests : IDisposable
{
    private const string FitTheme960x320 = """{{"schemaVersion":"1.0","name":"{0}","canvas":{{"width":960,"height":320}},"elements":[]}}""";
    private const string FitTheme320x960 = """{{"schemaVersion":"1.0","name":"{0}","canvas":{{"width":320,"height":960}},"elements":[]}}""";
    private const string OtherTheme640x480 = """{{"schemaVersion":"1.0","name":"{0}","canvas":{{"width":640,"height":480}},"elements":[]}}""";

    private readonly string _dir;
    private readonly string _settingsDir;
    private readonly string _libraryRoot;
    private readonly string _devicesPath;

    public RandomThemeAtStartWiringTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-random-start-wiring", Guid.NewGuid().ToString("N"));
        _settingsDir = Path.Combine(_dir, "settings");
        _libraryRoot = Path.Combine(_dir, "themes");
        _devicesPath = Path.Combine(_settingsDir, "devices.json");
        Directory.CreateDirectory(_settingsDir);
        Directory.CreateDirectory(_libraryRoot);
        // Library: t2 and t3 fit the 960x320 panel exactly (S19 one fit rule); t4 does not fit and must never be picked.
        WriteTheme("t2", string.Format(FitTheme960x320, "Theme Two"));
        WriteTheme("t3", string.Format(FitTheme960x320, "Theme Three"));
        WriteTheme("t4", string.Format(OtherTheme640x480, "Theme Four"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private DeviceSessionConfigProvider NewProvider()
    {
        var provider = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot);
        provider.BufferSizeLookup = _ => (960, 320);
        return provider;
    }

    private void WriteTheme(string id, string json)
    {
        string folder = Path.Combine(_libraryRoot, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "theme.json"), json);
    }

    private void WriteDevices(bool randomThemeAtStart, string activeThemeId)
    {
        string flag = randomThemeAtStart ? "true" : "false";
        string device = "{\"id\":\"DEV-1\",\"activeThemeId\":\"" + activeThemeId
            + "\",\"randomThemeAtStart\":" + flag + ",\"rotation\":0}";
        File.WriteAllText(_devicesPath, "{\"devices\":{\"DEV-1\":" + device + "}}");
    }

    private string? OnDiskActiveThemeId()
    {
        JsonNode? root = JsonNode.Parse(File.ReadAllText(_devicesPath));
        Assert.NotNull(root);
        JsonNode? dev = root!["devices"]?["DEV-1"];
        Assert.NotNull(dev);
        return dev!["activeThemeId"]?.GetValue<string>();
    }

    // A44 / S08 4.5 SCOPE4: first connect of a device with randomThemeAtStart on picks a fitting theme and persists it.
    // A second Get in the same run must not re-pick.
    [Fact]
    public void Get_first_connect_writes_fitting_random_theme_and_second_get_does_not_repick()
    {
        WriteDevices(randomThemeAtStart: true, activeThemeId: "t2");
        DeviceSessionProviderHolder holder = new(NewProvider());

        DeviceSessionConfig? first = holder.Provider.Get("DEV-1");

        Assert.NotNull(first);
        Assert.Equal("t3", OnDiskActiveThemeId());
        Assert.Equal("Theme Three", first!.Theme!.Name);

        DeviceSessionConfig? second = holder.Provider.Get("DEV-1");

        Assert.NotNull(second);
        Assert.Equal("t3", OnDiskActiveThemeId());
        Assert.Equal("Theme Three", second!.Theme!.Name);
    }

    // A44: a manual Apply while the device is disconnected (before its first Get) is never overridden by the random pick.
    [Fact]
    public void Manual_apply_before_first_get_is_kept_at_first_connect()
    {
        WriteDevices(randomThemeAtStart: true, activeThemeId: "t3");
        DeviceSessionProviderHolder holder = new(NewProvider());

        // Manual Apply of t2 for DEV-1 while disconnected: persists activeThemeId, then notifies the coordinator.
        WriteDevices(randomThemeAtStart: true, activeThemeId: "t2");
        holder.Provider.NotifyManualApply("DEV-1", "t2");

        DeviceSessionConfig? cfg = holder.Provider.Get("DEV-1");

        Assert.NotNull(cfg);
        Assert.Equal("t2", OnDiskActiveThemeId());
        Assert.Equal("Theme Two", cfg!.Theme!.Name);
    }

    // S08 4.5 SCOPE4: with randomThemeAtStart false, Get never rewrites devices.json and keeps activeThemeId.
    [Fact]
    public void Random_at_start_off_never_writes_devices_json()
    {
        WriteDevices(randomThemeAtStart: false, activeThemeId: "t2");
        string before = File.ReadAllText(_devicesPath);
        DeviceSessionProviderHolder holder = new(NewProvider());

        DeviceSessionConfig? cfg = holder.Provider.Get("DEV-1");

        Assert.NotNull(cfg);
        Assert.Equal("Theme Two", cfg!.Theme!.Name);
        Assert.Equal(before, File.ReadAllText(_devicesPath));
        Assert.Equal("t2", OnDiskActiveThemeId());
    }

    private sealed class DeviceSessionProviderHolder
    {
        public DeviceSessionProviderHolder(DeviceSessionConfigProvider provider) => Provider = provider;
        public DeviceSessionConfigProvider Provider { get; }
    }
}
