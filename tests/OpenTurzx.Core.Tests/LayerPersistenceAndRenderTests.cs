// SPDX-License-Identifier: GPL-3.0-or-later
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Core.Tests;

public sealed class LayerPersistenceAndRenderTests
{
    private sealed class DummyDecoder : IImageDecoder
    {
        public Bgra32Image Decode(string assetName, byte[] bytes) =>
            new(10, 10, Enumerable.Repeat(0xFFFF0000u, 100).ToArray());
    }

    private sealed class EmptyRenderData : IRenderData
    {
        public double? GetValue(string key) => null;
        public IReadOnlyList<double> GetHistory(string key) => Array.Empty<double>();
    }

    [Fact]
    public void LayersAndLock_RoundTripThroughWriterAndLoader()
    {
        var doc = new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "LayersTest",
            Canvas = new OpenCanvas { Width = 480, Height = 1920 },
            Background = "#000000",
            Layers = new[]
            {
                new OpenLayer { Id = "bg", Name = "Background", Visible = true, Locked = true, IsBackground = true },
                new OpenLayer { Id = "layer-1", Name = "Graphics", Visible = false, Locked = false, Collapsed = true },
            },
            Elements = new OpenElement[]
            {
                new OpenBarElement
                {
                    Kind = "bar", Id = "b1", Title = "Bar", X = 10, Y = 10, Visible = true,
                    Locked = true, LayerId = "layer-1", Alpha = 255, Direction = "ltr",
                    Length = 100, Thickness = 20, FillColor = "#00FF00", TrackColor = "#222222",
                    FillAlpha = 255, TrackAlpha = 255, TrackVisible = true, TrackFilled = true,
                    Binding = new OpenBinding { Key = "cpu.usage", Sub = "", Min = 0, Max = 100 },
                },
            },
        };

        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        ms.Position = 0;
        var loaded = OpenThemeLoader.Load(ms);

        Assert.Equal(2, loaded.Layers.Count);
        Assert.Equal("bg", loaded.Layers[0].Id);
        Assert.True(loaded.Layers[0].IsBackground);
        Assert.True(loaded.Layers[0].Locked);
        Assert.Equal("layer-1", loaded.Layers[1].Id);
        Assert.Equal("Graphics", loaded.Layers[1].Name);
        Assert.False(loaded.Layers[1].Visible);
        Assert.True(loaded.Layers[1].Collapsed);

        Assert.Single(loaded.Elements);
        Assert.True(loaded.Elements[0].Locked);
        Assert.Equal("layer-1", loaded.Elements[0].LayerId);
    }

    [Fact]
    public void Renderer_SkipsElementsInHiddenLayer()
    {
        var bar = new OpenBarElement
        {
            Kind = "bar", Id = "b1", Title = "Bar", X = 0, Y = 0, Visible = true,
            LayerId = "layer-1", Alpha = 255, Direction = "ltr",
            Length = 64, Thickness = 64, FillColor = "#00FF00", TrackColor = "#00FF00",
            FillAlpha = 255, TrackAlpha = 255, TrackVisible = true, TrackFilled = true,
            Binding = new OpenBinding { Key = "cpu.usage", Sub = "", Min = 0, Max = 100 },
        };
        var doc = new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = "HiddenLayerRender",
            Canvas = new OpenCanvas { Width = 64, Height = 64 },
            Background = "#000000",
            Layers = new[]
            {
                new OpenLayer { Id = "bg", Name = "Background", Visible = true, IsBackground = true },
                new OpenLayer { Id = "layer-1", Name = "Layer 1", Visible = false },
            },
            Elements = new OpenElement[] { bar },
        };

        var renderer = new OpenThemeRenderer(new DummyDecoder());
        var hiddenFrame = renderer.Render(doc, new EmptyRenderData(), DateTime.UnixEpoch);
        Assert.Equal(0xFF000000u, hiddenFrame.GetPixel(10, 10));

        doc.Layers[1].Visible = true;
        var visibleFrame = renderer.Render(doc, new EmptyRenderData(), DateTime.UnixEpoch);
        Assert.NotEqual(0xFF000000u, visibleFrame.GetPixel(10, 10));
    }
}
