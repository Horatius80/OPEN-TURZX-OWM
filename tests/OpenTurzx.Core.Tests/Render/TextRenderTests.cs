// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests.Render;

// S03 sec 8 T40 (font fallback, sec 3.4 / 2.5) and label placement (sec 2.4 label, sec 3.4 alignment).
// Font catalog and rasterizer are fakes; no GDI, no WPF, no real fonts.
public class TextRenderTests
{
    private const string WarnFont = "W-FONT";

    private sealed class FakeCatalog : IFontCatalog
    {
        private readonly HashSet<string> _installed;
        private readonly Dictionary<string, string> _loadable; // asset name -> declared family

        public FakeCatalog(IEnumerable<string> installed, IDictionary<string, string>? loadable = null)
        {
            _installed = new HashSet<string>(installed, StringComparer.OrdinalIgnoreCase);
            _loadable = loadable is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(loadable, StringComparer.Ordinal);
        }

        public bool IsInstalled(string family) => _installed.Contains(family);

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            if (_loadable.TryGetValue(assetName, out string? declared) && bytes.Length > 0)
            {
                family = declared;
                return true;
            }
            family = string.Empty;
            return false;
        }
    }

    private static OpenFont Font(string family, string[]? fallback = null, string? fontAsset = null) => new()
    {
        Family = family,
        Fallback = fallback ?? Array.Empty<string>(),
        FontAsset = fontAsset,
        Size = 24,
        Bold = false,
        LetterSpacing = 0,
        Align = "left",
        Color = "#FFFFFF",
        Gradient = null,
    };

    private static bool HasWarning(IReadOnlyList<OpenThemeWarning> warnings, string code) =>
        warnings.Any(w => w.Code == code);

    // T40: fallback [B, C] with only C installed resolves to C; no warning because a listed family was used.
    [Fact]
    public void Resolve_FallbackListWithOnlySecondInstalled_UsesC()
    {
        var catalog = new FakeCatalog(installed: new[] { "C" });
        string family = FontResolver.Resolve(
            Font("A", new[] { "B", "C" }),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("C", family);
        Assert.False(HasWarning(warnings, WarnFont));
    }

    // T40: nothing installed -> application default "Segoe UI" and a W-FONT warning.
    [Fact]
    public void Resolve_NoFamilyInstalled_UsesAppDefaultAndRaisesWFont()
    {
        var catalog = new FakeCatalog(installed: Array.Empty<string>());
        string family = FontResolver.Resolve(
            Font("A", new[] { "B", "C" }),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("Segoe UI", family);
        Assert.True(HasWarning(warnings, WarnFont), "W-FONT expected when the app default is used");
    }

    // T40: fontAsset that fails to load falls through to family (installed) and raises W-FONT.
    [Fact]
    public void Resolve_FontAssetFails_FallsThroughToFamilyAndRaisesWFont()
    {
        var catalog = new FakeCatalog(installed: new[] { "Installed" }); // bad.ttf is not loadable
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["fonts/bad.ttf"] = new byte[] { 0x00, 0x01, 0x02 },
        };
        string family = FontResolver.Resolve(
            Font("Installed", fontAsset: "fonts/bad.ttf"),
            catalog,
            assets,
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("Installed", family);
        Assert.True(HasWarning(warnings, WarnFont), "W-FONT expected when fontAsset fails");
    }

    // sec 3.4 order: a fontAsset that loads wins over an installed family of the same request.
    [Fact]
    public void Resolve_FontAssetLoads_TakesPrecedenceOverFamily()
    {
        var catalog = new FakeCatalog(
            installed: new[] { "Installed" },
            loadable: new Dictionary<string, string> { ["fonts/good.ttf"] = "AssetFamily" });
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["fonts/good.ttf"] = new byte[] { 0x00, 0x01, 0x00, 0x00 },
        };
        string family = FontResolver.Resolve(
            Font("Installed", fontAsset: "fonts/good.ttf"),
            catalog,
            assets,
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("AssetFamily", family);
        Assert.False(HasWarning(warnings, WarnFont));
    }

    // Fake rasterizer: returns a solid W x H block of one colour, records the call.
    // S40 sec 3.4: a missing vendor font with a downloadable static substitute resolves to the substitute, no W-FONT.
    [Fact]
    public void Resolve_MissingVendorFontWithStaticSubstituteInstalled_UsesSubstitute()
    {
        var catalog = new FakeCatalog(installed: new[] { "Russo One" });
        string family = FontResolver.Resolve(
            Font("RACE SPACE"),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("Russo One", family);
        Assert.False(HasWarning(warnings, WarnFont));
    }

    // S40 sec 3.4: the original family still wins over the substitute when it is installed.
    [Fact]
    public void Resolve_VendorFontAndSubstituteInstalled_UsesOriginalFamily()
    {
        var catalog = new FakeCatalog(installed: new[] { "RACE SPACE", "Russo One" });
        string family = FontResolver.Resolve(
            Font("RACE SPACE"),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("RACE SPACE", family);
        Assert.False(HasWarning(warnings, WarnFont));
    }

    // S40 sec 3.4: non-static substitutes (variable fonts, not downloadable) are not used.
    [Fact]
    public void Resolve_MissingVendorFontWithNonStaticSubstituteInstalled_DoesNotUseSubstitute()
    {
        var catalog = new FakeCatalog(installed: new[] { "Roboto" });
        string family = FontResolver.Resolve(
            Font("HarmonyOS Sans"),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("Segoe UI", family);
        Assert.True(HasWarning(warnings, WarnFont));
    }

    // S40 sec 3.4: the substitute wins over the theme fallback list; without it the fallback list still works.
    [Fact]
    public void Resolve_SubstituteWinsOverFallbackList()
    {
        var catalog = new FakeCatalog(installed: new[] { "Fallback", "Russo One" });
        string family = FontResolver.Resolve(
            Font("RACE SPACE", new[] { "Fallback" }),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("Russo One", family);
        Assert.False(HasWarning(warnings, WarnFont));

        var noSubstitute = new FakeCatalog(installed: new[] { "Fallback" });
        string fallback = FontResolver.Resolve(
            Font("RACE SPACE", new[] { "Fallback" }),
            noSubstitute,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings2);

        Assert.Equal("Fallback", fallback);
        Assert.False(HasWarning(warnings2, WarnFont));
    }

    // S40 sec 3.4: null or empty family does not throw and falls back as before.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Resolve_NullOrEmptyFamily_DoesNotThrow(string? family)
    {
        var catalog = new FakeCatalog(installed: new[] { "B" });
        string resolved = FontResolver.Resolve(
            Font(family!, new[] { "B" }),
            catalog,
            new Dictionary<string, byte[]>(StringComparer.Ordinal),
            out IReadOnlyList<OpenThemeWarning> warnings);

        Assert.Equal("B", resolved);
        Assert.False(HasWarning(warnings, WarnFont));
    }

    private sealed class BlockRasterizer : ITextRasterizer
    {
        private readonly int _w;
        private readonly int _h;
        private readonly uint _argb;

        public BlockRasterizer(int w, int h, uint argb)
        {
            _w = w;
            _h = h;
            _argb = argb;
        }

        public int CallCount { get; private set; }

        public Bgra32Image? Draw(string text, string family, double sizePx, uint argb)
        {
            CallCount++;
            var pixels = new uint[_w * _h];
            Array.Fill(pixels, _argb);
            return new Bgra32Image(_w, _h, pixels);
        }
    }

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) =>
            throw new InvalidOperationException("no image assets in label tests");
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    private static OpenLabelElement Label(string align, int x, int y) => new()
    {
        Kind = "label",
        Id = "lbl",
        Title = string.Empty,
        X = x,
        Y = y,
        Visible = true,
        Rotation = 0,
        Alpha = 255,
        Binding = null,
        Text = "T",
        Width = 0,
        Font = WithAlign(Font("Segoe UI"), align),
    };

    private static OpenFont WithAlign(OpenFont f, string align)
    {
        f.Align = align;
        return f;
    }

    private static OpenThemeDocument DocWith(OpenLabelElement label) => new()
    {
        SchemaVersion = "1.0",
        Name = "Label",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = 64, Height = 64 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = new OpenElement[] { label },
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    // OpenThemeRenderer takes an optional ITextRasterizer (architecture: text injected like images).
    // Looked up via reflection so this test file still compiles before the ctor exists; the assert below is the RED.
    private static Bgra32Image RenderWithRasterizer(OpenThemeDocument doc, ITextRasterizer rasterizer)
    {
        var renderer = new OpenThemeRenderer(new NoImages(), rasterizer);
        return renderer.Render(doc, new NoData(), new DateTime(2026, 11, 13, 12, 0, 0));
    }

    // Bounding box of pixels equal to the block colour; asserts the block was drawn at all.
    private static (int MinX, int MaxX, int MinY, int MaxY, int Count) BlockBox(Bgra32Image frame, uint colour)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, count = 0;
        for (int y = 0; y < frame.Height; y++)
        {
            for (int x = 0; x < frame.Width; x++)
            {
                if (frame.GetPixel(x, y) != colour) continue;
                count++;
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }
        }
        return (minX, maxX, minY, maxY, count);
    }

    private const uint BlockColour = 0xFFFF0000u; // opaque red, not present in the black background
    private const int BlockW = 10;
    private const int BlockH = 6;
    private const int AnchorX = 20;
    private const int AnchorY = 5;

    // sec 3.4 left: width 0 -> x + pad (size 24 -> 4, orig 1/6 em) is the left edge -> block spans AnchorX+4 .. AnchorX+4+W-1.
    [Fact]
    public void Label_AlignLeft_BlockStartsAtAnchorX()
    {
        var raster = new BlockRasterizer(BlockW, BlockH, BlockColour);
        Bgra32Image frame = RenderWithRasterizer(DocWith(Label("left", AnchorX, AnchorY)), raster);

        var box = BlockBox(frame, BlockColour);
        Assert.Equal(1, raster.CallCount);
        Assert.Equal(BlockW * BlockH, box.Count);
        Assert.Equal(AnchorX + 4, box.MinX);
        Assert.Equal(AnchorX + 4 + BlockW - 1, box.MaxX);
        Assert.Equal(BlockH, box.MaxY - box.MinY + 1);
    }

    // sec 3.4 center: x is the centre of the text -> block spans AnchorX-W/2 .. AnchorX-W/2+W-1 (5..14).
    [Fact]
    public void Label_AlignCenter_BlockCentredOnAnchorX()
    {
        var raster = new BlockRasterizer(BlockW, BlockH, BlockColour);
        Bgra32Image frame = RenderWithRasterizer(DocWith(Label("center", AnchorX, AnchorY)), raster);

        var box = BlockBox(frame, BlockColour);
        Assert.Equal(1, raster.CallCount);
        Assert.Equal(BlockW * BlockH, box.Count);
        int expectedMinX = AnchorX - BlockW / 2; // 15
        Assert.Equal(expectedMinX, box.MinX);
        Assert.Equal(expectedMinX + BlockW - 1, box.MaxX);
        Assert.Equal(BlockH, box.MaxY - box.MinY + 1);
    }

    // sec 3.4 right: width 0 -> x - pad (size 24 -> 4) is the right edge -> block spans AnchorX-4-W .. AnchorX-5.
    [Fact]
    public void Label_AlignRight_BlockEndsAtAnchorX()
    {
        var raster = new BlockRasterizer(BlockW, BlockH, BlockColour);
        Bgra32Image frame = RenderWithRasterizer(DocWith(Label("right", AnchorX, AnchorY)), raster);

        var box = BlockBox(frame, BlockColour);
        Assert.Equal(1, raster.CallCount);
        Assert.Equal(BlockW * BlockH, box.Count);
        Assert.Equal(AnchorX - 4 - BlockW, box.MinX);
        Assert.Equal(AnchorX - 4 - 1, box.MaxX);
        Assert.Equal(BlockH, box.MaxY - box.MinY + 1);
    }
}
