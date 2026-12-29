// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace OpenTurzx.Core.Fps;

// Lightweight opt-in ETW FPS diagnostic logger. Zero overhead unless %APPDATA%\OpenTURZX\fps-diag.flag exists.
public static class FpsDiag
{
    private static readonly string FlagPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX", "fps-diag.flag");
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX", "logs", "fps-diag.log");

    private static volatile bool _enabled;
    private static long _lastCheckMs;
    private static long _lastFlushMs;
    private static readonly ConcurrentDictionary<string, int> _rawCounts = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, int> _mappedCounts = new(StringComparer.Ordinal);
    private static long _rx;
    private static long _acc;
    private static long _mapped;

    public static bool Enabled
    {
        get
        {
            long now = Environment.TickCount64;
            if (now - Volatile.Read(ref _lastCheckMs) > 2000)
            {
                Volatile.Write(ref _lastCheckMs, now);
                _enabled = File.Exists(FlagPath);
            }
            return _enabled;
        }
    }

    public static void NoteRaw(string provider, int id, int pid, bool wanted)
    {
        if (!Enabled) return;
        Interlocked.Increment(ref _rx);
        if (wanted) Interlocked.Increment(ref _acc);
        // Track top event signatures (short provider name + id + pid)
        string p = provider.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase)
            ? provider["Microsoft-Windows-".Length..] : provider;
        if (_rawCounts.Count < 128)
            _rawCounts.AddOrUpdate($"{p}:{id}(p{pid})", 1, static (_, c) => c + 1);
    }

    public static void NoteMapped(PresentLayer layer, RawPresentKind kind, int pid)
    {
        if (!Enabled) return;
        Interlocked.Increment(ref _mapped);
        if (_mappedCounts.Count < 64)
            _mappedCounts.AddOrUpdate($"{layer}.{kind}(p{pid})", 1, static (_, c) => c + 1);
    }

    public static void NoteRead(int reqPid, double? fps, string state, string pidSummary)
    {
        if (!Enabled) return;
        long now = Environment.TickCount64;
        long prev = Volatile.Read(ref _lastFlushMs);
        if (now - prev < 900) return;
        if (Interlocked.CompareExchange(ref _lastFlushMs, now, prev) != prev) return;

        long rx = Interlocked.Exchange(ref _rx, 0);
        long acc = Interlocked.Exchange(ref _acc, 0);
        long map = Interlocked.Exchange(ref _mapped, 0);
        var topRaw = _rawCounts.ToArray().OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key}={kv.Value}");
        var topMap = _mappedCounts.ToArray().OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key}={kv.Value}");
        _rawCounts.Clear();
        _mappedCounts.Clear();

        var line = $"{DateTime.UtcNow:HH:mm:ss.fff} reqPid={reqPid} fps={(fps?.ToString("0.0") ?? "null")} st={state} | rx={rx} acc={acc} map={map} | raw=[{string.Join(", ", topRaw)}] | map=[{string.Join(", ", topMap)}] | {pidSummary}\n";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, line, Encoding.UTF8);
        }
        catch { }
    }
}
