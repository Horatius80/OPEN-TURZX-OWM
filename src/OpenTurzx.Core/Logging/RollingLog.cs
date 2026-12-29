// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenTurzx.Core.Logging;

public enum LogLevel { Debug, Info, Warn, Error }

public sealed class RollingLogOptions
{
    public string Directory { get; init; } = "";
    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;
    public long MaxFileBytes { get; init; } = 10L * 1024 * 1024;
    public int RetentionDays { get; init; } = 7;
    public int MaxFiles { get; init; } = 30;
    // S08 6.3 logging.level: records below MinLevel are dropped (RED stub, not consumed yet).
    public LogLevel MinLevel { get; init; } = LogLevel.Debug;
    public string? SecretValue { get; init; }
}

// S08 sec 6.3. File app-YYYYMMDD.log per UTC day; size rollover to app-YYYYMMDD.N.log (N = 1, 2, ...).
// Every write passes through the Redactor.
public sealed class RollingLog : IDisposable
{
    private static readonly Regex DatePart = new(@"^app-(?<d>\d{8})(\.\d+)?\.log$", RegexOptions.Compiled);
    private readonly RollingLogOptions _o;
    private readonly object _gate = new();
    private string? _day;
    private int _index;
    private long _size;
    private bool _disposed;

    public RollingLog(RollingLogOptions options)
    {
        _o = options ?? throw new ArgumentNullException(nameof(options));
        System.IO.Directory.CreateDirectory(_o.Directory);
        Trim();
    }

    public void Write(LogLevel level, string component, string message)
    {
        if (level < _o.MinLevel) return;
        lock (_gate)
        {
            if (_disposed) return;
            try { WriteCore(level, component, message); }
            catch (Exception) { /* logging must never throw */ }
        }
    }

    private void WriteCore(LogLevel level, string component, string message)
    {
        {
            DateTimeOffset now = _o.Clock().ToUniversalTime();
            string line = now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                + " " + level.ToString().ToUpperInvariant()
                + " " + Redactor.Redact(component ?? "", _o.SecretValue)
                + " " + Redactor.Redact(message ?? "", _o.SecretValue).Replace('\r', ' ').Replace('\n', ' ')
                + "\n";
            byte[] bytes = new UTF8Encoding(false).GetBytes(line);

            string day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            bool rolled = false;
            if (day != _day)
            {
                _day = day;
                _index = 0;
                _size = SizeOf(PathFor(day, 0));
                rolled = true;
            }
            if (_size > 0 && _size + bytes.Length > _o.MaxFileBytes)
            {
                do { _index++; } while (SizeOf(PathFor(day, _index)) > 0 && SizeOf(PathFor(day, _index)) + bytes.Length > _o.MaxFileBytes);
                _size = SizeOf(PathFor(day, _index));
                rolled = true;
            }
            if (rolled) TrimCore(now);
            using (var fs = new FileStream(PathFor(day, _index), FileMode.Append, FileAccess.Write, FileShare.Read))
                fs.Write(bytes, 0, bytes.Length);
            _size += bytes.Length;
        }
    }

    // Trim by retention days and MaxFiles (oldest first).
    public void Trim()
    {
        lock (_gate) TrimCore(_o.Clock().ToUniversalTime());
    }

    public void Dispose()
    {
        lock (_gate) _disposed = true;
    }

    private static long SizeOf(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    private string PathFor(string day, int index) =>
        Path.Combine(_o.Directory, index == 0 ? $"app-{day}.log" : $"app-{day}.{index}.log");

    private void TrimCore(DateTimeOffset now)
    {
        if (!System.IO.Directory.Exists(_o.Directory)) return;
        DateTime cutoff = now.UtcDateTime.Date.AddDays(-_o.RetentionDays);
        foreach (string f in System.IO.Directory.GetFiles(_o.Directory, "app-*.log"))
        {
            Match m = DatePart.Match(Path.GetFileName(f));
            if (m.Success
                && DateTime.TryParseExact(m.Groups["d"].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d)
                && d <= cutoff)
                TryDelete(f);
        }
        var rest = System.IO.Directory.GetFiles(_o.Directory, "app-*")
            .Select(f => new FileInfo(f)).OrderBy(i => i.LastWriteTimeUtc).ThenBy(i => i.Name, StringComparer.Ordinal).ToList();
        for (int i = 0; i < rest.Count - _o.MaxFiles; i++) TryDelete(rest[i].FullName);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

// Redacting formatter (sec 6.3).
public static class Redactor
{
    private static readonly Regex UrlQuery = new(@"(?<base>[A-Za-z][A-Za-z0-9+.\-]*://[^\s?#]*)\?\S*", RegexOptions.Compiled | RegexOptions.NonBacktracking);

    // Removes the secret value and any URL query string.
    public static string Redact(string text, string? secret)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        string r = UrlQuery.Replace(text, "${base}");
        if (!string.IsNullOrEmpty(secret))
        {
            r = r.Replace(secret, "***", StringComparison.Ordinal);
            string esc = Uri.EscapeDataString(secret);
            if (esc != secret) r = r.Replace(esc, "***", StringComparison.Ordinal);
        }
        return r;
    }

    // Full serial never logged: keep last 4 characters only.
    public static string Serial(string serial)
    {
        string s = serial ?? "";
        return s.Length <= 4 ? "****" : "****" + s[^4..];
    }
}
