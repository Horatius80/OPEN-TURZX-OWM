// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertOptions = OpenTurzx.Core.Conversion.ConvertOptions;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;
using ConvertStatus = OpenTurzx.Core.Conversion.ConvertStatus;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;

namespace OpenTurzx.Core.Tests.Convert;

/// <summary>S05 sec 8 C23-C25 (assets, bad blobs, video paths), C32 (mapping coverage), C35-C37 (legacy scale).
/// Fixtures in memory. Video files exist only in per-test temp folders (created and deleted by the test).</summary>
public class ConvertAssetsScaleTests
{
    // ---------- helpers ----------

    private static byte[] BuildTur(string name, params TurthemeItem[] items)
    {
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme(name, 960, 320, false, 30, items), ms, "4.1.1.2");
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

    private static ConvertResult ToOt(byte[] tur, ConvertOptions? options = null) =>
        ThemeConverter.Convert(tur, ConvertDirection.TurToOt, options);

    private static ConvertResult ToTur(byte[] ot) =>
        ThemeConverter.Convert(ot, ConvertDirection.OtToTur, new ConvertOptions { Target = "4.1.1.2" });

    private static byte[] OutputOf(ConvertResult r)
    {
        Assert.NotNull(r.OutputBytes);
        return r.OutputBytes!;
    }

    private static bool Has(ConvertResult r, string code) =>
        r.Warnings.Concat(r.Losses).Any(d => d.Code == code);

    private static TurthemeColor Col(uint argb) => new(null, argb, 0, 2);

    private static TurthemeMData DataOf(string dataName) => new()
    {
        DataName = dataName,
        QueueLen = 0,
        ShowUnit = false,
        Content = null,
        DataQueue = new List<string>(),
        IsEnabled = true,
    };

    /// <summary>Minimal PNG: signature, IHDR with width/height (header only is read, no decode), payload.</summary>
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

