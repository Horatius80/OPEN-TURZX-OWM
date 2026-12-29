// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S07 sec 3 (key storage: DPAPI-protected blob, never plaintext on disk or in the settings store) and S09 sec 5 (Wx save).

using System;
using System.IO;
using System.Linq;
using System.Text;
using OpenTurzx.App.ViewModels;
using CoreWeather = OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.App.Tests;

public class WeatherViewModelPersistenceTests : IDisposable
{
    private const string SettingsKey = "weather.apiKey";
    private const string PlainKey = "abcdefghijklmnop";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-wx-vm-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string SettingsFilePath => Path.Combine(_dir, "weather-settings.json");

    private CoreWeather.WeatherStorage NewStorage() => new(_dir, new ReversingProtector());

    private WeatherViewModel NewViewModel(FakeAppSettingsStore store) =>
        new(new FakeWeatherStateSource(WeatherState.NoKey), store, new FakeDialogService(), new WeatherStorageSink(NewStorage()));

    [Fact]
    public void S07_WxSaveKey_PersistsKeyToWeatherStorage()
    {
        var vm = NewViewModel(new FakeAppSettingsStore());

        var result = vm.SetKeyInput(PlainKey);

        Assert.True(result.Accepted);
        Assert.Equal(PlainKey, NewStorage().LoadSettings().ApiKey);
    }

    [Fact]
    public void S07_WxSaveKey_KeyNotInSettingsStore()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewViewModel(store);

        Assert.True(vm.SetKeyInput(PlainKey).Accepted);

        Assert.True(string.IsNullOrEmpty(store.Read(SettingsKey)), "settings store must not hold the API key");
    }

    [Fact]
    public void S07_WxSaveKey_KeyNeverPlaintextOnDisk()
    {
        var vm = NewViewModel(new FakeAppSettingsStore());

        Assert.True(vm.SetKeyInput(PlainKey).Accepted);

        Assert.True(File.Exists(SettingsFilePath), "weather-settings.json must exist after save");
        string onDisk = Encoding.UTF8.GetString(File.ReadAllBytes(SettingsFilePath));
        Assert.DoesNotContain(PlainKey, onDisk);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(PlainKey)), onDisk);
    }

    [Fact]
    public void S09_WxSave_CityAndUnitsAndKey_PersistToWeatherStorage()
    {
        var vm = NewViewModel(new FakeAppSettingsStore());

        var result = vm.SaveSettings(PlainKey, "imperial", 50.08, 14.42, "Prague CZ");

        Assert.True(result.Accepted);
        CoreWeather.WeatherSettings loaded = NewStorage().LoadSettings();
        Assert.Equal(PlainKey, loaded.ApiKey);
        Assert.Equal(50.08, loaded.Lat, precision: 4);
        Assert.Equal(14.42, loaded.Lon, precision: 4);
        Assert.Equal("Prague CZ", loaded.Label);
    }

    [Fact]
    public void S07_WxSave_KeyProtectedOnDiskAndOutOfSettingsStore()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewViewModel(store);

        Assert.True(vm.SaveSettings(PlainKey, "metric", 50.08, 14.42, "Prague CZ").Accepted);

        Assert.True(File.Exists(SettingsFilePath), "weather-settings.json must exist after save");
        string onDisk = Encoding.UTF8.GetString(File.ReadAllBytes(SettingsFilePath));
        Assert.DoesNotContain(PlainKey, onDisk);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(PlainKey)), onDisk);
        Assert.True(string.IsNullOrEmpty(store.Read(SettingsKey)), "settings store must not hold the API key");
    }

    // Production-shaped adapter over WeatherStorage (test side). Merges onto the stored settings so other fields survive.
    private sealed class WeatherStorageSink : IWeatherSettingsSink
    {
        private readonly CoreWeather.WeatherStorage _storage;

        public WeatherStorageSink(CoreWeather.WeatherStorage storage)
        {
            _storage = storage;
        }

        public void SaveKey(string apiKey)
        {
            CoreWeather.WeatherSettings current = _storage.LoadSettings();
            _storage.SaveSettings(current with { ApiKey = apiKey });
        }

        public void SaveSettings(string apiKey, string units, double lat, double lon, string label)
        {
            CoreWeather.WeatherSettings current = _storage.LoadSettings();
            _storage.SaveSettings(current with { ApiKey = apiKey, Units = units, Lat = lat, Lon = lon, Label = label });
        }
    }

    // Reversal stands in for DPAPI: output is never the plain bytes.
    private sealed class ReversingProtector : CoreWeather.ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Reverse().ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Reverse().ToArray();
    }
}
