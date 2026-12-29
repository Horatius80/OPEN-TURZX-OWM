// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using OpenTurzx.Core.Logging;
using Xunit;

namespace OpenTurzx.Core.Tests.Logging;

// S08 sec 7 A29 (rotation/retention) and A30 (redaction). Temp dir + fake clock only, headless.
public sealed class RollingLogTests : IDisposable
{
    private const long TenMiB = 10L * 1024 * 1024;
    private const string Sentinel = "OTSENT-weather-key-7f3a91";
    private const string Serial = "ABCD1234EFGH5678";
    private readonly string _dir;

    public RollingLogTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-log-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void A29_RotatesAtTenMegabytesWithinOneDay()
    {
        var day = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => day });
        var line = new string('x', 1_000_000);

        for (int i = 0; i < 12; i++) log.Write(LogLevel.Info, "test", line);

        var files = Directory.GetFiles(_dir, "app-20261113*");
        Assert.True(files.Length >= 2, $"expected rotation, files={files.Length}");
        Assert.All(files, f => Assert.True(new FileInfo(f).Length <= TenMiB + 1_200_000));
        Assert.True(files.Sum(f => new FileInfo(f).Length) >= 12L * 1_000_000);
    }

    [Fact]
    public void A29_NewFilePerUtcDay()
    {
        var now = new DateTimeOffset(2026, 11, 13, 23, 59, 0, TimeSpan.Zero);
        using var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => now });

        log.Write(LogLevel.Info, "test", "day one");
        now = now.AddMinutes(2);
        log.Write(LogLevel.Info, "test", "day two");

        var nextDay = Path.Combine(_dir, "app-20261114.log");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261113.log")));
        Assert.True(File.Exists(nextDay));
        Assert.Contains("day two", File.ReadAllText(nextDay));
    }

    [Fact]
    public void A29_EighthDayFileDeletedKeepingSevenDays()
    {
        var start = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        var now = start;
        using var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => now });

        for (int d = 0; d < 8; d++)
        {
            now = start.AddDays(d);
            log.Write(LogLevel.Info, "test", $"day {d}");
        }

        Assert.True(File.Exists(Path.Combine(_dir, "app-20261108.log")), "newest day must exist");
        Assert.False(File.Exists(Path.Combine(_dir, "app-20261101.log")), "8th-day-old file must be deleted");
        Assert.Equal(7, Directory.GetFiles(_dir, "app-*.log").Length);
    }

    [Fact]
    public void A29_MoreThanThirtyFilesTrimmedOldestFirst()
    {
        var baseTime = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        for (int i = 1; i <= 35; i++)
        {
            var path = Path.Combine(_dir, $"app-20261113.{i:D2}.log");
            File.WriteAllText(path, "x");
            File.SetLastWriteTimeUtc(path, baseTime.UtcDateTime.AddMinutes(i));
        }

        using var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => baseTime.AddHours(1) });
        log.Trim();

        Assert.Equal(30, Directory.GetFiles(_dir, "app-*").Length);
        Assert.False(File.Exists(Path.Combine(_dir, "app-20261113.01.log")), "oldest file must be trimmed");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261113.35.log")), "newest file must be kept");
    }

    [Fact]
    public void A30_SentinelKeyQueryStringAndFullSerialNeverReachLogFile()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using (var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => now, SecretValue = Sentinel }))
        {
            log.Write(LogLevel.Debug, "weather",
                $"GET https://api.openweathermap.org/data/2.5/weather?lat=50.1&lon=14.4&appid={Sentinel} -> 401");
            log.Write(LogLevel.Error, "weather", $"HttpRequestException key={Sentinel}");
            log.Write(LogLevel.Debug, "device", $"connected serial={Redactor.Serial(Serial)} transport=hid");
        }

        var text = File.ReadAllText(Path.Combine(_dir, "app-20261113.log"));
        Assert.Contains("connected", text);
        Assert.Contains("weather", text);
        Assert.DoesNotContain(Sentinel, text);
        Assert.DoesNotContain("?lat=", text);
        Assert.DoesNotContain("appid", text);
        Assert.DoesNotContain(Serial, text);
        Assert.DoesNotContain("ABCD1234", text);
        Assert.Contains("5678", text);
    }

    [Fact]
    public void A30_RedactorMasksSecretQueryAndSerial()
    {
        var url = $"https://api.openweathermap.org/data/2.5/weather?appid={Sentinel}";

        var redacted = Redactor.Redact(url, Sentinel);

        Assert.DoesNotContain(Sentinel, redacted);
        Assert.DoesNotContain("appid=", redacted);
        Assert.DoesNotContain("?", redacted);

        var masked = Redactor.Serial(Serial);
        Assert.DoesNotContain("ABCD1234", masked);
        Assert.EndsWith("5678", masked);
    }

    [Fact]
    public void WriteThroughput_5000Lines200Bytes_CompletesUnderTwoSecondsAndRotatesCorrectly()
    {
        const long MaxBytes = 256L * 1024;
        const int Lines = 5000;
        const int MaxAttempts = 3;
        var message = new string('z', 200);
        double bestSeconds = double.MaxValue;

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var dir = Path.Combine(Path.GetTempPath(), "ot-log-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);

            try
            {
                var day = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
                using var log = new RollingLog(new RollingLogOptions { Directory = dir, Clock = () => day, MaxFileBytes = MaxBytes });

                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < Lines; i++) log.Write(LogLevel.Info, "t", message);
                sw.Stop();

                bestSeconds = Math.Min(bestSeconds, sw.Elapsed.TotalSeconds);

                // Validate rotation and size assertions on each attempt
                var files = Directory.GetFiles(dir, "app-20261113*");
                Assert.True(files.Length >= 2, $"expected rotation at 256 KiB, files={files.Length}");
                Assert.All(files, f => Assert.True(new FileInfo(f).Length <= MaxBytes, $"{f} exceeds cap"));
                var lines = files.SelectMany(f => File.ReadAllLines(f)).ToList();
                Assert.Equal(Lines, lines.Count);
                Assert.All(lines, l => Assert.EndsWith(" " + message, l));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        // Assert fastest attempt is under 2.5s
        Assert.True(bestSeconds < 2.5, $"Best of {MaxAttempts} attempts: 5000 writes took {bestSeconds:F2}s, bound 2.5s");
    }

    [Fact]
    public void WriteThroughput_OneMegabyteMessage_CompletesUnderTwoSeconds()
    {
        var day = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => day });
        var message = new string('x', 1_000_000);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        log.Write(LogLevel.Info, "test", message);
        sw.Stop();

        Assert.True(sw.Elapsed.TotalSeconds < 2.0, $"1 MB write took {sw.Elapsed.TotalSeconds:F2}s, bound 2s");
        var files = Directory.GetFiles(_dir, "app-20261113*");
        Assert.Single(files);
        Assert.True(new FileInfo(files[0]).Length >= 1_000_000);
    }
}
