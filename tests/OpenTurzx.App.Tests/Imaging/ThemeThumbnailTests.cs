// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// S14 U10 ThemeThumbnailRenderer unit tests (RED). No window, no screen capture (only the gallery-load test uses the shared UI thread).
[Collection("Views")] // ThemeThumbnails.FolderOf is shared static state
public sealed class ThemeThumbnailTests
{
    private static readonly DateTime Now = new(2026, 11, 15, 12, 0, 0);

    [Fact]
    public void Render_OpenThemeSample_ToRequestedSize_KeepingAspectLetterboxed()
    {
        // 100x100 canvas into a 300x100 panel: 100x100 picture centred, letterbox bars left and right.
        var doc = Sample(100, 100, "#FF0000");
        Bgra32Image thumb = NewRenderer().Get(doc, 300, 100);

        Assert.Equal(300, thumb.Width);
        Assert.Equal(100, thumb.Height);
        Assert.Equal(300 * 100, thumb.Pixels.Length);

        uint leftBar = thumb.GetPixel(0, 50);
        uint centre = thumb.GetPixel(150, 50);
        Assert.Equal(leftBar, thumb.GetPixel(299, 50));
        Assert.NotEqual(leftBar, centre);

        uint native = new OpenThemeRenderer(new NoImages()).Render(doc, new NoData(), Now).GetPixel(50, 50);
        Assert.Equal(native, centre);
    }

    [Fact]
    public void Render_TallPanel_LetterboxesTopAndBottom()
    {
        var doc = Sample(100, 100, "#FF0000");
        Bgra32Image thumb = NewRenderer().Get(doc, 100, 300);

        Assert.Equal(100, thumb.Width);
        Assert.Equal(300, thumb.Height);
        uint topBar = thumb.GetPixel(50, 0);
        Assert.Equal(topBar, thumb.GetPixel(50, 299));
        Assert.NotEqual(topBar, thumb.GetPixel(50, 150));
    }

    [Fact]
    public void Render_WideTheme1920x480_IntoTallPanel_StaysLandscape_LettersboxesTopAndBottom()
    {
        // S02 2.2a: the thumbnail must use the landscape canvas (1920x480, 4:1), never the rotated 480x1920 buffer.
        // Into a 100x300 box the picture is 100 wide x 25 high: full width, bars top and bottom.
        // A rotated 480x1920 picture would instead be 75 wide x 300 high with bars left and right.
        var doc = Sample(1920, 480, "#FF0000");
        Bgra32Image thumb = NewRenderer().Get(doc, 100, 300);

        Assert.Equal(100, thumb.Width);
        Assert.Equal(300, thumb.Height);
        uint content = thumb.GetPixel(50, 150);
        uint topBar = thumb.GetPixel(50, 5);
        Assert.NotEqual(topBar, content);
        Assert.Equal(topBar, thumb.GetPixel(50, 294));
        Assert.Equal(content, thumb.GetPixel(0, 150));
        Assert.Equal(content, thumb.GetPixel(99, 150));
    }

    [Fact]
    public void Render_SameThemeAndSize_GivesSamePixelHash()
    {
        string first = PixelHash(NewRenderer().Get(Sample(100, 100, "#336699"), 160, 90));
        string second = PixelHash(NewRenderer().Get(Sample(100, 100, "#336699"), 160, 90));

        Assert.Equal(64, first.Length);
        Assert.Equal(first, second);
    }

    [Fact]
    public void Render_UnboundElement_ShowsEd7Placeholder()
    {
        Bgra32Image plain = NewRenderer().Get(Sample(100, 100, "#202020"), 100, 100);
        Bgra32Image withUnbound = NewRenderer().Get(Sample(100, 100, "#202020", UnboundLabel()), 100, 100);

        Assert.Equal(plain.Pixels.Length, withUnbound.Pixels.Length);
        int differing = Enumerable.Range(0, plain.Pixels.Length).Count(i => plain.Pixels[i] != withUnbound.Pixels[i]);
        Assert.True(differing > 0, "An unbound element must draw its ED7 placeholder into the thumbnail.");
    }

    [Fact]
    public void Get_MissingTheme_ReturnsPlaceholderThumbnail_WithoutThrowing()
    {
        Bgra32Image thumb = NewRenderer().Get(null, 160, 90);

        AssertPlaceholder(thumb, 160, 90);
    }

    [Fact]
    public void Get_InvalidTheme_ReturnsPlaceholderThumbnail_WithoutThrowing()
    {
        var invalid = Sample(0, 0, "#FF0000"); // zero-sized canvas is an invalid theme
        Bgra32Image thumb = NewRenderer().Get(invalid, 160, 90);

        AssertPlaceholder(thumb, 160, 90);
    }

