// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace OpenTurzx.Core.Settings;

// Dotted-path view over settings.json (S08 sec 4.2). Unknown keys stay in the JsonObject root.
public sealed class SettingsModel
{
    internal JsonObject Root { get; set; } = new();

    // Dirty hook: invoked with the dotted path on every Set (SettingsStore merge-on-save).
    internal Action<string>? Changed { get; set; }

    public JsonNode? Get(string path) => Resolve(Root, path);

    // Pure dotted-path walk (shared with read-only readers that must not use SettingsStore).
    public static JsonNode? Resolve(JsonNode? root, string path)
    {
        JsonNode? cur = root;
        foreach (string part in path.Split('.'))
        {
            if (cur is not JsonObject o || !o.TryGetPropertyValue(part, out cur)) return null;
        }
        return cur;
    }

    public void Set(string path, JsonNode? value)
    {
        string[] parts = path.Split('.');
        JsonObject cur = Root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (cur[parts[i]] is not JsonObject next)
            {
                next = new JsonObject();
                cur[parts[i]] = next;
            }
            cur = next;
        }
        cur[parts[^1]] = value?.DeepClone();
        Changed?.Invoke(path);
    }
}

// Window geometry in DIP (S08 sec 4.2.1).
public readonly record struct WindowRect(int X, int Y, int Width, int Height);

// Monitor work area in DIP; fake monitor lists in tests use this type.
public readonly record struct MonitorInfo(WindowRect WorkArea, bool IsPrimary);

public static class WindowGeometry
{
    private const int MinW = 960, MinH = 600, TitleW = 120, TitleH = 80;

    // Returns the rectangle to apply on start (S08 sec 4.2.1).
    public static WindowRect Clamp(WindowRect saved, IReadOnlyList<MonitorInfo> monitors)
    {
        if (monitors.Count == 0) return saved;
        MonitorInfo primary = monitors.FirstOrDefault(m => m.IsPrimary);
        if (primary.WorkArea.Width == 0) primary = monitors[0];

        bool fits = monitors.Any(m => saved.Width <= m.WorkArea.Width && saved.Height <= m.WorkArea.Height);
        bool titleVisible = monitors.Any(m => IntersectW(saved, m.WorkArea) >= TitleW && IntersectH(saved, m.WorkArea) >= TitleH);
        if (titleVisible && fits) return saved;

        WindowRect wa = primary.WorkArea;
        int w = Math.Min(Math.Max(MinW, saved.Width), wa.Width);
        int h = Math.Min(Math.Max(MinH, saved.Height), wa.Height);
        return new WindowRect(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - h) / 2, w, h);
    }

    private static int IntersectW(WindowRect r, WindowRect m)
        => Math.Max(0, Math.Min(r.X + r.Width, m.X + m.Width) - Math.Max(r.X, m.X));

    // Only the title bar strip (top TitleH rows of the window) must intersect.
    private static int IntersectH(WindowRect r, WindowRect m)
        => Math.Max(0, Math.Min(r.Y + TitleH, m.Y + m.Height) - Math.Max(r.Y, m.Y));
}
