// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T1080 RED: weather settings sink reads and saves the text mode (short/localized).

using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using CoreWeather = OpenTurzx.Core.Weather;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public class WeatherTextModeSinkTests
{
    private sealed class XorProtector : CoreWeather.ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Select(b => (byte)(b ^ 0x5A)).ToArray();
    }

    private sealed class FakeClock : OpenTurzx.Core.Telemetry.ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class NullLog : CoreWeather.IWeatherLog
    {
        public void Write(string line) { }
    }

    private static CoreWeather.WeatherStorage Storage(string dir) => new(dir, new XorProtector());

    // Acceptance: saved mode is read back by a new sink instance on the same storage.
    [Theory]
    [InlineData("localized")]
    [InlineData("short")]
    public void SaveTextMode_ReadBackByNewSink(string mode)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t1080", Guid.NewGuid().ToString("N"));
        try
        {
            var sink = new WeatherStorageSettingsSink(Storage(dir), null);
            sink.SaveTextMode(mode);
            Assert.Equal(mode, new WeatherStorageSettingsSink(Storage(dir), null).TextMode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // Acceptance: other stored weather values are unchanged by saving the mode.
    [Fact]
    public void SaveTextMode_KeepsOtherStoredValues()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t1080", Guid.NewGuid().ToString("N"));
        try
        {
            var storage = Storage(dir);
            storage.SaveSettings(storage.LoadSettings() with
            { ApiKey = "abc123", RefreshMinutes = 45, Language = "cs", Lat = 14.5, Lon = 14.4, Label = "Prague" });
            IWeatherSettingsSink sink = new WeatherStorageSettingsSink(storage, null);
            Assert.Equal("short", sink.TextMode);
            sink.SaveTextMode("localized");
            CoreWeather.WeatherSettings after = Storage(dir).LoadSettings();
            Assert.Equal("localized", after.TextMode);
            Assert.Equal("abc123", after.ApiKey);
            Assert.Equal("metric", after.Units); // Units is not part of the stored file (LoadSettings defaults) - pre-existing.
            Assert.Equal(45, after.RefreshMinutes);
            Assert.Equal("cs", after.Language);
            Assert.Equal(14.5, after.Lat);
            Assert.Equal(14.4, after.Lon);
            Assert.Equal("Prague", after.Label);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // Acceptance: missing file gives short.
    [Fact]
    public void TextMode_MissingFile_ReturnsShort()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t1080", Guid.NewGuid().ToString("N"));
        try
        {
            IWeatherSettingsSink sink = new WeatherStorageSettingsSink(Storage(dir), null);
            Assert.Equal("short", sink.TextMode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // Any stored value other than "localized" reads back as "short".
    [Theory]
    [InlineData("icons")]
    [InlineData("")]
    [InlineData("LOCALIZED")]
    public void TextMode_UnknownStoredValue_ReadsShort(string stored)
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t1080", Guid.NewGuid().ToString("N"));
        try
        {
            var storage = Storage(dir);
            storage.SaveSettings(storage.LoadSettings() with { TextMode = stored });
            IWeatherSettingsSink sink = new WeatherStorageSettingsSink(storage, null);
            Assert.Equal("short", sink.TextMode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // Applied to the live service like Persist does (same ApplySettings path).
    [Fact]
    public void SaveTextMode_AppliedToLiveService()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t1080", Guid.NewGuid().ToString("N"));
        try
        {
            var service = new CoreWeather.WeatherService(
                Storage(dir).LoadSettings(), new System.Net.Http.HttpClientHandler(), new FakeClock(), new NullLog());
            IWeatherSettingsSink sink = new WeatherStorageSettingsSink(Storage(dir), service);
            sink.SaveTextMode("localized");
            Assert.Equal("localized", Storage(dir).LoadSettings().TextMode);
            Assert.Equal("localized", sink.TextMode);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
