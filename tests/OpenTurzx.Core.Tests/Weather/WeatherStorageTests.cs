// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S07 sec 5 acceptance tests T14, T18, T19, T21, T23. Fake HTTP handler, fake DPAPI, per-test temp folder.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Weather;
using Xunit;

namespace OpenTurzx.Core.Tests.Weather;

public sealed class WeatherStorageTests : IDisposable
{
    private const string SentinelKey = "Sk-Ot-Sentinel-0123456789abcdef";
    private const string HexKey32 = "0123456789abcdef0123456789abcdef";
    private const string CacheKey = "50.0800_14.4200|cs";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-weather-tests", Guid.NewGuid().ToString("N"));

    public WeatherStorageTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---- T14: persisted last-good ----

    [Fact]
    public void T14_LastGood_SurvivesRestart_AndRespectsAgeLimit()
    {
        var fetched = new DateTimeOffset(2026, 11, 13, 10, 0, 0, TimeSpan.Zero);
        var first = new WeatherStorage(_dir, new FakeProtector());
        first.SaveSettings(Settings());
        first.SaveLastGood(CacheKey, Reading(), fetched);

        // Restart: a new instance on the same folder, no network.
        var second = new WeatherStorage(_dir, new FakeProtector());
        WeatherReading? loaded = second.LoadLastGood(CacheKey, fetched.AddMinutes(170), 30);
        Assert.NotNull(loaded);
        Assert.Equal(21, loaded!.Temp);
        Assert.Equal("Partly Cloudy", loaded.Text);
        Assert.Equal("Prague CZ", loaded.City);

        // refresh 30 -> limit max(90, 180) = 180 min: 181 min is too old.
        Assert.Null(second.LoadLastGood(CacheKey, fetched.AddMinutes(181), 30));

        // refresh 100 -> limit max(300, 180) = 300 min: 250 min still served, 301 min not.
        Assert.NotNull(second.LoadLastGood(CacheKey, fetched.AddMinutes(250), 100));
        Assert.Null(second.LoadLastGood(CacheKey, fetched.AddMinutes(301), 100));

        AssertNoFileContainsKey(SentinelKey);
    }

    // ---- T19: encrypted settings file ----

    [Fact]
    public void T19_SavedBytes_NeverContainKey_InAnyEncoding()
    {
        var store = new WeatherStorage(_dir, new FakeProtector());
        store.SaveSettings(Settings());

        byte[] file = File.ReadAllBytes(store.SettingsPath);
        Assert.NotEmpty(file);
        foreach (byte[] needle in KeyEncodings(SentinelKey))
        {
            Assert.False(ContainsBytes(file, needle), "key bytes (plain, base64 or UTF-16) found in settings file");
        }
        AssertNoFileContainsKey(SentinelKey);
    }

    [Fact]
    public void T19_RoundTrip_ReturnsSavedSettings_IncludingKey()
    {
        new WeatherStorage(_dir, new FakeProtector()).SaveSettings(Settings());

        WeatherSettings loaded = new WeatherStorage(_dir, new FakeProtector()).LoadSettings();

        Assert.Equal(Settings(), loaded);
        Assert.Equal(SentinelKey, loaded.ApiKey);
    }

    [Fact]
    public void T19_DecryptFailure_LoadsNoKey_AndLeavesFileUntouched()
    {
        var writer = new WeatherStorage(_dir, new FakeProtector());
        writer.SaveSettings(Settings());
        byte[] before = File.ReadAllBytes(writer.SettingsPath);
        Assert.NotEmpty(before);

        var reader = new WeatherStorage(_dir, new FakeProtector { FailUnprotect = true });
        WeatherSettings loaded = reader.LoadSettings();

        Assert.Equal(string.Empty, loaded.ApiKey);
        Assert.Equal(before, File.ReadAllBytes(writer.SettingsPath));
    }

