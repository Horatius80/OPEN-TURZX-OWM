// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor.Tests;

// Deterministic image decoder: every asset decodes to a 4x4 solid block.
internal sealed class PreviewImageDecoder : IImageDecoder
{
    public Bgra32Image Decode(string assetName, byte[] bytes) =>
        new(4, 4, Enumerable.Repeat(0xFF80C0FFu, 16).ToArray());
}

// Records every text string the renderer asks to rasterize (text per pattern checks).
internal sealed class PreviewTextRasterizer : ITextRasterizer
{
    public List<string> Texts { get; } = new();

    public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
    {
        Texts.Add(text);
        return new Bgra32Image(2, 2, Enumerable.Repeat(0xFFFFFFFFu, 4).ToArray());
    }
}

// Shared S11 E4 fixtures: synthetic themes only, no user data.
internal static class PreviewTestKit
{
    public static readonly DateTime Now = new(2026, 11, 15, 10, 0, 0);
    public static readonly DateTime Scrubbed = new(2026, 11, 15, 3, 7, 0);
    public static readonly DateTimeOffset T0 = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private const string Font = """ "font":{"family":"Arial","fallback":[],"size":12,"bold":false,"letterSpacing":0,"align":"left","color":"#FFFFFFFF"} """;
    private const string LabelEl = """{"kind":"label","id":"l1","title":"t","x":4,"y":4,"visible":true,"rotation":15,"text":"Hi","width":0,""" + Font + "}";
    private const string BarEl = """{"kind":"bar","id":"b1","title":"t","x":2,"y":30,"visible":true,"rotation":45,"direction":"ltr","length":40,"thickness":6,"binding":{"key":"cpu.load","min":0,"max":100}}""";
    private const string RingEl = """{"kind":"ring","id":"r1","title":"t","x":30,"y":30,"visible":true,"rotation":30,"diameter":28,"binding":{"key":"fan.cpu","min":0,"max":100}}""";
    private const string ChartEl = """{"kind":"chart","id":"c1","title":"t","x":2,"y":50,"visible":true,"rotation":10,"width":50,"height":12,"binding":{"key":"cpu.temp","min":0,"max":100,"history":16}}""";
    private const string ImageEl = """{"kind":"image","id":"i1","title":"t","x":40,"y":2,"visible":true,"alpha":128,"source":"assets/img.png","width":8,"height":8}""";
    private const string ClockEl = """{"kind":"datetime","id":"d1","title":"t","x":2,"y":20,"visible":true,"pattern":"HH:mm:ss",""" + Font + "}";
    private const string WeatherEl = """{"kind":"weather","id":"w1","title":"t","x":40,"y":56,"visible":true,"field":"text","width":0,""" + Font + "}";
    private const string HourEl = """{"kind":"hand","id":"h1","title":"t","x":0,"y":0,"visible":true,"source":"assets/hand.png","part":"hour","pivotX":32,"pivotY":32,"anchorX":2,"anchorY":2,"startAngle":0,"sweep":360,"smooth":false}""";
    private const string MinuteEl = """{"kind":"hand","id":"h2","title":"t","x":0,"y":0,"visible":true,"source":"assets/hand.png","part":"minute","pivotX":32,"pivotY":32,"anchorX":2,"anchorY":2,"startAngle":0,"sweep":360,"smooth":true}""";
    private const string SecondEl = """{"kind":"hand","id":"h3","title":"t","x":0,"y":0,"visible":true,"source":"assets/hand.png","part":"second","pivotX":32,"pivotY":32,"anchorX":2,"anchorY":2,"startAngle":0,"sweep":360,"smooth":false}""";

    // Minimal valid 1x1 PNG: the loader's image check accepts PNG/JPEG only.
    private static readonly byte[] Png1x1 =
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82,
    };

    // Index 0 all kinds + rotation + alpha + hand; 1 rotation; 2 alpha; 3 hands; 4 chart history + bar.
    public static OpenThemeDocument Fixture(int index)
    {
        string[] elements = index switch
        {
            0 => new[] { LabelEl, BarEl, RingEl, ChartEl, ImageEl, ClockEl, WeatherEl, HourEl },
            1 => new[] { LabelEl, BarEl, RingEl, ChartEl },
            2 => new[] { ImageEl, RingEl, LabelEl },
            3 => new[] { HourEl, MinuteEl, SecondEl },
            _ => new[] { ChartEl, BarEl },
        };
        string json = "{\"schemaVersion\":\"1.0\",\"name\":\"t\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":["
                      + string.Join(",", elements) + "]}";
        return Load(json, ("assets/img.png", Png1x1), ("assets/hand.png", Png1x1));
    }

    public static OpenThemeDocument Load(string json, params (string Name, byte[] Bytes)[] assets)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Put(zip, "theme.json", Encoding.UTF8.GetBytes(json));
            foreach ((string name, byte[] bytes) in assets) Put(zip, name, bytes);
        }
        ms.Position = 0;
        return OpenThemeLoader.Load(ms);
    }

    // Saved-file view of a document: the theme.json entry written by the Core writer.
    public static string ThemeJson(OpenThemeDocument doc)
    {
        using var outMs = new MemoryStream();
        OpenThemeWriter.Save(doc, outMs);
        byte[] bytes = outMs.ToArray();
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        ZipArchiveEntry? entry = zip.GetEntry("theme.json");
        if (entry is null) return string.Empty;
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static void Put(ZipArchive zip, string name, byte[] bytes)
    {
        using Stream s = zip.CreateEntry(name).Open();
        s.Write(bytes, 0, bytes.Length);
    }
}
