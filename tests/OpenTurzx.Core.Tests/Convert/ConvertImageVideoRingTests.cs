// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;
using Xunit;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;
using ConvertStatus = OpenTurzx.Core.Conversion.ConvertStatus;

namespace OpenTurzx.Core.Tests.Convert;

/// <summary>S05 sec 8 C07-C10 (image, video, ring, ring edge cases). Fixtures in memory.</summary>
public class ConvertImageVideoRingTests
{
    // ---------- helpers ----------

    private static byte[] BuildTur(string target, string name, int w, int h, int fps, params TurthemeItem[] items)
    {
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme(name, w, h, w < h, fps, items), ms, target);
        return ms.ToArray();
    }

    private static TurthemeTheme LoadTur(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        return TurthemeReader.Read(ms);
    }

    private static OpenThemeDocument LoadOt(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes);
        return OpenThemeLoader.Load(ms);
    }

    private static byte[] SaveOt(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    private static ConvertResult ToOt(byte[] tur) =>
        ThemeConverter.Convert(tur, ConvertDirection.TurToOt);

    private static ConvertResult ToTur(byte[] ot, string target = "4.1.1.2") =>
        ThemeConverter.Convert(ot, ConvertDirection.OtToTur, new OpenTurzx.Core.Conversion.ConvertOptions { Target = target });

    private static byte[] OutputOf(ConvertResult r)
    {
        Assert.NotNull(r.OutputBytes);
        return r.OutputBytes!;
    }

    private static TurthemeMData DataOf(string dataName) => new()
    {
        DataName = dataName,
        QueueLen = 0,
        ShowUnit = false,
        Content = null,
        DataQueue = new List<string>(),
        IsEnabled = true,
    };

    private static OpenThemeDocument EmptyOt(string name, int w, int h, int fps) => new()
    {
        SchemaVersion = "1.0",
        Name = name,
        Author = "",
        Canvas = new OpenCanvas { Width = w, Height = h },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = fps,
        Preview = null,
        Elements = new List<OpenElement>(),
        Meta = new Dictionary<string, System.Text.Json.JsonElement>(),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal),
    };

    private static OpenElement Common(OpenElement e, string kind, string id)
    {
        e.Kind = kind;
        e.Id = id;
        e.Title = "";
        e.Visible = true;
        e.Rotation = 0;
        e.Alpha = 255;
        e.Binding = null;
        return e;
    }

    /// <summary>Minimal PNG: signature, IHDR with width/height (header only is read, no decode), 0x00..0xFF payload.</summary>
    private static byte[] MakePng(int width, int height)
    {
        var bytes = new byte[1024];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(bytes, 12);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        bytes[24] = 8;
        bytes[25] = 2;
        for (int i = 29; i < bytes.Length; i++) bytes[i] = (byte)(i & 0xFF);
        return bytes;
    }

    /// <summary>Asset entry name per S05 sec 4.1: assets/&lt;first 32 lowercase hex of SHA-256&gt;.&lt;ext&gt;.</summary>
    private static string AssetName(byte[] data, string ext) =>
        "assets/" + System.Convert.ToHexString(SHA256.HashData(data)).Substring(0, 32).ToLowerInvariant() + "." + ext;

    /// <summary>ot ring (sec 2.4) with binding; edit applied after the common defaults.</summary>
    private static OpenThemeDocument RingOt(Action<OpenRingElement> edit)
    {
        OpenThemeDocument doc = EmptyOt("Ring", 960, 320, 30);
        var ring = (OpenRingElement)Common(new OpenRingElement
        {
            Diameter = 100,
            Thickness = 11,
            StartAngle = 0,
            Sweep = 270,
            Reverse = false,
            RoundCaps = false,
            TrackVisible = true,
            FillColor = "#FF0000",
            TrackColor = "#202020",
            FillAlpha = 255,
            TrackAlpha = 255,
            Gradient = null,
            Segments = null,
            Border = false,
        }, "ring", "e001");
        ring.Binding = new OpenBinding
        {
            Key = "CPULOAD",
            Sub = "",
            Min = 0,
            Max = 100,
            Invert = false,
            Decimals = null,
            Unit = null,
            ShowUnit = false,
            Fahrenheit = false,
            History = 0,
        };
        edit(ring);
        doc.Elements = new List<OpenElement> { ring };
        return doc;
    }

    // ---------- C07 image ----------

    [Fact]
    public void C07_Image_TurToOt_SizeIsZoomTimesNaturalAndSourceBytesEqual()
    {
        byte[] png = MakePng(64, 32);
        byte[] tur = BuildTur("4.1.1.2", "Image", 960, 320, 30,
            new TurthemeImage
            {
                TypeName = "Image",
                Enabled = true,
                AcceptDataList = new List<string>(),
                Step = 1.5,
                ZoomRate = 2.0,
                Bitmap = png,
            });

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var img = Assert.IsType<OpenImageElement>(Assert.Single(ot.Elements));
        Assert.Equal(128, img.Width);
        Assert.Equal(64, img.Height);
        Assert.True(ot.Assets.TryGetValue(img.Source, out byte[]? source), "image source asset present in zip model");
        Assert.Equal(png, source);
    }

    [Fact]
    public void C07_Image_OtToTur_UniformSizeGivesZoomRateFromNaturalSize()
    {
        byte[] png = MakePng(64, 32);
        string name = AssetName(png, "png");
        OpenThemeDocument doc = EmptyOt("Image", 960, 320, 30);
        doc.Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [name] = png };
        doc.Elements = new List<OpenElement> { Common(new OpenImageElement { Source = name, Width = 128, Height = 64 }, "image", "e001") };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        TurthemeTheme back = LoadTur(OutputOf(r));
        var item = Assert.IsType<TurthemeImage>(Assert.Single(back.Items));
        Assert.Equal("Image", item.TypeName);
        Assert.Equal(2.0, item.ZoomRate);
        Assert.Equal(png, item.Bitmap);
    }

    [Fact]
    public void C07_Image_OtToTur_NonUniformScaleReportsLossImgScale()
    {
        byte[] png = MakePng(64, 32);
        string name = AssetName(png, "png");
        OpenThemeDocument doc = EmptyOt("Image", 960, 320, 30);
        doc.Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [name] = png };
        // 128 / 64 = 2.0 but 40 / 32 = 1.25: not one zoom rate.
        doc.Elements = new List<OpenElement> { Common(new OpenImageElement { Source = name, Width = 128, Height = 40 }, "image", "e001") };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Losses, d => d.Code == "W-LOSS-IMGSCALE");
    }

    // ---------- C08 video ----------

    [Fact]
    public void C08_Video_TurToOt_ExternalPathCropTurnPortraitAndStill()
    {
        byte[] png = MakePng(64, 32);
        byte[] tur = BuildTur("4.1.1.2", "Animation", 960, 320, 30,
            new TurthemeAnimation
            {
                TypeName = "Animation",
                Enabled = true,
                AcceptDataList = new List<string>(),
                FilePath = "videos/clip.mp4",
                Bitmap = png,
                Crop = new TurthemeTransFormInfo { Ret = 0, Rotate = 90, Rect = new TurthemeRect(1, 2, 300, 400) },
                PotritMode = true,
                Ration = 1,
                Direction = 0,
            });

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var v = Assert.IsType<OpenVideoElement>(Assert.Single(ot.Elements));
        Assert.Equal("videos/clip.mp4", v.ExternalPath);
        Assert.Equal(1, v.CropX);
        Assert.Equal(2, v.CropY);
        Assert.Equal(300, v.CropW);
        Assert.Equal(400, v.CropH);
        Assert.Equal(90, v.Turn);
        Assert.True(v.PortraitMode);
        Assert.NotNull(v.Still);
        Assert.True(ot.Assets.TryGetValue(v.Still!, out byte[]? still), "still asset present in zip model");
        Assert.Equal(png, still);
    }

    [Fact]
    public void C08_Video_TurToOt_UnsupportedRotateGivesTurnZeroAndWTurn()
    {
        byte[] tur = BuildTur("4.1.1.2", "Animation", 960, 320, 30,
            new TurthemeAnimation
            {
                TypeName = "Animation",
                Enabled = true,
                AcceptDataList = new List<string>(),
                FilePath = "videos/clip.mp4",
                Crop = new TurthemeTransFormInfo { Ret = 0, Rotate = 45, Rect = new TurthemeRect(1, 2, 300, 400) },
                Ration = 1,
            });

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Warn, toOt.Status);
        Assert.Contains(toOt.Warnings, d => d.Code == "W-TURN");
        var v = Assert.IsType<OpenVideoElement>(Assert.Single(LoadOt(OutputOf(toOt)).Elements));
        Assert.Equal(0, v.Turn);
    }

    [Fact]
    public void C08_Video_RoundTrip_RestoresCropDirectionZeroAndRationOne()
    {
        byte[] png = MakePng(64, 32);
        byte[] tur = BuildTur("4.1.1.2", "Animation", 960, 320, 30,
            new TurthemeAnimation
            {
                TypeName = "Animation",
                Enabled = true,
                AcceptDataList = new List<string>(),
                FilePath = "videos/clip.mp4",
                Bitmap = png,
                Crop = new TurthemeTransFormInfo { Ret = 0, Rotate = 90, Rect = new TurthemeRect(1, 2, 300, 400) },
                PotritMode = true,
                Ration = 1,
                Direction = 0,
            });

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var anim = Assert.IsType<TurthemeAnimation>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal("videos/clip.mp4", anim.FilePath);
        Assert.True(anim.PotritMode);
        Assert.NotNull(anim.Crop);
        Assert.Equal(new TurthemeRect(1, 2, 300, 400), anim.Crop!.Rect);
        Assert.Equal(90, anim.Crop.Rotate);
        Assert.Equal(0, anim.Direction);
        Assert.Equal(1, anim.Ration);
    }

    // ---------- C09 ring ----------

    [Fact]
    public void C09_Ring_TurToOt_ArchBarMapsAnglesThicknessAlphaAndGradient()
    {
        byte[] tur = BuildTur("4.1.1.2", "Ring", 960, 320, 30,
            new TurthemeArchBar
            {
                TypeName = "ArchBar",
                Enabled = true,
                AcceptDataList = new List<string>(),
                MData = DataOf("CPULOAD"),
                StartPer = 50,
                TotalAngel = 270,
                ArchWidth = 11,
                Diameter = 100,
                OwnRevert = true,
                Round = true,
                TrBack = true,
                FrontAlpha = 0,
                BackAlpha = 128,
                UseBlock = true,
                SplitBlockWidth = 0,
                SplitBlankWidth = 0,
                UseGradient = true,
                GradientColor = new TurthemeColor(null, 0xFF00FF00L, 0, 0),
            });

        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);
        OpenThemeDocument ot = LoadOt(OutputOf(toOt));
        var ring = Assert.IsType<OpenRingElement>(Assert.Single(ot.Elements));
        Assert.Equal(180.0, ring.StartAngle);
        Assert.Equal(270.0, ring.Sweep);
        Assert.Equal(11, ring.Thickness);
        Assert.Equal(100, ring.Diameter);
        Assert.True(ring.Reverse);
        Assert.True(ring.RoundCaps);
        Assert.False(ring.TrackVisible);
        Assert.Equal(255, ring.FillAlpha);
        Assert.Equal(128, ring.TrackAlpha);
        // S03 segment-default rule: written theme.json keeps {0,0}; the loaded model keeps {0,0}.
        Assert.True(ring.Raw.TryGetProperty("segments", out System.Text.Json.JsonElement rawSeg));
        Assert.Equal(0.0, rawSeg.GetProperty("arc").GetDouble());
        Assert.Equal(0.0, rawSeg.GetProperty("gap").GetDouble());
        Assert.NotNull(ring.Segments);
        Assert.Equal(0.0, ring.Segments!.Arc);
        Assert.Equal(0.0, ring.Segments.Gap);
        Assert.NotNull(ring.Gradient);
        Assert.Equal("#00FF00", ring.Gradient!.To);
    }

    [Fact]
    public void C09_Ring_OtToTur_RestoresStartPerLegacyAlphaZeroAndBlockFlag()
    {
        byte[] tur = BuildTur("4.1.1.2", "Ring", 960, 320, 30,
            new TurthemeArchBar
            {
                TypeName = "ArchBar",
                Enabled = true,
                AcceptDataList = new List<string>(),
                MData = DataOf("CPULOAD"),
                StartPer = 50,
                TotalAngel = 270,
                ArchWidth = 11,
                Diameter = 100,
                OwnRevert = true,
                Round = true,
                TrBack = true,
                FrontAlpha = 0,
                BackAlpha = 128,
                UseBlock = true,
                SplitBlockWidth = 0,
                SplitBlankWidth = 0,
                UseGradient = true,
                GradientColor = new TurthemeColor(null, 0xFF00FF00L, 0, 0),
            });
        ConvertResult toOt = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        var arch = Assert.IsType<TurthemeArchBar>(Assert.Single(LoadTur(OutputOf(toTur)).Items));
        Assert.Equal(50, arch.StartPer);
        Assert.Equal(270, arch.TotalAngel);
        Assert.Equal(11, arch.ArchWidth);
        Assert.Equal(100, arch.Diameter);
        Assert.True(arch.OwnRevert);
        Assert.True(arch.Round);
        Assert.True(arch.TrBack);
        Assert.Equal((byte)0, arch.FrontAlpha);
        Assert.Equal((byte)128, arch.BackAlpha);
        Assert.True(arch.UseBlock);
        Assert.Equal(0, arch.SplitBlockWidth);
        Assert.Equal(0, arch.SplitBlankWidth);
    }

    // ---------- C10 ring edge cases (ot -> tur) ----------

    [Fact]
    public void C10_RingEdge_NonIntegerStartPerRoundsAndReportsWRound()
    {
        // startAngle 10 / 3.6 = 2.78: not an integer startPer.
        ConvertResult r = ToTur(SaveOt(RingOt(e => e.StartAngle = 10)));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Warnings, d => d.Code == "W-ROUND");
        var arch = Assert.IsType<TurthemeArchBar>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal(3, arch.StartPer);
    }

    [Fact]
    public void C10_RingEdge_FillAlphaZeroBecomesOneAndReportsWAlpha0()
    {
        ConvertResult r = ToTur(SaveOt(RingOt(e => e.FillAlpha = 0)));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Warnings, d => d.Code == "W-ALPHA0");
        var arch = Assert.IsType<TurthemeArchBar>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.Equal((byte)1, arch.FrontAlpha);
    }

    [Fact]
    public void C10_RingEdge_BindingInvertIsDroppedWithLossInvert()
    {
        ConvertResult r = ToTur(SaveOt(RingOt(e => e.Binding!.Invert = true)));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Losses, d => d.Code == "W-LOSS-INVERT");
        Assert.Single(LoadTur(OutputOf(r)).Items);
    }

    [Fact]
    public void C10_RingEdge_FractionalSegmentWidthsRoundAndReportWRound()
    {
        // arc 15.5 -> 16 (both round-half-even and away-from-zero give 16), gap 4 stays 4.
        ConvertResult r = ToTur(SaveOt(RingOt(e => e.Segments = new OpenRingSegments { Arc = 15.5, Gap = 4 })));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.Contains(r.Warnings, d => d.Code == "W-ROUND");
        var arch = Assert.IsType<TurthemeArchBar>(Assert.Single(LoadTur(OutputOf(r)).Items));
        Assert.True(arch.UseBlock);
        Assert.Equal(16, arch.SplitBlockWidth);
        Assert.Equal(4, arch.SplitBlankWidth);
    }
}
