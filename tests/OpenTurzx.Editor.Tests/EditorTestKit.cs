// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Editor.Tests;

internal sealed class FakeClock : IEditorClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    public void Advance(TimeSpan by) => UtcNow += by;
}

// Shared fixtures: in-memory .otheme zips built from theme.json text, headless render helpers.
internal static class EditorTestKit
{
    public static string Label(string id, int x = 0, int y = 0) =>
        $$"""{"kind":"label","id":"{{id}}","title":"Title {{id}}","x":{{x}},"y":{{y}},"visible":true,"text":"txt","font":{"family":"Arial","fallback":[],"size":12,"bold":false,"letterSpacing":0,"align":"left","color":"#FFFFFFFF"} }""";

    public static string Bar(string id, int x, int y) =>
        $$"""{"kind":"bar","id":"{{id}}","title":"Title {{id}}","x":{{x}},"y":{{y}},"visible":true,"binding":{"key":"k.test","min":0,"max":1} }""";

    public static OpenThemeDocument LoadTheme(params string[] elementJson)
    {
        string json = "{\"schemaVersion\":\"1.0\",\"name\":\"t\",\"canvas\":{\"width\":64,\"height\":64},\"elements\":["
                      + string.Join(",", elementJson) + "]}";
        return OpenThemeLoader.Load(new MemoryStream(ZipOf(json)));
    }

    // Document with one label per id, in the given list order.
    public static EditorDocument NewDoc(FakeClock clock, params string[] ids) =>
        new(LoadTheme(ids.Select(id => Label(id)).ToArray()), clock);

    public static EditorDocument NewDocFrom(FakeClock clock, params string[] elementJson) =>
        new(LoadTheme(elementJson), clock);

    public static OpenElement LabelElement(string id) => LoadTheme(Label(id)).Elements[0];

    public static byte[] SaveBytes(EditorDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc.Model, ms);
        return ms.ToArray();
    }

    public static List<string> Ids(EditorDocument doc) => doc.Elements.Select(e => e.Id).ToList();

    public static int Count(EditorDocument doc) => doc.Elements.Count;

    public static Bgra32Image Render(EditorDocument doc) =>
        new OpenThemeRenderer(new NoImages()).Render(doc.Model, new FixedData(), new DateTime(2026, 11, 15, 10, 0, 0));

    // Background = top-left pixel; elements are placed away from it.
    public static int CountPixelsDifferingFromCorner(Bgra32Image image)
    {
        uint background = image.Pixels[0];
        return image.Pixels.Count(p => p != background);
    }

    private static byte[] ZipOf(string json)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using Stream s = zip.CreateEntry("theme.json").Open();
            byte[] data = Encoding.UTF8.GetBytes(json);
            s.Write(data, 0, data.Length);
        }
        return ms.ToArray();
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new NotSupportedException();
    }

    private sealed class FixedData : IRenderData
    {
        public double? GetValue(string key) => 0.5;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}