    [Fact]
    public void T19_LegacyPlaintextKey_IsImported_ReSavedEncrypted_AndPlaintextRemoved()
    {
        // Old config: the key sits in plain text in the settings file (S07 sec 3 legacy import).
        string settingsPath = Path.Combine(_dir, "weather-settings.json");
        string legacyJson = "{\"ApiKey\":\"" + SentinelKey + "\",\"Units\":\"imperial\",\"RefreshMinutes\":45,"
            + "\"Language\":\"cs\",\"TextMode\":\"localized\",\"Lat\":50.08,\"Lon\":14.42,\"Label\":\"Praha CZ\"}";
        File.WriteAllText(settingsPath, legacyJson, Encoding.UTF8);
        Assert.Contains(SentinelKey, File.ReadAllText(settingsPath, Encoding.UTF8));

        WeatherSettings loaded = new WeatherStorage(_dir, new FakeProtector()).LoadSettings();

        // Import: the plain key is read as-is, not treated as a DPAPI blob.
        Assert.Equal(SentinelKey, loaded.ApiKey);

        // Re-saved encrypted on load: no plaintext key bytes left on disk in any encoding.
        byte[] file = File.ReadAllBytes(settingsPath);
        Assert.NotEmpty(file);
        foreach (byte[] needle in KeyEncodings(SentinelKey))
        {
            Assert.False(ContainsBytes(file, needle), "legacy plaintext key still on disk after load");
        }
        AssertNoFileContainsKey(SentinelKey);

        // Imported once: a fresh instance still returns the key from the encrypted file.
        Assert.Equal(SentinelKey, new WeatherStorage(_dir, new FakeProtector()).LoadSettings().ApiKey);
    }

    // ---- T21: key validation ----

    [Fact]
    public void T21_Accepts_32HexKey_Unchanged()
    {
        KeyCheck check = WeatherKeyRules.Validate(HexKey32);
        Assert.True(check.Accepted);
        Assert.Equal(HexKey32, check.Normalized);
    }

    [Fact]
    public void T21_Accepts_Empty_AsDisabled()
    {
        KeyCheck check = WeatherKeyRules.Validate(string.Empty);
        Assert.True(check.Accepted);
        Assert.Equal(string.Empty, check.Normalized);
    }

    [Fact]
    public void T21_Trims_Whitespace_BeforeValidating()
    {
        KeyCheck check = WeatherKeyRules.Validate("  " + HexKey32 + "\t");
        Assert.True(check.Accepted);
        Assert.Equal(HexKey32, check.Normalized);
    }

    [Fact]
    public void T21_Rejects_15Chars_WithMessage()
    {
        KeyCheck check = WeatherKeyRules.Validate(new string('a', 15));
        Assert.False(check.Accepted);
        Assert.False(string.IsNullOrWhiteSpace(check.Message));
    }

    [Fact]
    public void T21_Rejects_65Chars()
    {
        KeyCheck check = WeatherKeyRules.Validate(new string('a', 65));
        Assert.False(check.Accepted);
        Assert.False(string.IsNullOrWhiteSpace(check.Message));
    }

    [Theory]
    [InlineData("abc!")]
    [InlineData("0123456789abcdef0123456789abcd ef")]
    [InlineData("0123456789abcdef0123456789abcdé")]
    public void T21_Rejects_NonPrintableAsciiOrWhitespace(string raw)
    {
        KeyCheck check = WeatherKeyRules.Validate(raw);
        Assert.False(check.Accepted);
    }

    [Fact]
    public async Task T21_TestCall_200_IsValid()
    {
        var handler = new FakeHandler { Respond = _ => Json(HttpStatusCode.OK, "{}") };
        KeyTestResult result = await WeatherKeyTester.TestAsync(handler, HexKey32, CancellationToken.None);
        Assert.Equal(KeyTestResult.Valid, result);
        Assert.Single(handler.Requests);
        Assert.Contains("appid=", handler.Requests[0].Query);
    }

