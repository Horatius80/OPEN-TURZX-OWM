// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 ruling RD1: renderer data key = key when sub is empty, else key|sub; chart draws only the newest
// `history` samples; loader rejects a binding key containing '|' with E-SCHEMA.
public class RenderDataKeyTests
{
    private const uint Bg = 0xFF000000u;
    private static readonly DateTime Now = new(2026, 11, 13, 12, 0, 0);

    private sealed class SolidDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => new(1, 1, new uint[] { 0xFFFFFFFFu });
    }

    // Records every key the renderer requests from IRenderData.
    private sealed class RecordingData : IRenderData
    {
        private readonly Dictionary<string, IReadOnlyList<double>> _history = new(StringComparer.Ordinal);

        public List<string> ValueKeys { get; } = new();
        public List<string> HistoryKeys { get; } = new();

        public RecordingData SetHistory(string key, params double[] samples)
        {
            _history[key] = samples;
            return this;
        }

        public double? GetValue(string key)
        {
            ValueKeys.Add(key);
            return 50.0;
        }

        public IReadOnlyList<double> GetHistory(string key)
        {
            HistoryKeys.Add(key);
            return _history.TryGetValue(key, out IReadOnlyList<double>? h) ? h : Array.Empty<double>();
        }
    }

    private static OpenBinding Binding(string key, string sub, int history) => new()
    {
        Key = key,
        Sub = sub,
        Min = 0,
        Max = 100,
        Invert = false,
        Decimals = null,
        Unit = null,
        ShowUnit = false,
        Fahrenheit = false,
        History = history,
    };

    private static OpenBarElement Bar(string key, string sub) => new()
    {
        Kind = "bar",
        Id = "bar1",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Direction = "ltr",
        Length = 200,
        Thickness = 10,
        CornerRadius = 0,
        BorderWidth = 1,
        TrackVisible = true,
        TrackFilled = true,
        FillColor = "#FF0000",
        TrackColor = "#00FF00",
        FillAlpha = 255,
        TrackAlpha = 255,
        Gradient = null,
        Segments = null,
        Binding = Binding(key, sub, 10),
    };

    private static OpenLabelElement Label(string key, string sub) => new()
    {
        Kind = "label",
        Id = "label1",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Text = string.Empty,
        Width = 100,
        Font = new OpenFont { Family = "Test", Fallback = Array.Empty<string>(), Size = 12 },
        Binding = Binding(key, sub, 10),
    };

    // Width 60 = room for more than 4 samples of column width 10, so any extra or missing sample changes pixels.
    private static OpenChartElement Chart(int historyCount) => new()
    {
        Kind = "chart",
        Id = "chart1",
        Title = string.Empty,
        X = 0,
        Y = 0,
        Visible = true,
        Alpha = 255,
        Rotation = 0,
        Width = 60,
        Height = 100,
        ColumnWidth = 10,
        Scale = 1.0,
        // right: the newest sample sits at the right edge, so an extra older sample reaches the left edge
        // and changes pixels; with newestSide left a shorter history is a subset of a longer one.
        NewestSide = "right",
        LineColor = "#FF0000",
        FillColor = "#00FF00",
        BorderColor = "#0000FF",
        LineWidth = 1,
        BorderWidth = 1,
        Binding = Binding("test.history", string.Empty, historyCount),
    };

    private static OpenThemeDocument Doc(int w, int h, params OpenElement[] elements) => new()
    {
        SchemaVersion = "1.0",
        Name = "RenderDataKey",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = w, Height = h },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = elements,
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static Bgra32Image Render(OpenThemeDocument doc, IRenderData data) =>
        new OpenThemeRenderer(new SolidDecoder()).Render(doc, data, Now);

    private static byte[] Zip(string themeJson)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipArchiveEntry entry = zip.CreateEntry("theme.json");
            using (Stream s = entry.Open())
            {
                byte[] data = Encoding.UTF8.GetBytes(themeJson);
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    [Fact]
    public void Bar_WithSub_RequestsCompositeKey()
    {
        var data = new RecordingData();

        Render(Doc(200, 20, Bar("cpu.temp", "pkg")), data);

        Assert.Contains("cpu.temp|pkg", data.ValueKeys);
        Assert.DoesNotContain("cpu.temp", data.ValueKeys);
    }

    [Fact]
    public void Label_WithSub_RequestsCompositeKey()
    {
        var data = new RecordingData();

        Render(Doc(200, 20, Label("cpu.temp", "pkg")), data);

        Assert.Contains("cpu.temp|pkg", data.ValueKeys);
        Assert.DoesNotContain("cpu.temp", data.ValueKeys);
    }

    [Fact]
    public void Bar_EmptySub_RequestsPlainKey()
    {
        var data = new RecordingData();

        Render(Doc(200, 20, Bar("cpu.temp", string.Empty)), data);

        Assert.NotEmpty(data.ValueKeys);
        Assert.All(data.ValueKeys, k => Assert.Equal("cpu.temp", k));
    }

    [Fact]
    public void Chart_HistoryThree_DrawsNewestFourSamples()
    {
        // S03 sec 3.7 / RD1: history 3 draws the newest 3 + 1 = 4 samples (orig queue keeps queueLen+1).
        // Newest 4 of 1..10 are 7, 8, 9, 10; so drawing all 10 must equal them (a fifth
        // sample would differ) and drawing only 8, 9, 10 must not.
        var full = new RecordingData().SetHistory("test.history", 1, 2, 3, 4, 5, 6, 7, 8, 9, 10);
        var newestFour = new RecordingData().SetHistory("test.history", 7, 8, 9, 10);
        var newestThree = new RecordingData().SetHistory("test.history", 8, 9, 10);

        var c = Chart(3);
        c.Width = 30; // 30 / 10 = 3 steps -> draws newest 3 + 1 = 4 samples
        Bgra32Image fromAll = Render(Doc(60, 100, c), full);
        Bgra32Image fromNewestFour = Render(Doc(60, 100, c), newestFour);
        Bgra32Image fromNewestThree = Render(Doc(60, 100, c), newestThree);

        Assert.Contains(fromNewestFour.Pixels, p => p != Bg);
        Assert.Equal(fromNewestFour.Pixels, fromAll.Pixels);
        Assert.NotEqual(fromNewestFour.Pixels, fromNewestThree.Pixels);
    }

    [Fact]
    public void StaticCache_ReusesCachedFrameAndInvalidatesOnStaticEdit()
    {
        var lbl = new OpenLabelElement
        {
            Kind = "label", Id = "s1", X = 4, Y = 4, Visible = true, Alpha = 255, Text = "STATIC",
            Font = new OpenFont { Family = "Segoe UI", Fallback = System.Array.Empty<string>(), Size = 16, Align = "left", Color = "#FFFFFF" },
        };
        var doc = Doc(120, 40, lbl);
        var r = new OpenThemeRenderer(new SolidDecoder());
        var data = new RecordingData();

        Bgra32Image first = r.Render(doc, data, new DateTime(2026, 12, 29, 12, 0, 0));
        Bgra32Image second = r.Render(doc, data, new DateTime(2026, 12, 29, 12, 0, 1));
        Assert.Equal(first.Pixels, second.Pixels);

        lbl.Text = "UPDATED";
        Bgra32Image third = r.Render(doc, data, new DateTime(2026, 12, 29, 12, 0, 2));
        Bgra32Image fresh = new OpenThemeRenderer(new SolidDecoder()).Render(doc, data, new DateTime(2026, 12, 29, 12, 0, 2));
        Assert.Equal(fresh.Pixels, third.Pixels);
    }

    [Fact]
    public void Loader_BindingKeyWithPipe_RejectsWithESchema()
    {
        string json = "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},"
            + "\"elements\":[{\"id\":\"l1\",\"kind\":\"label\",\"binding\":{\"key\":\"cpu.temp|pkg\"}}]}";
        using var ms = new MemoryStream(Zip(json));

        OpenThemeLoadException ex = Assert.Throws<OpenThemeLoadException>(() => OpenThemeLoader.Load(ms));

        Assert.Equal("E-SCHEMA", ex.Code);
    }

    [Fact]
    public void Loader_PlainBindingKey_Loads()
    {
        string json = "{\"schemaVersion\":\"1.0\",\"canvas\":{\"width\":64,\"height\":64},"
            + "\"elements\":[{\"id\":\"l1\",\"kind\":\"label\",\"binding\":{\"key\":\"cpu.temp\"}}]}";
        using var ms = new MemoryStream(Zip(json));

        OpenThemeDocument theme = OpenThemeLoader.Load(ms);

        Assert.Equal("cpu.temp", theme.Elements.Single().Binding!.Key);
    }
}