    /// <summary>Minimal JPEG: FF D8 FF magic, SOF0 segment with height/width (header only is read).</summary>
    private static byte[] MakeJpeg(int width, int height)
    {
        var bytes = new byte[256];
        bytes[0] = 0xFF; bytes[1] = 0xD8; bytes[2] = 0xFF; bytes[3] = 0xC0;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4, 2), 17);
        bytes[6] = 8;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(7, 2), (ushort)height);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(9, 2), (ushort)width);
        for (int i = 11; i < bytes.Length; i++) bytes[i] = (byte)((i * 7) & 0xFF);
        return bytes;
    }

    /// <summary>Asset entry name per S05 sec 4.1: assets/&lt;first 32 lowercase hex of SHA-256&gt;.&lt;ext&gt;.</summary>
    private static string AssetName(byte[] data, string ext) =>
        "assets/" + System.Convert.ToHexString(SHA256.HashData(data)).Substring(0, 32).ToLowerInvariant() + "." + ext;

    private static List<(string Name, long Size, long Packed)> EntryInfo(byte[] zip)
    {
        using var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return z.Entries.Select(e => (Name: e.FullName, Size: e.Length, Packed: e.CompressedLength)).ToList();
    }

    private static byte[] ReadEntry(byte[] zip, string name)
    {
        using var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        ZipArchiveEntry? entry = z.GetEntry(name);
        Assert.NotNull(entry);
        using Stream s = entry!.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Fresh folder under the system temp path. The caller deletes it (try/finally).</summary>
    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ot-c25-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static TurthemeImage ImageItem(byte[] bitmap) => new()
    {
        TypeName = "Image",
        Enabled = true,
        AcceptDataList = new List<string>(),
        Step = 1.5,
        ZoomRate = 1.0,
        Bitmap = bitmap,
    };

    /// <summary>tur Animation (video) item; FilePath is the only varying input.</summary>
    private static TurthemeAnimation VideoItem(string? filePath) => new()
    {
        TypeName = "Animation",
        Enabled = true,
        Hide = false,
        UseGradient = false,
        AcceptDataList = new List<string> { "an" },
        DisplayName = "Video",
        PosX = 10,
        PosY = 20,
        MData = DataOf("StaticText"),
        Step = 1.0,
        ZoomRate = 1.0,
        Bitmap = MakePng(64, 32),
        FilePath = filePath,
    };

    /// <summary>tur StatuBar fed by the given data key (C11 geometry, C35-C37 bar).</summary>
    private static TurthemeStatuBar BarItem(string dataName) => new()
    {
        TypeName = "StatuBar",
        Enabled = true,
        Hide = false,
        UseGradient = false,
        AcceptDataList = new List<string>(),
        DisplayName = "Bar",
        PosX = 10,
        PosY = 20,
        MData = DataOf(dataName),
        Direction = 0,
        TrBack = false,
        OwnUseGradient = false,
        FillBack = true,
        LineWidth = 1,
        Width = 200,
        Height = 30,
        Radius = 4,
        FrontColor = Col(0xFFFF0000),
        FrontAlpha = 255,
        BackColor = Col(0xFF202020),
        BackAlpha = 255,
        GradientColor = default,
        UseSubsection = true,
        SplitBlockWidth = 10,
        SplitBlankWidth = 2,
    };

    private static OpenBarElement OnlyBar(OpenThemeDocument ot)
    {
        var bar = Assert.IsType<OpenBarElement>(Assert.Single(ot.Elements));
        Assert.NotNull(bar.Binding);
        return bar;
    }

    // ---------- C23 asset dedup and hash naming ----------

    [Fact]
    public void C23_IdenticalImages_ShareOneHashNamedEntry_AndJpegGetsJpgExtension()
    {
        byte[] png = MakePng(64, 32);
        byte[] jpg = MakeJpeg(64, 32);
        byte[] tur = BuildTur("Dedup", ImageItem(png), ImageItem((byte[])png.Clone()), ImageItem(jpg));

        ConvertResult r = ToOt(tur);
        Assert.Equal(ConvertStatus.Ok, r.Status);
        byte[] ot = OutputOf(r);

        string pngName = AssetName(png, "png");
        string jpgName = AssetName(jpg, "jpg");
        List<string> names = EntryInfo(ot).Select(e => e.Name).ToList();
        Assert.Equal("theme.json", names[0]);
        List<string> assets = names.Where(n => n.StartsWith("assets/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, assets.Count);
        Assert.Contains(pngName, assets);
        Assert.Contains(jpgName, assets);
        Assert.EndsWith(".jpg", jpgName, StringComparison.Ordinal);
        Assert.Equal(assets.OrderBy(n => n, StringComparer.Ordinal).ToList(), assets);
    }

    [Fact]
    public void C23_AssetEntries_AreStoredNotDeflated_AndBytesEqualInput()
    {
        byte[] png = MakePng(64, 32);
        byte[] jpg = MakeJpeg(64, 32);
        ConvertResult r = ToOt(BuildTur("Stored", ImageItem(png), ImageItem(jpg)));
        Assert.Equal(ConvertStatus.Ok, r.Status);
        byte[] ot = OutputOf(r);

        var assetInfo = EntryInfo(ot).Where(e => e.Name.StartsWith("assets/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, assetInfo.Count);
        foreach (var e in assetInfo)
            Assert.Equal(e.Size, e.Packed);

        Assert.Equal(SHA256.HashData(png), SHA256.HashData(ReadEntry(ot, AssetName(png, "png"))));
        Assert.Equal(SHA256.HashData(jpg), SHA256.HashData(ReadEntry(ot, AssetName(jpg, "jpg"))));
    }

    [Fact]
    public void C23_ReimportOfDedupedAssets_GivesEqualBytes()
    {
        byte[] png = MakePng(64, 32);
        byte[] jpg = MakeJpeg(64, 32);
        ConvertResult toOt = ToOt(BuildTur("Reimport", ImageItem(png), ImageItem((byte[])png.Clone()), ImageItem(jpg)));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        ConvertResult toTur = ToTur(OutputOf(toOt));
        Assert.Equal(ConvertStatus.Ok, toTur.Status);
        List<byte[]?> bitmaps = LoadTur(OutputOf(toTur)).Items.OfType<TurthemeImage>().Select(i => i.Bitmap).ToList();
        Assert.Equal(new[] { png, png, jpg }, bitmaps);
    }

    // ---------- C24 bad blob and asset limits ----------

    [Fact]
    public void C24_BadBlob_FailsFileWithEAssetFormatAndNoOutput()
    {
        byte[] garbage = Enumerable.Range(0, 16).Select(i => (byte)(i * 37 + 5)).ToArray();
        ConvertResult r = ToOt(BuildTur("Bad", ImageItem(garbage)));

        Assert.Equal(ConvertStatus.Failed, r.Status);
        Assert.Contains(r.Errors, d => d.Code == "E-ASSET-FORMAT");
        Assert.Null(r.OutputBytes);
    }

    [Fact]
    public void C24_BadBlob_Lenient_DropsElementWithWAssetDropped()
    {
        byte[] garbage = Enumerable.Range(0, 16).Select(i => (byte)(i * 37 + 5)).ToArray();
        ConvertResult r = ToOt(BuildTur("BadLenient", ImageItem(garbage)), new ConvertOptions { Lenient = true });

        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        Assert.Empty(r.Errors);
        Assert.True(Has(r, "W-ASSET-DROPPED"), "W-ASSET-DROPPED expected");
        Assert.NotNull(r.OutputBytes);
        OpenThemeDocument ot = LoadOt(OutputOf(r));
        Assert.Empty(ot.Elements);
    }

    [Fact]
    public void C24_PngHeader9000x9000_FailsWithEAssetLimit()
    {
        ConvertResult r = ToOt(BuildTur("Limit", ImageItem(MakePng(9000, 9000))));

        Assert.Equal(ConvertStatus.Failed, r.Status);
        Assert.Contains(r.Errors, d => d.Code == "E-ASSET-LIMIT");
        Assert.Null(r.OutputBytes);
    }

    // ---------- C25 video paths ----------

    [Fact]
    public void C25_DefaultRun_NeverOpensVideo_MissingFileGivesNoWarning()
    {
        ConvertResult r = ToOt(BuildTur("Video", VideoItem("clips/missing-clip.mp4")));

        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        Assert.False(Has(r, "W-VIDEO-MISSING"), "default run must not check the file");
        var v = Assert.IsType<OpenVideoElement>(Assert.Single(LoadOt(OutputOf(r)).Elements));
        Assert.Null(v.Source);
        Assert.Equal("clips/missing-clip.mp4", v.ExternalPath);
    }

    [Fact]
    public void C25_BundleVideo_MissingFile_WarnsVideoMissingAndNoSource()
    {
        string dir = NewTempDir();
        try
        {
            ConvertResult r = ToOt(BuildTur("VideoB", VideoItem("clips/missing-clip.mp4")),
                new ConvertOptions { BundleVideo = true, InputDirectory = dir });

            Assert.NotEqual(ConvertStatus.Failed, r.Status);
            Assert.True(Has(r, "W-VIDEO-MISSING"), "W-VIDEO-MISSING expected");
            var v = Assert.IsType<OpenVideoElement>(Assert.Single(LoadOt(OutputOf(r)).Elements));
            Assert.Null(v.Source);
            Assert.Equal("clips/missing-clip.mp4", v.ExternalPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void C25_BundleVideo_ExistingMp4_CopiedToHashAssetAndSetAsSource()
    {
        string dir = NewTempDir();
        try
        {
            byte[] mp4 = Encoding.ASCII.GetBytes("ftypisom-fixture-bytes-0123456789");
            Directory.CreateDirectory(Path.Combine(dir, "clips"));
            File.WriteAllBytes(Path.Combine(dir, "clips", "clip.mp4"), mp4);

            ConvertResult r = ToOt(BuildTur("VideoBundle", VideoItem("clips/clip.mp4")),
                new ConvertOptions { BundleVideo = true, InputDirectory = dir });

            Assert.NotEqual(ConvertStatus.Failed, r.Status);
            Assert.False(Has(r, "W-VIDEO-MISSING"), "existing file must not warn missing");
            byte[] ot = OutputOf(r);
            string name = AssetName(mp4, "mp4");
            var v = Assert.IsType<OpenVideoElement>(Assert.Single(LoadOt(ot).Elements));
            Assert.Equal(name, v.Source);
            Assert.Equal("clips/clip.mp4", v.ExternalPath);
            Assert.Equal(mp4, ReadEntry(ot, name));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("../outside/clip.mp4")]
    [InlineData("C:/abs/clip.mp4")]
    public void C25_OutOfFolderPaths_StayPlainStrings_WithBundleVideo(string path)
    {
        string dir = NewTempDir();
        try
        {
            ConvertResult r = ToOt(BuildTur("Escape", VideoItem(path)),
                new ConvertOptions { BundleVideo = true, InputDirectory = dir });

            Assert.NotEqual(ConvertStatus.Failed, r.Status);
            var v = Assert.IsType<OpenVideoElement>(Assert.Single(LoadOt(OutputOf(r)).Elements));
            Assert.Null(v.Source);
            Assert.Equal(path, v.ExternalPath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void C25_TwoVideoElements_SecondDroppedWithWLossVideoExtra()
    {
        ConvertResult r = ToOt(BuildTur("TwoVideo", VideoItem("clips/a.mp4"), VideoItem("clips/b.mp4")));

        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        Assert.True(Has(r, "W-LOSS-VIDEO-EXTRA"), "W-LOSS-VIDEO-EXTRA expected");
        var v = Assert.IsType<OpenVideoElement>(Assert.Single(LoadOt(OutputOf(r)).Elements));
        Assert.Equal("clips/a.mp4", v.ExternalPath);
    }

    /// <summary>ot document holding one video element whose source is an embedded mp4 asset.</summary>
    private static (OpenThemeDocument Doc, byte[] Mp4) OtWithEmbeddedVideo()
    {
        ConvertResult toOt = ToOt(BuildTur("Embed", VideoItem("clips/a.mp4")));
        Assert.Equal(ConvertStatus.Ok, toOt.Status);

        OpenThemeDocument doc = LoadOt(OutputOf(toOt));
        var v = Assert.IsType<OpenVideoElement>(Assert.Single(doc.Elements));
        byte[] mp4 = Encoding.ASCII.GetBytes("ftypisom-fixture-bytes-0123456789");
        string name = AssetName(mp4, "mp4");
        v.Source = name;
        doc.Assets = new Dictionary<string, byte[]>(doc.Assets, StringComparer.Ordinal) { [name] = mp4 };
        return (doc, mp4);
    }

    [Fact]
    public void C25_OtToTur_SourceWithoutVideoDir_WarnsVideoEmbed()
    {
        (OpenThemeDocument doc, _) = OtWithEmbeddedVideo();

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        Assert.True(Has(r, "W-LOSS-VIDEO-EMBED"), "W-LOSS-VIDEO-EMBED expected");
    }

    [Fact]
    public void C25_OtToTur_WithVideoDir_ExtractsMp4AndSetsAbsoluteFilePath()
    {
        (OpenThemeDocument doc, byte[] mp4) = OtWithEmbeddedVideo();
        string dir = NewTempDir();
        try
        {
            ConvertResult r = ThemeConverter.Convert(SaveOt(doc), ConvertDirection.OtToTur,
                new ConvertOptions { Target = "4.1.1.2", VideoDirectory = dir });

            Assert.NotEqual(ConvertStatus.Failed, r.Status);
            Assert.False(Has(r, "W-LOSS-VIDEO-EMBED"), "with --video-dir the embed warning must not fire");
            string fileName = AssetName(mp4, "mp4").Substring("assets/".Length);
            string extracted = Path.Combine(dir, fileName);
            Assert.True(File.Exists(extracted), "extracted <h>.mp4 expected in video dir");
            Assert.Equal(mp4, File.ReadAllBytes(extracted));
            var anim = Assert.IsType<TurthemeAnimation>(Assert.Single(LoadTur(OutputOf(r)).Items));
            Assert.Equal(Path.GetFullPath(extracted), anim.FilePath);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ---------- C32 mapping coverage (tur -> ot and ot -> tur, one case per S03 kind) ----------

    private static TurthemeItem ItemFor(string kind) => kind switch
    {
        "image" => ImageItem(MakePng(64, 32)),
        "video" => VideoItem("clips/a.mp4"),
        "label" => new TurthemeGraphItem
        {
            TypeName = "Data", Enabled = true, Hide = false, UseGradient = false,
            AcceptDataList = new List<string>(), DisplayName = "Label", PosX = 1, PosY = 2,
            MData = DataOf("CPULOAD"),
        },
        "ring" => new TurthemeArchBar
        {
            TypeName = "ArchBar", Enabled = true, Hide = false, UseGradient = false,
            AcceptDataList = new List<string>(), DisplayName = "Ring", PosX = 1, PosY = 2,
            MData = DataOf("CPULOAD"), ArchWidth = 20, FillBack = true,
        },
        "bar" => BarItem("CPULOAD"),
        "chart" => new TurthemeLine
        {
            TypeName = "Chart", Enabled = true, Hide = false, UseGradient = false,
            AcceptDataList = new List<string>(), DisplayName = "Chart", PosX = 1, PosY = 2,
            MData = DataOf("CPULOAD"),
        },
        "hand" => new TurthemeClock
        {
            TypeName = "Clock", Enabled = true, Hide = false, UseGradient = false,
            AcceptDataList = new List<string>(), DisplayName = "Hand", PosX = 1, PosY = 2,
            MData = DataOf("SECOND"), Bitmap = MakePng(16, 16), Step = 1.0, ZoomRate = 1.0,
            CenterX = 5, CenterY = 6, OX = 1, OY = 2, Angle = 0, EndAngle = 360,
        },
        "datetime" => new TurthemeGraphItem
        {
            TypeName = "Data", Enabled = true, Hide = false, UseGradient = false,
            AcceptDataList = new List<string>(), DisplayName = "Time", PosX = 1, PosY = 2,
            MData = DataOf("TIME"),
        },
        "weather" => new TurthemeGraphItem
        {
            TypeName = "Data", Enabled = true, Hide = false, UseGradient = false,
            AcceptDataList = new List<string>(), DisplayName = "Weather", PosX = 1, PosY = 2,
            MData = DataOf("Weather"),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown S03 kind"),
    };

    /// <summary>Source tur for one kind. The writer never emits GraphClock, so the hand fixture is a 1.1.0.0 file (S04 sec 5).</summary>
    private static byte[] CoverageTur(string kind) => kind == "hand"
        ? OpenTurzx.Core.Tests.Turtheme.TurthemeReaderTests.BuildThemeFile(
            "1.1.0.0", "Coverage-hand", 960, 320, false, 0, new[] { ItemFor("hand") })
        : BuildTur("Coverage-" + kind, ItemFor(kind));

    [Theory]
    [InlineData("image")]
    [InlineData("video")]
    [InlineData("label")]
    [InlineData("ring")]
    [InlineData("bar")]
    [InlineData("chart")]
    [InlineData("hand")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void C32_TurToOt_EveryS03Kind_MapsToItsKind(string kind)
    {
        ConvertResult r = ToOt(CoverageTur(kind));

        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        Assert.Equal(kind, Assert.Single(LoadOt(OutputOf(r)).Elements).Kind);
    }

    [Theory]
    [InlineData("image")]
    [InlineData("video")]
    [InlineData("label")]
    [InlineData("ring")]
    [InlineData("bar")]
    [InlineData("chart")]
    [InlineData("hand")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void C32_OtToTur_EveryS03Kind_ExportsOrDropsWithReport(string kind)
    {
        ConvertResult toOt = ToOt(CoverageTur(kind));
        Assert.NotEqual(ConvertStatus.Failed, toOt.Status);

        ConvertResult r = ToTur(OutputOf(toOt));
        if (kind == "hand")
        {
            Assert.Equal(ConvertStatus.Warn, r.Status);
            Assert.True(Has(r, "W-LOSS-HAND"), "W-LOSS-HAND expected");
            Assert.Empty(LoadTur(OutputOf(r)).Items);
        }
        else
        {
            Assert.NotEqual(ConvertStatus.Failed, r.Status);
            Assert.Single(LoadTur(OutputOf(r)).Items);
        }
    }

    [Fact]
    public void C32_OtToTur_HandIsNotExportable_WarnsWLossHand()
    {
        ConvertResult seed = ToOt(BuildTur("HandSeed", BarItem("CPULOAD")));
        Assert.Equal(ConvertStatus.Ok, seed.Status);
        OpenThemeDocument doc = LoadOt(OutputOf(seed));
        byte[] png = MakePng(16, 16);
        string name = AssetName(png, "png");
        doc.Elements = new List<OpenElement> { new OpenHandElement { Kind = "hand", Id = "h1", Title = "", Visible = true, Alpha = 255, Source = name, Part = "hour" } };
        doc.Assets = new Dictionary<string, byte[]>(doc.Assets, StringComparer.Ordinal) { [name] = png };

        ConvertResult r = ToTur(SaveOt(doc));
        Assert.Equal(ConvertStatus.Warn, r.Status);
        Assert.True(Has(r, "W-LOSS-HAND"), "W-LOSS-HAND expected");
        Assert.DoesNotContain(LoadTur(OutputOf(r)).Items, i => i is TurthemeClock);
    }

    // ---------- C35-C37 legacy scale (S06 sec 2.3 legacyScaleMax) ----------

    [Fact]
    public void C35_CpuClockBar_ImportsMax6000_HalfFilledAt3000()
    {
        ConvertResult r = ToOt(BuildTur("Clock", BarItem("CPUCLOCK")));

        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        OpenBarElement bar = OnlyBar(LoadOt(OutputOf(r)));
        Assert.Equal(6000, bar.Binding!.Max);
        Assert.Equal(0.5, 3000.0 / bar.Binding.Max, 6);
        Assert.DoesNotContain(r.Warnings, d => d.Code == "W-SCALE-KEY");
    }

    [Fact]
    public void C36_TurOtTurOt_KeepsLegacyMax6000()
    {
        ConvertResult ot1 = ToOt(BuildTur("RoundTrip", BarItem("CPUCLOCK")));
        Assert.NotEqual(ConvertStatus.Failed, ot1.Status);
        ConvertResult tur2 = ToTur(OutputOf(ot1));
        Assert.NotEqual(ConvertStatus.Failed, tur2.Status);
        ConvertResult ot2 = ToOt(OutputOf(tur2));

        Assert.Equal(6000, OnlyBar(LoadOt(OutputOf(ot2))).Binding!.Max);
    }

    [Fact]
    public void C36_OtCustomMax200_ExportsWLossMinMax_AndOtTurOtFallsBackTo6000()
    {
        ConvertResult seed = ToOt(BuildTur("Custom", BarItem("CPUCLOCK")));
        Assert.NotEqual(ConvertStatus.Failed, seed.Status);
        OpenThemeDocument doc = LoadOt(OutputOf(seed));
        OnlyBar(doc).Binding!.Max = 200;

        ConvertResult tur = ToTur(SaveOt(doc));
        Assert.NotEqual(ConvertStatus.Failed, tur.Status);
        Assert.True(Has(tur, "W-LOSS-MINMAX"), "W-LOSS-MINMAX expected for custom max");

        // CEO ruling: no marker may be written into manufacturer runtime fields (MData.DataQueue).
        var queues = LoadTur(OutputOf(tur)).Items.SelectMany(i => i.MData?.DataQueue ?? Array.Empty<string>()).ToList();
        Assert.DoesNotContain(queues, q => q.StartsWith("otconv:", StringComparison.Ordinal));

        // Custom max has no tur carrier, so the round trip falls back to the legacy scale.
        ConvertResult back = ToOt(OutputOf(tur));
        Assert.NotEqual(ConvertStatus.Failed, back.Status);
        Assert.Equal(6000, OnlyBar(LoadOt(OutputOf(back))).Binding!.Max);
    }

    [Fact]
    public void C36_ExportOfMaxEqualToLegacyScale_LosesNothing()
    {
        ConvertResult seed = ToOt(BuildTur("Equal", BarItem("CPUCLOCK")));
        Assert.NotEqual(ConvertStatus.Failed, seed.Status);

        ConvertResult tur = ToTur(OutputOf(seed));
        Assert.NotEqual(ConvertStatus.Failed, tur.Status);
        Assert.False(Has(tur, "W-LOSS-MINMAX"), "max equal to legacy scale must not lose data");
    }

    [Fact]
    public void C37_UnknownKey_BindsMax100_WithExactlyOneWScaleKeyWithElementIndex()
    {
        ConvertResult r = ToOt(BuildTur("Unknown", BarItem("NOSUCHKEY")));

        Assert.NotEqual(ConvertStatus.Failed, r.Status);
        Assert.Equal(100, OnlyBar(LoadOt(OutputOf(r))).Binding!.Max);
        var w = Assert.Single(r.Warnings, d => d.Code == "W-SCALE-KEY");
        Assert.NotNull(w.ElementIndex);
    }

    [Fact]
    public void C37_UnknownKey_FailsStrictMode()
    {
        ConvertResult r = ToOt(BuildTur("UnknownStrict", BarItem("NOSUCHKEY")), new ConvertOptions { Strict = true });

        Assert.Equal(ConvertStatus.FailedStrict, r.Status);
        Assert.Null(r.OutputBytes);
    }
}
