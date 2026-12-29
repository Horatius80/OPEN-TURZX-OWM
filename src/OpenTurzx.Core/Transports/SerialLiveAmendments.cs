// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenTurzx.Core.Transports;

// S01 sec 2.9 (live-test amendments A1-A6).

// S01 2.9 A4: serial panel row. WideGate = wide gate set (A4).
public sealed record PanelProfile(string Name, int Vid, int Pid, int Width, int Height, bool PortraitFlag, bool WideGate);

// S01 2.9 A4 serial rows (USB ID -> size and gate). Null when no serial row.
public static class SerialPanelTable
{
    // Lookup order matters: 88inch shadows 113inch on 0525:A4A7; first 35inch row wins by name.
    private static readonly PanelProfile[] Rows =
    {
        new("5inch", 0x1D6B, 0x0106, 800, 480, false, false),
        new("88inch", 0x0525, 0xA4A7, 480, 1920, false, true),
        new("113inch", 0x0525, 0xA4A7, 480, 1920, false, true),
        new("8inch", 0x1D6B, 0xA080, 800, 1280, false, true),
        new("65inch", 0x1D6B, 0xA065, 720, 1568, true, true),
        new("68inch", 0x1D6B, 0xA068, 1080, 2320, true, true),
        new("62inch", 0x1CBE, 0x0062, 368, 960, true, true),
        new("4inch", 0x1D6B, 0xA040, 720, 720, false, true),
        new("34inch", 0x1D6B, 0x0134, 480, 480, false, false),
        new("21/28inch", 0x1D6B, 0x0121, 480, 480, false, false),
        new("28inch", 0x1D6B, 0x0127, 320, 320, false, false),
        new("24inch", 0x1D6B, 0x0124, 240, 320, false, false),
        new("24inch", 0x125F, 0x7903, 240, 320, false, false),
        new("35inchO", 0x1A86, 0x5722, 480, 320, false, false),
        new("35inch", 0x7304, 0x125F, 640, 480, false, false),
        new("35inch", 0x125F, 0x7304, 320, 240, false, false),
    };

    public static PanelProfile? ByUsbId(int vid, int pid) => Rows.FirstOrDefault(r => r.Vid == vid && r.Pid == pid);

    public static PanelProfile? ByName(string name) => Rows.FirstOrDefault(r => r.Name == name);
}

// S01 2.9 A8: display model rows used by the frame orientation rule (S02 2.2a). WideGate = swap target of the dev2 flag (A1).
public sealed record DisplayModel(string Name, int Width, int Height, bool WideGate);

public static class DisplayModelTable
{
    private static readonly DisplayModel[] Rows =
    {
        new("5inch", 800, 480, false),
        new("88inch", 480, 1920, true),
        new("113inch", 480, 1920, true),
        new("92inch", 480, 1920, true),
        new("8inch", 800, 1280, true),
        new("52inch", 720, 1280, true),
        new("65inch", 720, 1568, true),
        new("68inch", 1080, 2320, true),
        new("62inch", 368, 960, true),
        new("46inch", 320, 960, false),
        new("12inch", 720, 1920, false),
        new("4inch", 720, 720, true),
        new("34inch", 480, 480, false),
        new("21/28inch", 480, 480, false),
        new("28inch", 320, 320, false),
        new("16inch", 400, 400, false),
        new("24inch", 240, 320, false),
        new("35inch", 640, 480, false),
        new("35inchO", 480, 320, false),
        new("3.38 inch", 180, 640, false),
        new("4.3 inch", 480, 272, false),
        new("G-GEAR aio", 320, 320, false),
    };

    public static DisplayModel? ByName(string name) => Rows.FirstOrDefault(r => r.Name == name);
}

// S01 2.9 A5: a COM port with its USB location path (used to group display and companion ports).
public sealed record SerialLocatedPort(string PortName, string LocationPath);

public static class CompanionLocator
{
    // Returns the port in the display port's location group that is not the display. Null when none.
    public static string? FindCompanion(IReadOnlyList<SerialLocatedPort> ports, string displayPort)
    {
        var display = ports.FirstOrDefault(p => string.Equals(p.PortName, displayPort, StringComparison.OrdinalIgnoreCase));
        if (display == null) return null;
        string group = GroupOf(display.LocationPath);
        return ports.FirstOrDefault(p => !string.Equals(p.PortName, displayPort, StringComparison.OrdinalIgnoreCase)
            && GroupOf(p.LocationPath) == group)?.PortName;
    }

    // Location path minus the last '#' segment (and any '&' interface suffix of the remaining tail).
    private static string GroupOf(string path)
    {
        int i = (path ?? string.Empty).LastIndexOf('#');
        return i < 0 ? string.Empty : path![..i];
    }
}

// S01 2.9 A2 (ROM value) and A4 (raw delta gate).
public static class SerialHandshakeRules
{
    // Digits after the second "rom" part, weighted 1, 0.1, 0.01... Null when there is no rom part.
    public static double? ParseRomValue(string text)
    {
        var parts = (text ?? string.Empty).Split("rom", StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        decimal value = 0, weight = 1;
        int n = 0;
        foreach (char c in parts[1])
        {
            if (c < '0' || c > '9') continue;
            if (n++ > 20) break;
            value += (c - '0') * weight;
            weight /= 10;
        }
        return (double)value;
    }

    public static bool UseRawDeltaPixels(bool wideGate, double romValue) => wideGate && romValue >= 1.89;
}