    [Fact]
    public void Get_SameThemeAndSize_IsCached_NotRerendered()
    {
        ThemeThumbnailRenderer renderer = NewRenderer();
        var doc = Sample(100, 100, "#336699");

        renderer.Get(doc, 160, 90);
        renderer.Get(doc, 160, 90);
        Assert.Equal(1, renderer.RenderCount);

        // Equal content in a new instance is the same theme (cache keyed by content hash).
        renderer.Get(Sample(100, 100, "#336699"), 160, 90);
        Assert.Equal(1, renderer.RenderCount);

        // Another size is a separate cache entry.
        renderer.Get(doc, 320, 180);
        Assert.Equal(2, renderer.RenderCount);
    }

    // T670 (A-148): the gallery thumbnail of a video theme shows the still cut from the video at import.
    [Theory]
    [InlineData(true, true, 0xFF00FF00u)]
    [InlineData(false, true, 0xFF336699u)] // hidden video layer
    [InlineData(true, false, 0xFF336699u)] // no still asset
    public void Load_VideoTheme_ThumbnailShowsVisibleStill(bool visible, bool hasStill, uint expected)
    {
        string dir = Directory.CreateTempSubdirectory("t670-").FullName;
        var previousFolderOf = ThemeThumbnails.FolderOf;
        ThemeThumbnails.FolderOf = _ => dir;
        try
        {
            var video = new OpenVideoElement
            {
                Kind = "video", Id = "vid", X = 0, Y = 0, Visible = visible, Alpha = 255,
                Source = "clip.mp4", Still = hasStill ? "still.png" : null,
            };
            OpenThemeDocument doc = Sample(100, 100, "#336699", video);
            var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["clip.mp4"] = new byte[] { 0 } };
            if (hasStill)
            {
                var green = new uint[100 * 100];
                Array.Fill(green, 0xFF00FF00u);
                assets["still.png"] = new WicPngEncoder().Encode(new Bgra32Image(100, 100, green));
            }
            doc.Assets = assets;
            using (var zip = new MemoryStream())
            {
                OpenThemeWriter.Save(doc, zip);
                zip.Position = 0;
                using var archive = new ZipArchive(zip);
                archive.ExtractToDirectory(dir);
            }

            using var ui = UiSession.OnApplicationThread();
            var item = ui.Invoke(() =>
            {
                var created = new ThemeItem(0, "video");
                ThemeThumbnails.Load(created, "video");
                return created;
            });
            Assert.True(SpinWait.SpinUntil(() => ui.Invoke(() => item.Thumbnail != ThemeThumbnails.PlaceholderImage), TimeSpan.FromSeconds(20)), "thumbnail not rendered");

            uint centre = ui.Invoke(() =>
            {
                var bitmap = (BitmapSource)item.Thumbnail;
                var pixel = new uint[1];
                bitmap.CopyPixels(new System.Windows.Int32Rect(bitmap.PixelWidth / 2, bitmap.PixelHeight / 2, 1, 1), pixel, 4, 0);
                return pixel[0];
            });
            Assert.Equal(expected, centre);
        }
        finally
        {
            ThemeThumbnails.FolderOf = previousFolderOf;
            Directory.Delete(dir, recursive: true);
        }
    }

    // T1114: a picture still loading under the old net unit mode must not be shown after the mode changed.
    [Fact]
    public void Load_NetUnitChangesWhileLoading_OldModePictureNotShown()
    {
        using var theme = new FolderTheme(Directory.CreateTempSubdirectory("t1114-").FullName);
        using var ui = UiSession.OnApplicationThread();
        NetUnitMode mode = NetUnitMode.Bytes;
        ThemeThumbnails.NetUnitSource = () => mode;
        try
        {
            ThemeItem item = ui.Invoke(() =>
            {
                var created = new ThemeItem(0, "net");
                ThemeThumbnails.Load(created, "net");
                mode = NetUnitMode.Bits; // the UI thread is busy, so the result cannot be applied before this
                return created;
            });

            Assert.True(SpinWait.SpinUntil(() => ui.Invoke(() => item.Chips is { Count: > 0 } chips && chips[0] == "400×200"), TimeSpan.FromSeconds(20)), "theme not loaded");
            Assert.True(ui.Invoke(() => ReferenceEquals(item.Thumbnail, ThemeThumbnails.PlaceholderImage)), "picture of the old mode shown");
        }
        finally { ThemeThumbnails.NetUnitSource = () => NetUnitMode.Bytes; }
    }

    // T1114: themes without network elements give identical pixels in every mode.
    [Fact]
    public void Load_ThemeWithoutNetElements_SamePixelsInEveryMode()
    {
        using var theme = new FolderTheme(Directory.CreateTempSubdirectory("t1114-").FullName, withNet: false);
        using var ui = UiSession.OnApplicationThread();
        var pictures = new List<byte[]>();
        try
        {
            foreach (NetUnitMode mode in Enum.GetValues<NetUnitMode>())
            {
                ThemeThumbnails.NetUnitSource = () => mode;
                ThemeItem item = ui.Invoke(() =>
                {
                    var created = new ThemeItem(0, "plain");
                    ThemeThumbnails.Load(created, "plain");
                    return created;
                });
                Assert.True(SpinWait.SpinUntil(() => ui.Invoke(() => item.Thumbnail != ThemeThumbnails.PlaceholderImage), TimeSpan.FromSeconds(20)), "thumbnail not rendered");
                pictures.Add(ui.Invoke(() =>
                {
                    var bitmap = (BitmapSource)item.Thumbnail;
                    var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
                    bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
                    return pixels;
                }));
            }

            Assert.Equal(4, pictures.Count);
            Assert.All(pictures, p => Assert.Equal(pictures[0], p));
        }
        finally { ThemeThumbnails.NetUnitSource = () => NetUnitMode.Bytes; }
    }

    private static ThemeThumbnailRenderer NewRenderer() =>
        new(new OpenThemeRenderer(new NoImages()), new NoData(), Now);

    private static void AssertPlaceholder(Bgra32Image thumb, int width, int height)
    {
        Assert.Equal(width, thumb.Width);
        Assert.Equal(height, thumb.Height);
        Assert.Equal(width * height, thumb.Pixels.Length);
        Assert.Contains(thumb.Pixels, p => p != 0u);
    }

    private static string PixelHash(Bgra32Image image) =>
        Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(image.Pixels.AsSpan())));

    private static OpenLabelElement UnboundLabel() => new()
    {
        Kind = "label",
        Id = "lbl.unbound",
        Title = "Unbound",
        X = 10,
        Y = 10,
        Visible = true,
        Alpha = 255,
        Binding = null,
        Text = "",
        Font = new OpenFont(),
        Width = 60,
    };

    private static OpenThemeDocument Sample(int width, int height, string background, params OpenElement[] elements) => new()
    {
        SchemaVersion = "1.0",
        Name = "Thumb",
        Author = "Tester",
        Canvas = new OpenCanvas { Width = width, Height = height },
        Background = background,
        RefreshMs = 1000,
        VideoFrameRate = 0,
        Preview = null,
        Elements = elements,
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private sealed class NoImages : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) => throw new NotSupportedException("no images in thumbnail tests");
    }

    private sealed class NoData : IRenderData
    {
        public double? GetValue(string key) => null;

        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }
}