    [Fact]
    public async Task T21_TestCall_401_IsInvalid()
    {
        var handler = new FakeHandler { Respond = _ => Json(HttpStatusCode.Unauthorized, "{}") };
        KeyTestResult result = await WeatherKeyTester.TestAsync(handler, HexKey32, CancellationToken.None);
        Assert.Equal(KeyTestResult.Invalid, result);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task T21_TestCall_Timeout_CouldNotVerify()
    {
        var handler = new FakeHandler { Respond = _ => throw new TaskCanceledException("fake timeout") };
        KeyTestResult result = await WeatherKeyTester.TestAsync(handler, HexKey32, CancellationToken.None);
        Assert.Equal(KeyTestResult.CouldNotVerify, result);
        Assert.Single(handler.Requests);
    }

    // ---- T23: corrupt settings and atomic save ----

    [Fact]
    public void T23_CorruptSettings_LoadDefaults_KeepBadCopy_NoThrow()
    {
        var store = new WeatherStorage(_dir, new FakeProtector());
        byte[] corrupt = Encoding.UTF8.GetBytes("{ \"units\": \"imperial\", <<garbage");
        File.WriteAllBytes(store.SettingsPath, corrupt);

        WeatherSettings loaded = store.LoadSettings();

        Assert.Equal("metric", loaded.Units);
        Assert.Equal(30, loaded.RefreshMinutes);
        Assert.Equal("auto", loaded.Language);
        Assert.Equal("short", loaded.TextMode);
        Assert.Equal(string.Empty, loaded.ApiKey);

        string[] bads = Directory.GetFiles(_dir, "*.bad");
        Assert.Single(bads);
        Assert.Equal(corrupt, File.ReadAllBytes(bads[0]));
    }

    [Fact]
    public void T23_AtomicSave_ReplacesExisting_LeavesNoTempFile()
    {
        var store = new WeatherStorage(_dir, new FakeProtector());
        store.SaveSettings(Settings());
        store.SaveSettings(Settings() with { Units = "metric" });

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.Single(Directory.GetFiles(_dir));
        Assert.Equal("metric", new WeatherStorage(_dir, new FakeProtector()).LoadSettings().Units);
    }

    // ---- T24: the dead units field is no longer persisted ----

    [Fact]
    public void T24_Save_WritesNoUnitsKey()
    {
        var store = new WeatherStorage(_dir, new FakeProtector());
        store.SaveSettings(Settings());

        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(store.SettingsPath));
        var names = new List<string>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            names.Add(prop.Name);
        }

        Assert.NotEmpty(names);
        Assert.DoesNotContain(names, n => string.Equals(n, "units", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("ApiKey", names);
        Assert.Equal(45, doc.RootElement.GetProperty("RefreshMinutes").GetInt32());
        Assert.Equal("cs", doc.RootElement.GetProperty("Language").GetString());
        Assert.Equal("localized", doc.RootElement.GetProperty("TextMode").GetString());
        Assert.Equal(50.08, doc.RootElement.GetProperty("Lat").GetDouble());
        Assert.Equal(14.42, doc.RootElement.GetProperty("Lon").GetDouble());
        Assert.Equal("Praha CZ", doc.RootElement.GetProperty("Label").GetString());
    }

    [Theory]
    [InlineData("Units", "imperial")]
    [InlineData("Units", "bogus")]
    [InlineData("units", "imperial")]
    [InlineData("Units", null)]
    public void T24_LegacyFileWithUnits_Loads_OtherFieldsPreserved(string unitsKey, string? unitsValue)
    {
        var store = new WeatherStorage(_dir, new FakeProtector());
        store.SaveSettings(Settings());

        // Inject the legacy units member into the saved file (any casing / value).
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(store.SettingsPath))!.AsObject();
        node.Remove("Units");
        node[unitsKey] = unitsValue is null ? null : System.Text.Json.Nodes.JsonValue.Create(unitsValue);
        File.WriteAllText(store.SettingsPath, node.ToJsonString(), Encoding.UTF8);

        WeatherSettings loaded = new WeatherStorage(_dir, new FakeProtector()).LoadSettings();

        Assert.Empty(Directory.GetFiles(_dir, "*.bad"));
        Assert.Equal(SentinelKey, loaded.ApiKey);
        Assert.Equal(45, loaded.RefreshMinutes);
        Assert.Equal("cs", loaded.Language);
        Assert.Equal("localized", loaded.TextMode);
        Assert.Equal(50.08, loaded.Lat);
        Assert.Equal(14.42, loaded.Lon);
        Assert.Equal("Praha CZ", loaded.Label);
    }

