// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 4.5 SCOPE4 / A44 and SCOPE3: a manual theme Apply is never overridden by the random-at-start pick,
// and a single-field Save never rewrites activeThemeId from a stale DTO.
// RED: test 1 fails on the random pick overriding the manual choice (no App NotifyManualApply hook);
//      test 2 fails on the stale activeThemeId written by the device-page Save.
public sealed class S08ScopeManualApplyRedTests : IDisposable
{
    private const string Id = "DEV-1";
    private const string Theme960 = """{{"schemaVersion":"1.0","name":"{0}","canvas":{{"width":960,"height":320}},"elements":[]}}""";
    private const string Theme640 = """{{"schemaVersion":"1.0","name":"{0}","canvas":{{"width":640,"height":480}},"elements":[]}}""";

    private readonly string _dir;
    private readonly string _settingsDir;
    private readonly string _libraryRoot;
    private readonly string _devicesPath;

    public S08ScopeManualApplyRedTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-s08-scope-red", Guid.NewGuid().ToString("N"));
        _settingsDir = Path.Combine(_dir, "settings");
        _libraryRoot = Path.Combine(_dir, "themes");
        _devicesPath = Path.Combine(_settingsDir, "devices.json");
        Directory.CreateDirectory(_settingsDir);
        Directory.CreateDirectory(_libraryRoot);
        // t2 fits the 960x320 panel and is the only random-pick candidate; t4 does not fit (the manual choice).
        WriteTheme("t2", string.Format(Theme960, "Theme Two"));
        WriteTheme("t4", string.Format(Theme640, "Theme Four"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Device_page_theme_change_is_kept_by_the_first_random_start_Get()
    {
        WriteDevices(randomThemeAtStart: true, activeThemeId: "t2");
        var provider = new DeviceSessionConfigProvider(_settingsDir, _libraryRoot) { BufferSizeLookup = _ => (960, 320) };
        var store = new DevicesJsonDeviceSettingsStore(_settingsDir, provider);
        DeviceDetailViewModel vm = NewDetail(store, out _);
        vm.Reload();

        vm.ActiveThemeId = "t4";
        Assert.Equal("t4", ReadActiveThemeOnDisk());

        provider.Get(Id);

        Assert.Equal("t4", ReadActiveThemeOnDisk());
    }

    [Fact]
    public void Brightness_only_save_keeps_activeThemeId_written_externally_after_the_load()
    {
        WriteDevices(randomThemeAtStart: false, activeThemeId: "t2");
        var store = new DevicesJsonDeviceSettingsStore(_settingsDir);
        DeviceDetailViewModel vm = NewDetail(store, out _);
        vm.Reload();

        // Random-at-start pick rewrites devices.json after the DTO was loaded.
        WriteDevices(randomThemeAtStart: false, activeThemeId: "t4");

        vm.Brightness = 60;
        vm.ReleaseBrightness(); // slider release is the device-page Save path for brightness

        Assert.Equal("t4", ReadActiveThemeOnDisk());
        Assert.Equal(60, ReadRecord()["brightness"]!.GetValue<int>());
    }

    private DeviceDetailViewModel NewDetail(DevicesJsonDeviceSettingsStore store, out DeviceInfo info)
    {
        info = new DeviceInfo(Id, "Panel A", DeviceConnectionState.Connected, 0);
        return new DeviceDetailViewModel(info, new FakeDialogService(), store, new FakeLiveDeviceSink(),
            new FakeDebounceClock(), new FakeDeviceSource(info));
    }

    private JsonObject ReadRecord() => JsonNode.Parse(File.ReadAllText(_devicesPath))!["devices"]![Id]!.AsObject();

    private string? ReadActiveThemeOnDisk() => ReadRecord()["activeThemeId"]?.GetValue<string>();

    private void WriteDevices(bool randomThemeAtStart, string activeThemeId)
    {
        string flag = randomThemeAtStart ? "true" : "false";
        File.WriteAllText(_devicesPath,
            "{\"devices\":{\"" + Id + "\":{\"name\":\"Panel A\",\"brightness\":100,\"randomThemeAtStart\":" + flag
            + ",\"activeThemeId\":\"" + activeThemeId + "\"}}}");
    }

    private void WriteTheme(string id, string json)
    {
        string folder = Path.Combine(_libraryRoot, id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "theme.json"), json);
    }
}