// T1114 fixture: a library theme folder that ThemeThumbnails.FolderOf resolves for every key; restores the hook and deletes it.
internal sealed class FolderTheme : IDisposable
{
    private readonly Func<string, string?>? _previousFolderOf = ThemeThumbnails.FolderOf;
    private readonly string _folder;

    public FolderTheme(string folder, bool withNet = true)
    {
        _folder = Directory.CreateDirectory(folder).FullName;
        using (var zip = new MemoryStream())
        {
            OpenThemeWriter.Save(Document(withNet), zip);
            zip.Position = 0;
            using var archive = new ZipArchive(zip);
            archive.ExtractToDirectory(_folder);
        }
        ThemeThumbnails.FolderOf = _ => _folder;
    }

    // A clock always; a net.down label without its own unit on request.
    public static OpenThemeDocument Document(bool withNet)
    {
        static OpenFont Font() => new() { Family = "Segoe UI", Fallback = Array.Empty<string>(), Size = 32, Align = "left", Color = "#FFFFFFFF" };
        var elements = new List<OpenElement>
        {
            new OpenDateTimeElement { Kind = "datetime", Id = "clock", Title = "clock", X = 10, Y = 100, Visible = true, Alpha = 255, Pattern = "HH:mm:ss", Font = Font(), Width = 300 },
        };
        if (withNet)
            elements.Add(new OpenLabelElement { Kind = "label", Id = "net", Title = "net", X = 10, Y = 10, Visible = true, Alpha = 255, Text = "", Binding = new OpenBinding { Key = "net.down", Sub = "", ShowUnit = true }, Font = Font(), Width = 300 });
        return new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "Net",
            Author = "Tester",
            Canvas = new OpenCanvas { Width = 400, Height = 200 },
            Background = "#FF000000",
            RefreshMs = 1000,
            VideoFrameRate = 0,
            Preview = null,
            Elements = elements,
            Meta = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal),
            Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
        };
    }

    public void Dispose()
    {
        ThemeThumbnails.FolderOf = _previousFolderOf;
        Directory.Delete(_folder, recursive: true);
    }
}
