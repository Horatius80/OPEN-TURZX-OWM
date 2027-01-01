// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using OpenTurzx.App.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T1265 (R5-A7, R5-A8): swallowed render and font load failures leave a warning with the exception type.
public sealed class ImagingLogT1265Tests
{
    // Listeners are process global: keep only what this thread writes.
    private sealed class Capture : TraceListener
    {
        private readonly int _owner = Environment.CurrentManagedThreadId;
        public readonly StringBuilder Text = new();

        public Capture() => Trace.Listeners.Add(this);

        public override void Write(string? message)
        {
            if (Environment.CurrentManagedThreadId == _owner) Text.Append(message);
        }

        public override void WriteLine(string? message) => Write(message);

        protected override void Dispose(bool disposing)
        {
            Trace.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void Thumbnail_RenderFails_LogsOncePerTheme()
    {
        // A hand element decodes its asset unchecked, so a bare PNG signature makes the whole render fail.
        var doc = new OpenThemeDocument
        {
            Name = "broken",
            Canvas = new OpenCanvas { Width = 480, Height = 1920 },
            Background = "#FF000000",
            Elements = new List<OpenElement> { new OpenHandElement { Kind = "hand", Id = "h", Title = "h", Visible = true, Source = "bg.png" } },
            Assets = new Dictionary<string, byte[]> { ["bg.png"] = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A } },
        };
        using var rasterizer = new WpfTextRasterizer();
        var renderer = new ThemeThumbnailRenderer(new OpenThemeRenderer(new WicImageDecoder(), rasterizer),
            new TelemetrySampleSource(TelemetrySourceMode.Fake), DateTime.Now);
        using var trace = new Capture();

        Bgra32Image first = renderer.Get(doc, 48, 192);
        renderer.Get(doc, 48, 192);

        Assert.Equal(ThemeThumbnailRenderer.Placeholder(48, 192).Pixels, first.Pixels);
        Assert.Equal(1, trace.Text.ToString().Split("thumbnail render: ").Length - 1);
    }

    [Fact]
    public void FontAsset_Unreadable_IsLogged()
    {
        using var trace = new Capture();

        bool loaded = new WpfFontCatalog().TryLoadAsset("assets/bad.ttf",
            new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x11, 0x22, 0x33 }, out string family);

        Assert.False(loaded);
        Assert.Equal("", family);
        Assert.Contains("font asset: ", trace.Text.ToString());
    }
}
