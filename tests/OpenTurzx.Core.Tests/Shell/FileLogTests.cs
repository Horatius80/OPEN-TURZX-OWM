// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using OpenTurzx.Core.Logging;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 6.3 file logger facts. Targets the existing Logging.RollingLog seam (no parallel logger).
// Temp dir + fake clock only; never touches real %APPDATA%; headless.
public sealed class FileLogTests : IDisposable
{
    private static readonly Regex LineShape = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z (DEBUG|INFO|WARN|ERROR) \S+ .+$",
        RegexOptions.Compiled);

    private readonly string _dir;

    public FileLogTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-filelog-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private RollingLog Open(Func<DateTimeOffset> clock, long maxBytes = 10L * 1024 * 1024) =>
        new(new RollingLogOptions { Directory = _dir, Clock = clock, MaxFileBytes = maxBytes });

    private string[] AllLinesOnDay(string yyyymmdd) =>
        Directory.GetFiles(_dir, $"app-{yyyymmdd}*.log")
            .SelectMany(File.ReadAllLines)
            .Where(l => l.Length > 0)
            .ToArray();

    [Fact]
    public void FileNameUsesUtcDate_Utf8NoBom_LineIsUtcIsoLevelComponentMessage()
    {
        // 2026-11-13 23:30 at UTC-2 is 2026-11-14 01:30 UTC: the file must be the UTC day.
        var local = new DateTimeOffset(2026, 11, 13, 23, 30, 0, TimeSpan.FromHours(-2));
        using (var log = Open(() => local))
            log.Write(LogLevel.Info, "shell", "zdravím ✓ 日本");

        string path = Path.Combine(_dir, "app-20261114.log");
        Assert.True(File.Exists(path), "file name must use the UTC date");

        byte[] bytes = File.ReadAllBytes(path);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "no UTF-8 BOM");

        string line = File.ReadAllText(path, Encoding.UTF8).TrimEnd('\n');
        Assert.StartsWith("2026-11-14T01:30:00.000Z INFO shell ", line);
        Assert.Contains("zdravím ✓ 日本", line);
        Assert.True(LineShape.IsMatch(line), $"line shape mismatch: {line}");
    }

    [Fact]
    public void DayRollover_OpensNewFileForNewUtcDay()
    {
        var now = new DateTimeOffset(2026, 11, 13, 23, 59, 0, TimeSpan.Zero);
        using var log = Open(() => now);

        log.Write(LogLevel.Info, "t", "day one");
        now = now.AddMinutes(2);
        log.Write(LogLevel.Info, "t", "day two");

        string dayOne = File.ReadAllText(Path.Combine(_dir, "app-20261113.log"));
        string dayTwo = File.ReadAllText(Path.Combine(_dir, "app-20261114.log"));
        Assert.Contains("day one", dayOne);
        Assert.DoesNotContain("day two", dayOne);
        Assert.Contains("day two", dayTwo);
    }

    [Fact]
    public void SizeCap_RollsToNumberedSuffixFiles()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        string message = new string('m', 150);
        using (var log = Open(() => now, maxBytes: 1000))
            for (int i = 0; i < 20; i++) log.Write(LogLevel.Info, "t", $"{i:D2} {message}");

        Assert.True(File.Exists(Path.Combine(_dir, "app-20261113.log")), "base file");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261113.1.log")), "suffix .1");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261113.2.log")), "suffix .2");
        foreach (string f in Directory.GetFiles(_dir, "app-20261113*.log"))
            Assert.True(new FileInfo(f).Length <= 1000, $"file over cap: {Path.GetFileName(f)}");
        Assert.Equal(20, AllLinesOnDay("20261113").Length);
    }

    [Fact]
    public void Retention_TrimmedAtStart_KeepsSevenDaysOnly()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "app-20261105.log"), "old\n");
        File.WriteAllText(Path.Combine(_dir, "app-20261107.log"), "kept\n");

        using var log = Open(() => new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero));

        Assert.False(File.Exists(Path.Combine(_dir, "app-20261105.log")), "8+ days old must be trimmed at start");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261107.log")), "6 days old must be kept");
    }

    [Fact]
    public void Retention_TrimmedAfterRollover()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using var log = Open(() => now);
        File.WriteAllText(Path.Combine(_dir, "app-20261106.log"), "old\n");
        File.WriteAllText(Path.Combine(_dir, "app-20261108.log"), "kept\n");

        now = new DateTimeOffset(2026, 11, 14, 0, 5, 0, TimeSpan.Zero);
        log.Write(LogLevel.Info, "t", "rolled over");

        Assert.True(File.Exists(Path.Combine(_dir, "app-20261114.log")), "new day file");
        Assert.False(File.Exists(Path.Combine(_dir, "app-20261106.log")), "8 days old at rollover must be trimmed");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261108.log")), "6 days old must be kept");
    }

    [Fact]
    public void Retention_MaxThirtyFilesTrimmedAtStart()
    {
        Directory.CreateDirectory(_dir);
        var baseTime = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        for (int i = 1; i <= 35; i++)
        {
            string path = Path.Combine(_dir, $"app-20261113.{i:D2}.log");
            File.WriteAllText(path, "x\n");
            File.SetLastWriteTimeUtc(path, baseTime.UtcDateTime.AddMinutes(i));
        }

        using var log = Open(() => baseTime);

        Assert.Equal(30, Directory.GetFiles(_dir, "app-*").Length);
        Assert.False(File.Exists(Path.Combine(_dir, "app-20261113.01.log")), "oldest file must be trimmed");
        Assert.True(File.Exists(Path.Combine(_dir, "app-20261113.35.log")), "newest file must be kept");
    }

    [Fact]
    public void Redaction_UrlQueryStringNeverWrittenToFile()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using (var log = Open(() => now))
            log.Write(LogLevel.Debug, "weather",
                "GET https://api.openweathermap.org/data/2.5/weather?lat=50.1&lon=14.4&appid=SECRETQ -> 401");

        string text = File.ReadAllText(Path.Combine(_dir, "app-20261113.log"));
        Assert.Contains("https://api.openweathermap.org/data/2.5/weather", text);
        Assert.DoesNotContain("?lat=", text);
        Assert.DoesNotContain("appid", text);
        Assert.DoesNotContain("SECRETQ", text);
    }

    [Fact]
    public void Redaction_SerialKeepsLastFourCharactersOnly()
    {
        string masked = Redactor.Serial("A&1A2ADB59&0&2");

        Assert.EndsWith("&0&2", masked);
        Assert.DoesNotContain("A&1A2ADB5", masked);
        Assert.DoesNotContain("2ADB59", masked);
    }

    [Fact]
    public async Task ConcurrentWriters_FourThreads_NoInterleavedLines()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        string pad = new string('p', 200);
        using (var log = Open(() => now))
        {
            var tasks = Enumerable.Range(0, 4).Select(t => Task.Run(() =>
            {
                for (int i = 0; i < 250; i++)
                    log.Write(LogLevel.Info, $"w{t}", $"thread {t} seq {i} {pad}");
            })).ToArray();
            await Task.WhenAll(tasks);
        }

        string[] lines = AllLinesOnDay("20261113");
        Assert.Equal(1000, lines.Length);
        Assert.All(lines, l => Assert.True(LineShape.IsMatch(l), $"interleaved or malformed: {l[..Math.Min(80, l.Length)]}"));
        Assert.All(lines, l => Assert.EndsWith(pad, l));
    }

    [Fact]
    public void IoFailure_WriteNeverThrows()
    {
        // Block today's file path with a directory so the append open fails (no ACL change needed).
        Directory.CreateDirectory(Path.Combine(_dir, "app-20261113.log"));
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using var log = Open(() => now);

        Exception? blocked = Record.Exception(() => log.Write(LogLevel.Error, "shell", "write into blocked path"));
        Assert.Null(blocked);

        // Logger must keep working on the next UTC day.
        now = new DateTimeOffset(2026, 11, 14, 12, 0, 0, TimeSpan.Zero);
        Exception? nextDay = Record.Exception(() => log.Write(LogLevel.Info, "shell", "next day"));
        Assert.Null(nextDay);
        Assert.Contains("next day", File.ReadAllText(Path.Combine(_dir, "app-20261114.log")));
    }

    // S08 6.3 / logging.level: MinLevel drops lower-severity lines before they reach the file.
    [Fact]
    public void MinLevelInfo_DropsDebugLines_KeepsInfoAndWarn()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using (var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => now, MinLevel = LogLevel.Info }))
        {
            log.Write(LogLevel.Debug, "t", "debug-probe");
            log.Write(LogLevel.Info, "t", "info-probe");
            log.Write(LogLevel.Warn, "t", "warn-probe");
        }

        string text = File.ReadAllText(Path.Combine(_dir, "app-20261113.log"));
        Assert.DoesNotContain("debug-probe", text);
        Assert.Contains("info-probe", text);
        Assert.Contains("warn-probe", text);
    }

    [Fact]
    public void MinLevelError_KeepsOnlyErrorLines()
    {
        var now = new DateTimeOffset(2026, 11, 13, 12, 0, 0, TimeSpan.Zero);
        using (var log = new RollingLog(new RollingLogOptions { Directory = _dir, Clock = () => now, MinLevel = LogLevel.Error }))
        {
            log.Write(LogLevel.Info, "t", "info-probe");
            log.Write(LogLevel.Warn, "t", "warn-probe");
            log.Write(LogLevel.Error, "t", "error-probe");
        }

        string text = File.ReadAllText(Path.Combine(_dir, "app-20261113.log"));
        Assert.DoesNotContain("info-probe", text);
        Assert.DoesNotContain("warn-probe", text);
        Assert.Contains("error-probe", text);
    }
}
