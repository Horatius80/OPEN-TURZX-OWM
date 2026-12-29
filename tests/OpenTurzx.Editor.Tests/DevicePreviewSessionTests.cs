// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// S11 4.2 / A25 (E30) device preview to a fake sink; P03 frame pixels == editor render before S02 encoding.
// RED in E4b: DevicePreviewSession is a stub (Start returns not started, LastRendered null).
public sealed class DevicePreviewSessionTests
{
    // Fake device: records every frame and models the active theme the device shows.
    private sealed class FakePreviewSink : IPreviewDeviceSink
    {
        public bool IsConnected { get; set; } = true;
        public string? ActiveThemeName { get; set; } = "library-theme";
        public string? Displayed { get; private set; } = "library-theme";
        public List<FrameDecision> Frames { get; } = new();
        public int RestoreCount { get; private set; }

        public void ShowPreview(FrameDecision frame)
        {
            Frames.Add(frame);
            Displayed = "preview";
        }

        public void RestoreActiveTheme()
        {
            RestoreCount++;
            Displayed = ActiveThemeName;
        }
    }

    private static PreviewRenderer NewRenderer() => new(new PreviewImageDecoder(), new PreviewTextRasterizer());

    private static Bgra32Image EditorRender(OpenThemeDocument doc, IRenderData data) =>
        new OpenThemeRenderer(new PreviewImageDecoder(), new PreviewTextRasterizer()).Render(doc, data, PreviewTestKit.Now);

    private static TelemetrySampleSource FakeData() => new(TelemetrySourceMode.Fake) { T = PreviewTestKit.T0 };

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

    [Fact]
    public void A25_Start_SendsS02EncodingOfEditorRender()
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(0);
        TelemetrySampleSource data = FakeData();
        var sink = new FakePreviewSink();
        var session = new DevicePreviewSession(NewRenderer(), sink);

        PreviewStartResult result = session.Start(doc, data, PreviewTestKit.Now);

        Assert.True(result.Started);
        Assert.Null(result.DisabledReason);
        Assert.True(session.IsActive);
        Assert.Single(sink.Frames);
        byte[] expected = new DeltaEncoder().Encode(null, EditorRender(doc, data)).Bytes;
        Assert.NotEmpty(expected);
        Assert.Equal(FrameDecisionKind.Full, sink.Frames[0].Kind);
        Assert.Equal(expected, sink.Frames[0].Bytes);
        Assert.Equal("preview", sink.Displayed);
    }

    [Fact]
    public void A25_Stop_RestoresPreviousTheme()
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(1);
        var sink = new FakePreviewSink();
        var session = new DevicePreviewSession(NewRenderer(), sink);
        Assert.True(session.Start(doc, FakeData(), PreviewTestKit.Now).Started);
        Assert.Equal("preview", sink.Displayed);

        session.Stop();

        Assert.False(session.IsActive);
        Assert.Equal(1, sink.RestoreCount);
        Assert.Equal("library-theme", sink.Displayed);
    }

    [Fact]
    public void A25_NoDevice_IsDisabledWithReason()
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(0);
        var session = new DevicePreviewSession(NewRenderer(), null);

        PreviewStartResult result = session.Start(doc, FakeData(), PreviewTestKit.Now);

        Assert.False(result.Started);
        Assert.NotNull(result.DisabledReason);
        Assert.False(string.IsNullOrWhiteSpace(result.DisabledReason));
        Assert.False(session.IsActive);
    }

    [Fact]
    public void A25_DisconnectedDevice_IsDisabledWithReasonAndSendsNothing()
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(0);
        var sink = new FakePreviewSink { IsConnected = false };
        var session = new DevicePreviewSession(NewRenderer(), sink);

        PreviewStartResult result = session.Start(doc, FakeData(), PreviewTestKit.Now);

        Assert.False(result.Started);
        Assert.False(string.IsNullOrWhiteSpace(result.DisabledReason));
        Assert.False(session.IsActive);
        Assert.Empty(sink.Frames);
        Assert.Equal(0, sink.RestoreCount);
    }

    [Fact]
    public void P03_PreviewFramePixels_EqualEditorRenderBeforeEncoding()
    {
        OpenThemeDocument doc = PreviewTestKit.Fixture(0);
        TelemetrySampleSource data = FakeData();
        var sink = new FakePreviewSink();
        var session = new DevicePreviewSession(NewRenderer(), sink);
        Assert.True(session.Start(doc, data, PreviewTestKit.Now).Started);

        Bgra32Image? sent = session.LastRendered;

        Assert.NotNull(sent);
        Bgra32Image expected = EditorRender(doc, data);
        Assert.Equal(0, DiffCount(expected, sent!));
        Assert.Equal(64, sent!.Width);
        Assert.Equal(64, sent.Height);
    }
}
