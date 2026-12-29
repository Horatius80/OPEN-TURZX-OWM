// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OpenTurzx.Core.Shell;

public sealed record EditorDeviceEntry(string Id, string Name, int Width, int Height);

/// <summary>D2: single-instance mutex and pipe names scoped per target device.</summary>
public static class EditorInstanceKey
{
    public static string SanitizeDevice(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return "default";
        Span<char> buf = stackalloc char[Math.Min(deviceId.Length, 48)];
        int n = 0;
        foreach (char c in deviceId)
        {
            if (n >= buf.Length) break;
            buf[n++] = char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_';
        }
        return n == 0 ? "default" : new string(buf[..n]);
    }

    public static string MutexName(string? deviceId, string suffix = "") =>
        $@"Local\OpenTURZX.Editor.{SanitizeDevice(deviceId)}{suffix}";

    public static string PipeName(string? deviceId, string suffix = "") =>
        $"{SingleInstance.BuildPipeName()}.Editor.{SanitizeDevice(deviceId)}{suffix}";
}

/// <summary>D3: serializes and resolves target devices for standalone editor mode.</summary>
public static class EditorDeviceList
{
    public static string Serialize(IReadOnlyList<EditorDeviceEntry> devices) =>
        JsonSerializer.Serialize(devices);

    public static IReadOnlyList<EditorDeviceEntry> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<EditorDeviceEntry>();
        try
        {
            return JsonSerializer.Deserialize<List<EditorDeviceEntry>>(json) ?? new List<EditorDeviceEntry>();
        }
        catch (JsonException)
        {
            return Array.Empty<EditorDeviceEntry>();
        }
    }

    public static EditorDeviceEntry? FindTarget(IReadOnlyList<EditorDeviceEntry> devices, string? deviceId)
    {
        if (devices.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(deviceId))
        {
            var match = devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }
        return devices[0];
    }
}

/// <summary>D6: watches the parent main-app process and notifies when it exits.</summary>
public sealed class ParentProcessMonitor : IDisposable
{
    private readonly CancellationTokenSource _cts = new();

    public ParentProcessMonitor(int parentPid, Action onParentExited, Func<int, bool>? isProcessAlive = null, TimeSpan? pollInterval = null)
    {
        if (parentPid <= 0) return;
        var probe = isProcessAlive ?? DefaultIsAlive;
        var delay = pollInterval ?? TimeSpan.FromMilliseconds(500);
        _ = Task.Run(async () =>
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    if (!probe(parentPid))
                    {
                        onParentExited();
                        return;
                    }
                    await Task.Delay(delay, _cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
        }, _cts.Token);
    }

    private static bool DefaultIsAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public void Dispose() => _cts.Cancel();
}
