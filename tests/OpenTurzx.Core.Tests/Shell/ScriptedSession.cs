// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Weather;

namespace OpenTurzx.Core.Shell;

internal sealed class ScriptedSessionOptions
{
    public string SettingsDir { get; init; } = "";
    public string WeatherKey { get; init; } = "";
    public bool UpdateCheckEnabled { get; init; }
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;
    public Version AppVersion { get; init; } = new(1, 0, 0);
}

// Test-only headless session (sec 7 A26): start, weather refresh if key set, update check if enabled,
// 24 h clock jump (second automatic check), exit. All HTTP goes through the transport given.
internal static class ScriptedSession
{
    private sealed class MonoClock : ITimeSource
    {
        public long MonotonicMs { get; set; }
    }

    private sealed class NullLog : IWeatherLog
    {
        public void Write(string line) { }
    }

    public static async Task RunAsync(ScriptedSessionOptions options, HttpMessageHandler transport, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(options.SettingsDir);
        var clock = new MonoClock();

        if (!string.IsNullOrWhiteSpace(options.WeatherKey))
        {
            var settings = new WeatherSettings(options.WeatherKey, "metric", 10, "en", "short", 50.08, 14.42, "Test");
            var svc = new WeatherService(settings, transport, clock, new NullLog()) { Demand = true };
            svc.Tick();
        }

        if (options.UpdateCheckEnabled)
        {
            DateTimeOffset now = options.Clock();
            using var http = NetworkPolicy.CreateClient(transport, options.AppVersion, updateChecksEnabled: true, disposeTransport: false);
            var checker = new UpdateChecker(http, () => now, options.AppVersion, options.SettingsDir);
            await checker.CheckAsync(automatic: true, cancellationToken);
            now = now.AddHours(25);
            await checker.CheckAsync(automatic: true, cancellationToken);
        }
    }
}
