// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor.Tests;

// E1b fixtures: custom canvas size and image / ring / bar element JSON.
internal static class GeometryKit
{
    private const string Binding = "\"binding\":{\"key\":\"k.test\",\"min\":0,\"max\":1}";

    public static EditorDocument Doc(FakeClock clock, int canvasW, int canvasH, params string[] elementJson)
    {
        string json = $$"""{"schemaVersion":"1.0","name":"t","canvas":{"width":{{canvasW}},"height":{{canvasH}}},"elements":[{{string.Join(",", elementJson)}}]}""";
        return new EditorDocument(OpenThemeLoader.Load(new MemoryStream(ZipOf(json))), clock);
    }

    public static string Image(string id, int x, int y, int w, int h, int rot = 0) =>
        $$"""{"kind":"image","id":"{{id}}","title":"T {{id}}","x":{{x}},"y":{{y}},"visible":true,"rotation":{{rot}},"source":"a.png","width":{{w}},"height":{{h}}}""";

    public static string Ring(string id, int x, int y, int diameter) =>
        $$"""{"kind":"ring","id":"{{id}}","title":"T {{id}}","x":{{x}},"y":{{y}},"visible":true,"diameter":{{diameter}},{{Binding}}}""";

    public static string Bar(string id, int x, int y, string fill) =>
        $$"""{"kind":"bar","id":"{{id}}","title":"T {{id}}","x":{{x}},"y":{{y}},"visible":true,"fillColor":"{{fill}}",{{Binding}}}""";

    public static (int X, int Y) At(EditorDocument doc, string id)
    {
        OpenElement e = doc.Find(id) ?? throw new InvalidOperationException($"missing {id}");
        return (e.X, e.Y);
    }

    private static byte[] ZipOf(string json)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (Stream s = zip.CreateEntry("theme.json").Open())
            {
                byte[] data = Encoding.UTF8.GetBytes(json);
                s.Write(data, 0, data.Length);
            }
            using (Stream asset = zip.CreateEntry("a.png").Open()) // image elements reference a.png
            {
                byte[] png = Convert.FromBase64String(
                    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
                asset.Write(png, 0, png.Length);
            }
        }
        return ms.ToArray();
    }
}
