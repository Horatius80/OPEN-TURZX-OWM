// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S15 P9 / S15 sec 2 "Orientation > Horizontal / Vertical" (owner Studio rule):
// swaps canvas W<->H only; elements keep x/y/w/h; no-op when already in that orientation;
// disabled for a square canvas; one undo step restores.
public class OrientationTests
{
    private static EditorDocument Doc(int width, int height)
    {
        string json = "{\"schemaVersion\":\"1.0\",\"name\":\"t\",\"canvas\":{\"width\":" + width + ",\"height\":" + height + "},\"elements\":["
                      + EditorTestKit.Label("lbl", 30, 40) + ","
                      + "{\"kind\":\"image\",\"id\":\"img\",\"title\":\"Title img\",\"x\":100,\"y\":200,\"visible\":true,"
                      + "\"source\":\"bg.png\",\"width\":300,\"height\":150}"
                      + "]}";
        return new EditorDocument(OpenThemeLoader.Load(new MemoryStream(ZipJson(json))), new FakeClock());
    }

    // Every element's id, x, y and (for image) width/height.
    private static List<(string Id, int X, int Y, int W, int H)> Geometry(EditorDocument doc) =>
        doc.Elements.Select(e => e is OpenImageElement i
            ? (e.Id, e.X, e.Y, i.Width, i.Height)
            : (e.Id, e.X, e.Y, 0, 0)).ToList();

    [Fact]
    public void Vertical_on_1920x480_gives_480x1920_and_keeps_every_element_xywh()
    {
        EditorDocument doc = Doc(1920, 480);
        var before = Geometry(doc);

        doc.Execute(new OrientationCommand(horizontal: false));

        Assert.Equal(480, doc.Model.Canvas.Width);
        Assert.Equal(1920, doc.Model.Canvas.Height);
        Assert.Equal(before, Geometry(doc));
    }

    [Fact]
    public void Undo_after_Vertical_restores_1920x480_and_elements()
    {
        EditorDocument doc = Doc(1920, 480);
        var before = Geometry(doc);
        doc.Execute(new OrientationCommand(horizontal: false));

        doc.History.Undo();

        Assert.Equal(1920, doc.Model.Canvas.Width);
        Assert.Equal(480, doc.Model.Canvas.Height);
        Assert.Equal(before, Geometry(doc));
    }

    [Fact]
    public void Vertical_on_a_vertical_theme_is_no_command_and_no_undo_entry()
    {
        EditorDocument doc = Doc(480, 1920);
        var cmd = new OrientationCommand(horizontal: false);

        Assert.False(cmd.CanExecute(doc));
        doc.Execute(cmd);

        Assert.Equal(480, doc.Model.Canvas.Width);
        Assert.Equal(1920, doc.Model.Canvas.Height);
        Assert.False(doc.History.CanUndo);
    }

    [Fact]
    public void Square_canvas_disables_both_orientations()
    {
        EditorDocument doc = Doc(800, 800);

        Assert.False(new OrientationCommand(horizontal: true).CanExecute(doc));
        Assert.False(new OrientationCommand(horizontal: false).CanExecute(doc));
        Assert.False(doc.History.CanUndo);
    }

    // Minimal valid 1x1 PNG (same bytes as PreviewTestKit.Png1x1): the image element references bg.png.
    private static readonly byte[] Png1x1 =
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
        0x89, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
        0x42, 0x60, 0x82,
    };

    private static byte[] ZipJson(string json)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (Stream s = zip.CreateEntry("theme.json").Open())
            {
                byte[] data = Encoding.UTF8.GetBytes(json);
                s.Write(data, 0, data.Length);
            }
            using Stream img = zip.CreateEntry("bg.png").Open();
            img.Write(Png1x1, 0, Png1x1.Length);
        }
        return ms.ToArray();
    }
}