    // ---- T18: city search ----

    [Fact]
    public async Task T18_DirectSearch_UsesLocalNameForUiLanguage_AndCountry()
    {
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                """[{"name":"Prague","local_names":{"cs":"Praha"},"lat":50.08,"lon":14.42,"country":"CZ"}]"""),
        };

        IReadOnlyList<CityChoice> hits = await new CitySearch(handler, HexKey32).SearchAsync("Prague", "cs", CancellationToken.None);

        Assert.Single(hits);
        Assert.Equal("Praha CZ", hits[0].Label);
        Assert.Equal(50.08, hits[0].Lat, 6);
        Assert.Equal(14.42, hits[0].Lon, 6);
        Assert.Equal("50.0800_14.4200", hits[0].LocationId);
        Assert.Single(handler.Requests);
        Assert.Contains("/geo/1.0/direct", handler.Requests[0].AbsolutePath);
        Assert.Contains("limit=5", handler.Requests[0].Query);
    }

    [Fact]
    public async Task T18_StateIsIncludedInLabel()
    {
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                """[{"name":"Prague","local_names":{"cs":"Praha"},"state":"Hlavni mesto Praha","lat":50.08,"lon":14.42,"country":"CZ"}]"""),
        };

        IReadOnlyList<CityChoice> hits = await new CitySearch(handler, HexKey32).SearchAsync("Prague", "cs", CancellationToken.None);

        Assert.Single(hits);
        Assert.StartsWith("Praha", hits[0].Label);
        Assert.Contains("Hlavni mesto Praha", hits[0].Label);
        Assert.EndsWith("CZ", hits[0].Label);
    }

    [Fact]
    public async Task T18_DuplicateLabels_GetSuffix_2_and_3()
    {
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                """[{"name":"Springfield","lat":39.80,"lon":-89.64,"country":"US"},{"name":"Springfield","lat":37.21,"lon":-93.29,"country":"US"},{"name":"Springfield","lat":42.10,"lon":-72.59,"country":"US"}]"""),
        };

        IReadOnlyList<CityChoice> hits = await new CitySearch(handler, HexKey32).SearchAsync("Springfield", "en", CancellationToken.None);

        Assert.Equal(3, hits.Count);
        Assert.DoesNotContain(" (2)", hits[0].Label);
        Assert.Equal(hits[0].Label + " (2)", hits[1].Label);
        Assert.Equal(hits[0].Label + " (3)", hits[2].Label);
    }

    [Fact]
    public async Task T18_Labels_HaveNoCommasQuotesOrBackslashes()
    {
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK,
                """[{"name":"Foo, \"Bar\"\\Baz","lat":50.0,"lon":14.0,"country":"CZ"}]"""),
        };

        IReadOnlyList<CityChoice> hits = await new CitySearch(handler, HexKey32).SearchAsync("Foo", "en", CancellationToken.None);

        Assert.Single(hits);
        Assert.Contains("Foo", hits[0].Label);
        Assert.DoesNotContain(",", hits[0].Label);
        Assert.DoesNotContain("\"", hits[0].Label);
        Assert.DoesNotContain("\\", hits[0].Label);
    }

    [Fact]
    public async Task T18_TypedCoordinates_UseReverseNameOnly_AndKeepTypedPoint()
    {
        var handler = new FakeHandler
        {
            Respond = _ => Json(HttpStatusCode.OK, """[{"name":"Prague","country":"CZ"}]"""),
        };

        IReadOnlyList<CityChoice> hits = await new CitySearch(handler, HexKey32).SearchAsync("50.08 14.42", "cs", CancellationToken.None);

        Assert.Single(hits);
        Assert.Equal("50.0800_14.4200", hits[0].LocationId);
        Assert.Equal(50.08, hits[0].Lat, 6);
        Assert.Equal(14.42, hits[0].Lon, 6);
        Assert.Contains("Prague", hits[0].Label);
        Assert.Single(handler.Requests);
        Assert.Contains("/geo/1.0/reverse", handler.Requests[0].AbsolutePath);
        Assert.Contains("lat=50.08", handler.Requests[0].Query);
        Assert.Contains("lon=14.42", handler.Requests[0].Query);
    }

    [Fact]
    public async Task T18_TypedCoordinates_EmptyReverse_LabelledWithCoordinates()
    {
        var handler = new FakeHandler { Respond = _ => Json(HttpStatusCode.OK, "[]") };

        IReadOnlyList<CityChoice> hits = await new CitySearch(handler, HexKey32).SearchAsync("50.08 14.42", "en", CancellationToken.None);

        Assert.Single(hits);
        Assert.Equal("50.08 14.42", hits[0].Label);
        Assert.Equal("50.0800_14.4200", hits[0].LocationId);
    }

    [Fact]
    public async Task T18_LatitudeOutOfRange_TreatedAsNameQuery()
    {
        var handler = new FakeHandler { Respond = _ => Json(HttpStatusCode.OK, "[]") };

        await new CitySearch(handler, HexKey32).SearchAsync("91 14.42", "en", CancellationToken.None);

        Assert.Single(handler.Requests);
        Assert.Contains("/geo/1.0/direct", handler.Requests[0].AbsolutePath);
        Assert.DoesNotContain("/reverse", handler.Requests[0].AbsolutePath);
        Assert.Contains("q=", handler.Requests[0].Query);
    }

    // ---- helpers ----

    private static WeatherSettings Settings() =>
        new(SentinelKey, "metric", 45, "cs", "localized", 50.08, 14.42, "Praha CZ");

    private static WeatherReading Reading() =>
        new(WeatherState.Ok, 21, 21, 20, 23, 55, 3.6, "SW", 3, 801, "Partly Cloudy", "wx-partly", "Prague CZ");

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static IEnumerable<byte[]> KeyEncodings(string key) => new[]
    {
        Encoding.UTF8.GetBytes(key),
        Encoding.UTF8.GetBytes(System.Convert.ToBase64String(Encoding.UTF8.GetBytes(key))),
        Encoding.Unicode.GetBytes(key),
    };

    private static bool ContainsBytes(byte[] haystack, byte[] needle) =>
        haystack.AsSpan().IndexOf(needle.AsSpan()) >= 0;

    private void AssertNoFileContainsKey(string secret)
    {
        string[] files = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            byte[] bytes = File.ReadAllBytes(file);
            foreach (byte[] needle in KeyEncodings(secret))
            {
                Assert.False(ContainsBytes(bytes, needle), $"key bytes found in {Path.GetFileName(file)}");
            }
        }
    }

    private sealed class FakeProtector : ISecretProtector
    {
        public bool FailUnprotect { get; set; }

        // Reversible fake DPAPI: XOR with a constant. Not secure; only proves the key is not written as plain bytes.
        public byte[] Protect(byte[] plain)
        {
            var output = new byte[plain.Length];
            for (int i = 0; i < plain.Length; i++) output[i] = (byte)(plain[i] ^ 0x5A);
            return output;
        }

        public byte[] Unprotect(byte[] cipher)
        {
            if (FailUnprotect) throw new CryptographicException("fake DPAPI: cannot decrypt");
            return Protect(cipher);
        }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
            _ => Json(HttpStatusCode.OK, "[]");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            try
            {
                return Task.FromResult(Respond(request));
            }
            catch (Exception e)
            {
                return Task.FromException<HttpResponseMessage>(e);
            }
        }
    }
}
