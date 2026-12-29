// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.OpenTheme;

// S03 sec 8 acceptance tests T01 and T02 (load + defaults). In-memory zips only.
public class OpenThemeLoadTests
{
    private static readonly byte[] PngMagic = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x00, 0x00, 0x00, 0x00, 0x3A, 0x7E, 0x9B, 0x55 };

    private static byte[] BuildZip(string themeJson, params (string Name, byte[] Data)[] extra)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, "theme.json", Encoding.UTF8.GetBytes(themeJson));
            foreach ((string name, byte[] data) in extra)
            {
                WriteEntry(zip, name, data);
            }
        }
        return ms.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] data)
    {
        using Stream s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        s.Write(data, 0, data.Length);
    }

    [Fact]
    public void T01_Minimal_zip_loads_with_defaults()
    {
        byte[] zip = BuildZip("""{"schemaVersion":"1.0","canvas":{"width":64,"height":64},"elements":[]}""");

        using var ms = new MemoryStream(zip);
        OpenThemeDocument theme = OpenThemeLoader.Load(ms);

        Assert.Equal(64, theme.Canvas.Width);
        Assert.Equal(64, theme.Canvas.Height);
        Assert.Equal("Untitled", theme.Name);
        Assert.Equal(1000, theme.RefreshMs);
        Assert.Equal("#000000", theme.Background);
        Assert.Empty(theme.Elements);
        Assert.Equal("1.0", theme.SchemaVersion);
        Assert.Equal("", theme.Author);
        Assert.Equal(0, theme.VideoFrameRate);
        Assert.Null(theme.Preview);
        Assert.Empty(theme.Meta);
    }

    [Fact]
    public void T02_One_element_of_every_kind_loads_in_order_with_defaults()
    {
        const string json = """
        {
          "schemaVersion": "1.0",
          "canvas": { "width": 960, "height": 320 },
          "elements": [
            { "kind": "image", "source": "assets/bg.png" },
            { "kind": "video" },
            { "kind": "label" },
            { "kind": "ring", "binding": { "key": "k.test" } },
            { "kind": "bar", "binding": { "key": "k.test" } },
            { "kind": "chart", "binding": { "key": "k.test" } },
            { "kind": "hand", "source": "assets/hour.png", "part": "hour" },
            { "kind": "datetime" },
            { "kind": "weather" }
          ]
        }
        """;
        byte[] zip = BuildZip(json,
            ("assets/bg.png", PngMagic),
            ("assets/hour.png", PngMagic));

        using var ms = new MemoryStream(zip);
        OpenThemeDocument theme = OpenThemeLoader.Load(ms);

        // Root defaults (sec 2)
        Assert.Equal("Untitled", theme.Name);
        Assert.Equal("", theme.Author);
        Assert.Equal("#000000", theme.Background);
        Assert.Equal(1000, theme.RefreshMs);
        Assert.Equal(0, theme.VideoFrameRate);
        Assert.Null(theme.Preview);
        Assert.Empty(theme.Meta);

        // Order and count (sec 8 T02)
        Assert.Equal(9, theme.Elements.Count);
        Assert.Equal(
            new[] { "image", "video", "label", "ring", "bar", "chart", "hand", "datetime", "weather" },
            theme.Elements.Select(e => e.Kind).ToArray());
        Assert.Equal(9, theme.Elements.Select(e => e.Id).Distinct().Count());

        // image (sec 2.4): no binding
        OpenImageElement image = Assert.IsType<OpenImageElement>(theme.Elements[0]);
        AssertCommonDefaults(image);
        Assert.Null(image.Binding);
        Assert.Equal("assets/bg.png", image.Source);
        Assert.Equal(0, image.Width);
        Assert.Equal(0, image.Height);

        // video (sec 2.4): no binding, placeholder when source and externalPath missing
        OpenVideoElement video = Assert.IsType<OpenVideoElement>(theme.Elements[1]);
        AssertCommonDefaults(video);
        Assert.Null(video.Binding);
        Assert.Null(video.Source);
        Assert.Null(video.Still);
        Assert.Null(video.ExternalPath);
        Assert.Equal("cover", video.Fit);
        Assert.Equal(0, video.CropX);
        Assert.Equal(0, video.CropY);
        Assert.Equal(0, video.CropW);
        Assert.Equal(0, video.CropH);
        Assert.Equal(0, video.Turn);
        Assert.False(video.PortraitMode);

        // label (sec 2.4): no binding, text and font defaults (sec 2.5)
        OpenLabelElement label = Assert.IsType<OpenLabelElement>(theme.Elements[2]);
        AssertCommonDefaults(label);
        Assert.Null(label.Binding);
        Assert.Equal("", label.Text);
        Assert.Equal(0, label.Width);
        AssertFontDefaults(label.Font);

        // ring (sec 2.4): binding required, binding defaults (sec 2.3)
        OpenRingElement ring = Assert.IsType<OpenRingElement>(theme.Elements[3]);
        AssertCommonDefaults(ring);
        AssertBindingDefaults(ring.Binding);
        Assert.Equal(200, ring.Diameter);
        Assert.Equal(20, ring.Thickness);
        Assert.Equal(0.0, ring.StartAngle);
        Assert.Equal(360.0, ring.Sweep);
        Assert.False(ring.Reverse);
        Assert.False(ring.RoundCaps);
        Assert.True(ring.TrackVisible);
        Assert.Equal("#800080", ring.FillColor);
        Assert.Equal("#D3D3D3", ring.TrackColor);
        Assert.Equal(255, ring.FillAlpha);
        Assert.Equal(255, ring.TrackAlpha);
        Assert.Null(ring.Gradient);
        Assert.Null(ring.Segments);
        Assert.False(ring.Border);

        // bar (sec 2.4): binding required
        OpenBarElement bar = Assert.IsType<OpenBarElement>(theme.Elements[4]);
        AssertCommonDefaults(bar);
        AssertBindingDefaults(bar.Binding);
        Assert.Equal("ltr", bar.Direction);
        Assert.Equal(200, bar.Length);
        Assert.Equal(30, bar.Thickness);
        Assert.Equal(0, bar.CornerRadius);
        Assert.Equal(1, bar.BorderWidth);
        Assert.True(bar.TrackVisible);
        Assert.True(bar.TrackFilled);
        Assert.Equal("#800080", bar.FillColor);
        Assert.Equal("#D3D3D3", bar.TrackColor);
        Assert.Equal(255, bar.FillAlpha);
        Assert.Equal(255, bar.TrackAlpha);
        Assert.Null(bar.Gradient);
        Assert.Null(bar.Segments);

        // chart (sec 2.4): binding required
        OpenChartElement chart = Assert.IsType<OpenChartElement>(theme.Elements[5]);
        AssertCommonDefaults(chart);
        AssertBindingDefaults(chart.Binding);
        Assert.Equal(200, chart.Width);
        Assert.Equal(100, chart.Height);
        Assert.Equal(10, chart.ColumnWidth);
        Assert.Null(chart.Scale);
        Assert.Equal("left", chart.NewestSide);
        Assert.Equal("#FFFFFF", chart.LineColor);
        Assert.Equal("#40FFFFFF", chart.FillColor);
        Assert.Equal("#FFFFFF", chart.BorderColor);
        Assert.Equal(2, chart.LineWidth);
        Assert.Equal(0, chart.BorderWidth);

        // hand (sec 2.4): no binding, x/y unused
        OpenHandElement hand = Assert.IsType<OpenHandElement>(theme.Elements[6]);
        AssertCommonDefaults(hand);
        Assert.Null(hand.Binding);
        Assert.Equal("assets/hour.png", hand.Source);
        Assert.Equal("hour", hand.Part);
        Assert.Equal(0, hand.PivotX);
        Assert.Equal(0, hand.PivotY);
        Assert.Null(hand.AnchorX);
        Assert.Null(hand.AnchorY);
        Assert.Equal(0.0, hand.StartAngle);
        Assert.Equal(360.0, hand.Sweep);
        Assert.False(hand.Smooth);

        // datetime (sec 2.4): no binding, pattern and font defaults
        OpenDateTimeElement datetime = Assert.IsType<OpenDateTimeElement>(theme.Elements[7]);
        AssertCommonDefaults(datetime);
        Assert.Null(datetime.Binding);
        Assert.Equal("HH:mm:ss", datetime.Pattern);
        Assert.Equal(0, datetime.Width);
        AssertFontDefaults(datetime.Font);

        // weather (sec 2.4): no binding, field/unit/fahrenheit/font/width defaults
        OpenWeatherElement weather = Assert.IsType<OpenWeatherElement>(theme.Elements[8]);
        AssertCommonDefaults(weather);
        Assert.Null(weather.Binding);
        Assert.Equal("text", weather.Field);
        Assert.Equal("", weather.Unit);
        Assert.False(weather.Fahrenheit);
        Assert.Equal(0, weather.Width);
        AssertFontDefaults(weather.Font);
    }

    // Common element defaults (sec 2.2). Binding checked by the caller.
    [Theory]
    [InlineData("""{"arc":0,"gap":0}""", """{"length":0,"gap":0}""", 0, 0, 0, 0)]
    [InlineData("{}", "{}", 0, 0, 0, 0)]
    [InlineData("""{"arc":30,"gap":10}""", """{"length":5,"gap":3}""", 30, 10, 5, 3)]
    public void Stored_segment_sizes_survive_load_and_save(string ringJson, string barJson, int arc, int arcGap, int length, int lengthGap)
    {
        string json = $$"""
        {
          "schemaVersion": "1.0",
          "canvas": { "width": 960, "height": 320 },
          "elements": [
            { "kind": "ring", "binding": { "key": "k.test" }, "segments": {{ringJson}} },
            { "kind": "bar", "binding": { "key": "k.test" }, "segments": {{barJson}} }
          ]
        }
        """;
        using var ms = new MemoryStream(BuildZip(json));
        OpenThemeDocument theme = OpenThemeLoader.Load(ms);

        AssertSegments(theme);

        using var saved = new MemoryStream();
        OpenThemeWriter.Save(theme, saved);
        saved.Position = 0;
        using (var zip = new ZipArchive(saved, ZipArchiveMode.Read, leaveOpen: true))
        using (Stream s = zip.GetEntry("theme.json")!.Open())
        using (var doc = System.Text.Json.JsonDocument.Parse(s))
        {
            System.Text.Json.JsonElement elements = doc.RootElement.GetProperty("elements");
            System.Text.Json.JsonElement ring = elements[0].GetProperty("segments");
            System.Text.Json.JsonElement bar = elements[1].GetProperty("segments");
            // {} stays as written or becomes explicit 0; neither may turn into a default size.
            Assert.Equal(arc, ring.TryGetProperty("arc", out var a) ? a.GetDouble() : 0);
            Assert.Equal(arcGap, ring.TryGetProperty("gap", out var g) ? g.GetDouble() : 0);
            Assert.Equal(length, bar.TryGetProperty("length", out var l) ? l.GetInt32() : 0);
            Assert.Equal(lengthGap, bar.TryGetProperty("gap", out var bg) ? bg.GetInt32() : 0);
        }

        void AssertSegments(OpenThemeDocument t)
        {
            OpenRingSegments r = Assert.IsType<OpenRingElement>(t.Elements[0]).Segments!;
            OpenBarSegments b = Assert.IsType<OpenBarElement>(t.Elements[1]).Segments!;
            Assert.Equal((double)arc, r.Arc);
            Assert.Equal((double)arcGap, r.Gap);
            Assert.Equal(length, b.Length);
            Assert.Equal(lengthGap, b.Gap);
        }
    }

    private static void AssertCommonDefaults(OpenElement e)
    {
        Assert.False(string.IsNullOrEmpty(e.Id));
        Assert.Equal("", e.Title);
        Assert.Equal(0, e.X);
        Assert.Equal(0, e.Y);
        Assert.True(e.Visible);
        Assert.Equal(0.0, e.Rotation);
        Assert.Equal(255, e.Alpha);
    }

    // Binding defaults (sec 2.3). Key is given by the fixture.
    private static void AssertBindingDefaults(OpenBinding? binding)
    {
        Assert.NotNull(binding);
        OpenBinding b = binding!;
        Assert.Equal("k.test", b.Key);
        Assert.Equal("", b.Sub);
        Assert.Equal(0.0, b.Min);
        Assert.Equal(100.0, b.Max);
        Assert.False(b.Invert);
        Assert.Null(b.Decimals);
        Assert.Null(b.Unit);
        Assert.True(b.ShowUnit);
        Assert.False(b.Fahrenheit);
        Assert.Equal(10, b.History);
    }

    // Font defaults (sec 2.5). Font object is present with defaults when omitted.
    private static void AssertFontDefaults(OpenFont? font)
    {
        Assert.NotNull(font);
        OpenFont f = font!;
        Assert.Equal("Segoe UI", f.Family);
        Assert.Empty(f.Fallback);
        Assert.Null(f.FontAsset);
        Assert.Equal(24, f.Size);
        Assert.False(f.Bold);
        Assert.Equal(0.0, f.LetterSpacing);
        Assert.Equal("left", f.Align);
        Assert.Equal("#FFFFFF", f.Color);
        Assert.Null(f.Gradient);
    }
}
