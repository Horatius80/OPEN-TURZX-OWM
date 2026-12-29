// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T762 (PM A-071): production IImageFitter, scale to cover + centre crop into a temp copy with the same file name.
public sealed class WicImageFitterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "OpenTurzx", "fit-test", Guid.NewGuid().ToString("N"));
    private string? _fitted;

    public WicImageFitterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (_fitted != null) Directory.Delete(Path.GetDirectoryName(_fitted)!, recursive: true);
        Directory.Delete(_dir, recursive: true);
    }

    private string WriteImage(string name, int w, int h, BitmapEncoder enc)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i++) px[i] = (byte)(i % 4 == 3 ? 255 : i % 251);
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        enc.Frames.Add(BitmapFrame.Create(bmp));
        string path = Path.Combine(_dir, name);
        using var fs = File.Create(path);
        enc.Save(fs);
        return path;
    }

    private static (int W, int H, BitmapDecoder Decoder) Read(string path)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(path));
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        return (dec.Frames[0].PixelWidth, dec.Frames[0].PixelHeight, dec);
    }

    private void AssertFitted(string source, Type decoderType)
    {
        byte[] before = File.ReadAllBytes(source);

        _fitted = new WicImageFitter().FitToPanel(source, 64, 64);

        Assert.NotNull(_fitted);
        Assert.NotEqual(source, _fitted);
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), "OpenTurzx", "fit") + Path.DirectorySeparatorChar, _fitted);
        Assert.Equal(Path.GetFileName(source), Path.GetFileName(_fitted));
        var (w, h, dec) = Read(_fitted!);
        Assert.Equal((64, 64), (w, h));
        Assert.IsType(decoderType, dec);
        Assert.Equal(before, File.ReadAllBytes(source));
    }

    [Fact]
    public void OversizedPng_OutputIsExactlyPanelSize_SameFileName() =>
        AssertFitted(WriteImage("big.png", 200, 100, new PngBitmapEncoder()), typeof(PngBitmapDecoder));

    [Theory]
    [InlineData(10, 10)]
    [InlineData(1000, 300)]
    [InlineData(1, 1)]
    public void OtherSizes_OutputIsExactlyPanelSize(int w, int h) =>
        AssertFitted(WriteImage("src.PNG", w, h, new PngBitmapEncoder()), typeof(PngBitmapDecoder));

    [Fact]
    public void Jpeg_StaysJpeg() =>
        AssertFitted(WriteImage("photo.jpg", 200, 100, new JpegBitmapEncoder()), typeof(JpegBitmapDecoder));

    [Fact]
    public void CorruptFile_ReturnsNull()
    {
        string path = Path.Combine(_dir, "bad.png");
        File.WriteAllText(path, "not an image");
        byte[] before = File.ReadAllBytes(path);

        Assert.Null(new WicImageFitter().FitToPanel(path, 64, 64));
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void AlreadyExactSize_ReturnsSamePath_FileUntouched()
    {
        string path = WriteImage("exact.png", 64, 64, new PngBitmapEncoder());
        byte[] before = File.ReadAllBytes(path);
        DateTime written = File.GetLastWriteTimeUtc(path);

        Assert.Equal(path, new WicImageFitter().FitToPanel(path, 64, 64));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void MissingFile_ReturnsNull() =>
        Assert.Null(new WicImageFitter().FitToPanel(Path.Combine(_dir, "none.png"), 64, 64));

    [Theory]
    [InlineData(0, 64)]
    [InlineData(64, -1)]
    public void NonPositivePanel_ReturnsNull(int w, int h) =>
        Assert.Null(new WicImageFitter().FitToPanel(WriteImage("ok.png", 10, 10, new PngBitmapEncoder()), w, h));
}
