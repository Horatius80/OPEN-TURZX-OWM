// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Editor.Tests;

internal sealed class MemoryClipboard : IClipboardStore
{
    private string? _text;

    public void SetText(string text) => _text = text;

    public string? GetText() => _text;
}

// A09 (E11) copy/paste: offsets +10/+20, cross-session paste, no absolute paths in clipboard text,
// asset re-link by content hash. RED in E1c.
public sealed class ClipboardTests
{
    [Fact]
    public void A09_CopyPasteTwice_OffsetsPlus10AndPlus20()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(EditorTestKit.Label("e1", 5, 7)));
        var clipboard = new ClipboardService(new MemoryClipboard());
        clipboard.Copy(doc, new[] { "e1" });

        IReadOnlyList<string> first = clipboard.Paste(doc);
        Assert.Single(first);
        OpenElement? p1 = doc.Find(first[0]);
        Assert.NotNull(p1);
        Assert.Equal(15, p1!.X);
        Assert.Equal(17, p1.Y);

        IReadOnlyList<string> second = clipboard.Paste(doc);
        Assert.Single(second);
        OpenElement? p2 = doc.Find(second[0]);
        Assert.NotNull(p2);
        Assert.Equal(25, p2!.X);
        Assert.Equal(27, p2.Y);
        Assert.Equal(3, EditorTestKit.Count(doc));
    }

    // S15 E1/E2/E3 (paste follows duplicate rules): paste names cpu_01, cpu_02; offsets +10/+20;
    // each pasted label goes to top of text band (above e2, not directly above source). RED until paste naming/band lands.
    [Fact]
    public void S15_PasteTwice_NamesCpu01Cpu02_OffsetsPlus10Plus20_TopOfBand()
    {
        var doc = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(
            Ring("r1"), EditorTestKit.Label("e1", 5, 7), EditorTestKit.Label("e2", 0, 0)));
        doc.Find("e1")!.Title = "cpu";
        Assert.Equal(3, EditorTestKit.Count(doc));
        var clipboard = new ClipboardService(new MemoryClipboard());
        clipboard.Copy(doc, new[] { "e1" });

        IReadOnlyList<string> first = clipboard.Paste(doc);
        Assert.Single(first);
        OpenElement? p1 = doc.Find(first[0]);
        Assert.NotNull(p1);
        Assert.Equal("cpu_01", p1!.Title);
        Assert.Equal(15, p1.X);
        Assert.Equal(17, p1.Y);
        Assert.Equal(3, IndexOfId(doc, first[0]));

        IReadOnlyList<string> second = clipboard.Paste(doc);
        Assert.Single(second);
        OpenElement? p2 = doc.Find(second[0]);
        Assert.NotNull(p2);
        Assert.Equal("cpu_02", p2!.Title);
        Assert.Equal(25, p2.X);
        Assert.Equal(27, p2.Y);
        Assert.Equal(4, IndexOfId(doc, second[0]));
        Assert.Equal(5, EditorTestKit.Count(doc));
    }

    private static string Ring(string id) =>
        $$"""{"kind":"ring","id":"{{id}}","title":"Title {{id}}","x":0,"y":0,"visible":true,"binding":{"key":"k.test","min":0,"max":1} }""";

    private static int IndexOfId(EditorDocument doc, string id)
    {
        for (int i = 0; i < doc.Elements.Count; i++)
        {
            if (doc.Elements[i].Id == id)
            {
                return i;
            }
        }
        return -1;
    }

    [Fact]
    public void A09_PasteIntoAnotherSession_InsertsElementFromClipboard()
    {
        var store = new MemoryClipboard();
        var source = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(EditorTestKit.Label("e1", 5, 7)));
        new ClipboardService(store).Copy(source, new[] { "e1" });

        var target = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(EditorTestKit.Label("b1", 0, 0)));
        IReadOnlyList<string> pasted = new ClipboardService(store).Paste(target);

        Assert.Single(pasted);
        Assert.Equal(2, EditorTestKit.Count(target));
        OpenElement? e = target.Find(pasted[0]);
        Assert.NotNull(e);
        Assert.Equal("label", e!.Kind);
        Assert.Equal("Title e1_01", e.Title);
    }

    [Fact]
    public void A09_ClipboardText_HasNoAbsolutePaths()
    {
        var doc = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme(AssetFixtures.Image("img1", "assets/logo.png")),
            ("assets/logo.png", AssetFixtures.PngA()));
        var store = new MemoryClipboard();
        new ClipboardService(store).Copy(doc, new[] { "img1" });

        string? text = store.GetText();
        Assert.NotNull(text);
        Assert.Contains("image", text!);
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", text!);
        Assert.DoesNotMatch(@"(^|[""'\s=])/", text!);
    }

    [Fact]
    public void A09_PasteRelinksAssetByContentHash()
    {
        byte[] png = AssetFixtures.PngA();
        var source = AssetFixtures.Doc(new FakeClock(),
            AssetFixtures.Theme(AssetFixtures.Image("img1", "assets/logo.png")),
            ("assets/logo.png", png));
        var store = new MemoryClipboard();
        new ClipboardService(store).Copy(source, new[] { "img1" });

        var target = AssetFixtures.Doc(new FakeClock(), AssetFixtures.Theme(), ("assets/other.png", png));
        IReadOnlyList<string> pasted = new ClipboardService(store).Paste(target);

        Assert.Single(pasted);
        OpenElement? e = target.Find(pasted[0]);
        var image = e as OpenImageElement;
        Assert.NotNull(image);
        Assert.Equal("assets/other.png", image!.Source);
        Assert.Single(target.Model.Assets);
    }
}
