// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S11 P01, P02, P04 (E4b parity). P01 and P04 are RED until PreviewRenderer delegates to OpenThemeRenderer.
public sealed class PreviewParityTests
{
    private static int DiffCount(Bgra32Image a, Bgra32Image b)
    {
        Assert.Equal(a.Width, b.Width);
        Assert.Equal(a.Height, b.Height);
        Assert.Equal(a.Pixels.Length, b.Pixels.Length);
        int diff = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
        {
            if (a.Pixels[i] != b.Pixels[i]) diff++;
        }
        return diff;
    }

    private static int DistinctColours(Bgra32Image img) => img.Pixels.Distinct().Count();

    // P01: editor canvas render (buffer, no screen capture) == app path through the same Core renderer.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void P01_FixtureTheme_EditorRenderEqualsAppRenderPixels(int index)
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(index);
        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };

        Bgra32Image editor = new PreviewRenderer(new PreviewImageDecoder(), new PreviewTextRasterizer())
            .Render(doc, data, PreviewTestKit.Now);
        // App path: same theme, same telemetry, same time, same Core OpenThemeRenderer.
        Bgra32Image app = new OpenThemeRenderer(new PreviewImageDecoder(), new PreviewTextRasterizer())
            .Render(doc, data, PreviewTestKit.Now);

        Assert.Equal(64, editor.Width);
        Assert.Equal(64, editor.Height);
        Assert.Equal(0, DiffCount(app, editor));
        Assert.True(DistinctColours(editor) > 1, "fixture must draw something beyond the background");
    }

    // P02 guard: the editor assembly references the Core renderer and has no drawing-API types of its own.
    [Fact]
    public void P02_EditorAssembly_ReferencesCoreRendererAndHasNoDrawRoutines()
    {
        Assembly editor = typeof(PreviewRenderer).Assembly;
        using var stream = File.OpenRead(editor.Location);
        using var pe = new PEReader(stream);
        MetadataReader md = pe.GetMetadataReader();

        HashSet<string> assemblyRefs = md.AssemblyReferences
            .Select(h => md.GetString(md.GetAssemblyReference(h).Name))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("OpenTurzx.Core", assemblyRefs);

        var typeRefs = md.TypeReferences
            .Select(h => md.GetTypeReference(h))
            .Select(t => (Ns: md.GetString(t.Namespace), Name: md.GetString(t.Name)))
            .ToList();
        Assert.NotEmpty(typeRefs);
        Assert.Contains(typeRefs, t => t.Ns == "OpenTurzx.Core.Render" && t.Name == "OpenThemeRenderer");

        string[] bannedNamespaces = { "System.Windows.Media", "System.Windows.Media.Imaging", "System.Drawing", "SkiaSharp" };
        string[] bannedNames = { "DrawingContext", "WriteableBitmap", "RenderTargetBitmap", "SKCanvas", "SKBitmap", "Graphics", "Bitmap" };
        var hits = typeRefs
            .Where(t => bannedNamespaces.Contains(t.Ns) || bannedNames.Contains(t.Name))
            .Select(t => $"{t.Ns}.{t.Name}")
            .ToList();
        Assert.Empty(hits);
    }

    // P04: zoom is view-only. Model bytes and the device frame stay identical.
    [Fact]
    public void P04_ZoomChange_LeavesModelAndDeviceFrameUnchanged()
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(0);
        string modelBefore = PreviewTestKit.ThemeJson(doc);
        Assert.NotEmpty(modelBefore);
        var data = new TelemetrySampleSource(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };
        var sink = new FakePreviewSink();
        var session = new DevicePreviewSession(new PreviewRenderer(new PreviewImageDecoder(), new PreviewTextRasterizer()), sink);

        Assert.True(session.Start(doc, data, PreviewTestKit.Now).Started);
        byte[] frameBefore = sink.Frames[^1].Bytes;
        Bgra32Image renderBefore = session.LastRendered!;
        Assert.NotEmpty(frameBefore);

        var view = new ViewTransform();
        view.SetZoomPercent(300);
        Assert.Equal(3.0, view.Zoom);

        Assert.Equal(modelBefore, PreviewTestKit.ThemeJson(doc));

        session.Stop();
        Assert.True(session.Start(doc, data, PreviewTestKit.Now).Started);
        byte[] frameAfter = sink.Frames[^1].Bytes;

        Assert.Equal(frameBefore, frameAfter);
        Assert.Equal(0, DiffCount(renderBefore, session.LastRendered!));
    }

    // Records frames sent to the fake device; no real device involved.
    private sealed class FakePreviewSink : IPreviewDeviceSink
    {
        public bool IsConnected => true;
        public string? ActiveThemeName => "library-theme";
        public List<OpenTurzx.Core.Frames.FrameDecision> Frames { get; } = new();

        public void ShowPreview(OpenTurzx.Core.Frames.FrameDecision frame) => Frames.Add(frame);

        public void RestoreActiveTheme()
        {
        }
    }
}
