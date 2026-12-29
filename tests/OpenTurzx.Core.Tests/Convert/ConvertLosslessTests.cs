// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Buffers.Binary;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;
using ThemeConverter = OpenTurzx.Core.Conversion.ThemeConverter;
using ConvertDirection = OpenTurzx.Core.Conversion.ConvertDirection;
using ConvertOptions = OpenTurzx.Core.Conversion.ConvertOptions;
using ConvertResult = OpenTurzx.Core.Conversion.ConvertResult;
using ConvertStatus = OpenTurzx.Core.Conversion.ConvertStatus;

namespace OpenTurzx.Core.Tests.Convert;

/// <summary>S05 sec 8 C16-C22 (byte-exact C(x), padding, old versions, default target, legacy precedence,
/// ot-tur-ot identity, --no-legacy). Fixtures in memory; C(x) = TurthemeWriter.Write(TurthemeReader.Read(x), version of x).</summary>
public class ConvertLosslessTests
{
    // ---------- helpers ----------

    /// <summary>Test NRBF builder (any version 1.1.0.0 / 1.1.1.0 / 3.1.1.0 / 4.1.1.2). Landscape 960x320, 24 fps.</summary>
    private static byte[] Tur(string ver, params TurthemeItem[] items) =>
        TurthemeReaderTests.BuildThemeFile(ver, "Lossless", 960, 320, true, 24, items);

    private static TurthemeTheme ReadTur(byte[] tur) => TurthemeReader.Read(new MemoryStream(tur));

    /// <summary>C(x): the S04 writer form of x in the given version (sec 3.1).</summary>
    private static byte[] Canon(byte[] tur, string ver)
    {
        TurthemeTheme theme = ReadTur(tur);
        using var ms = new MemoryStream();
        TurthemeWriter.Write(theme, ms, ver);
        return ms.ToArray();
    }

    private static ConvertResult ToOt(byte[] tur, bool noLegacy = false) =>
        ThemeConverter.Convert(tur, ConvertDirection.TurToOt, new ConvertOptions { NoLegacy = noLegacy });

    private static ConvertResult ToTur(byte[] ot, string target = "4.1.1.2") =>
        ThemeConverter.Convert(ot, ConvertDirection.OtToTur, new ConvertOptions { Target = target });

    private static byte[] OutputOf(ConvertResult r)
    {
        Assert.NotNull(r.OutputBytes);
        return r.OutputBytes!;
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

    private static byte[] ReadEntryBytes(ZipArchiveEntry e)
    {
        using Stream s = e.Open();
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    private static string ReadThemeJson(byte[] ot)
    {
        using var zip = new ZipArchive(new MemoryStream(ot), ZipArchiveMode.Read);
        return Encoding.UTF8.GetString(ReadEntryBytes(zip.GetEntry("theme.json")!));
    }

    /// <summary>Adds one unknown root member to theme.json (sec 6 unknown-property preservation).</summary>
    private static byte[] InjectRootUnknown(byte[] ot, string key, int value)
    {
        using var src = new ZipArchive(new MemoryStream(ot), ZipArchiveMode.Read);
        var ms = new MemoryStream();
        using (var dst = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ZipArchiveEntry e in src.Entries)
            {
                byte[] data = ReadEntryBytes(e);
                if (e.FullName == "theme.json")
                {
                    JsonObject root = JsonNode.Parse(Encoding.UTF8.GetString(data))!.AsObject();
                    root[key] = value;
                    data = Encoding.UTF8.GetBytes(root.ToJsonString());
                }
                using Stream s = dst.CreateEntry(e.FullName, CompressionLevel.Optimal).Open();
                s.Write(data);
            }
        }
        return ms.ToArray();
    }

    /// <summary>1 KB blob: PNG signature + IHDR (width, height) then alternating 0x00 / 0xFF bytes.</summary>
    private static byte[] Png(int width, int height)
    {
        var b = new byte[1024];
        byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        sig.CopyTo(b, 0);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8), 13);
        Encoding.ASCII.GetBytes("IHDR").CopyTo(b, 12);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20), height);
        b[24] = 8;
        b[25] = 6;
        for (int i = 33; i < b.Length; i++) b[i] = (byte)((i & 1) == 0 ? 0x00 : 0xFF);
        return b;
    }

    private static TurthemeMData DataOf(string dataName, int queueLen = 0) => new()
    {
        DataName = dataName,
        QueueLen = queueLen,
        ShowUnit = false,
        Content = null,
        DataQueue = new List<string>(),
        IsEnabled = true,
    };

    private static TurthemeGraphItem TextItem(string content) => new()
    {
        TypeName = "Text",
        Enabled = true,
        Hide = false,
        AcceptDataList = new List<string>(),
        MData = new TurthemeMData { DataName = "", QueueLen = 0, ShowUnit = false, Content = content, DataQueue = new List<string>(), IsEnabled = true },
    };

    /// <summary>Seven classes covering every TypeName except Clock (GraphClock is never written, S04 sec 5).
    /// GraphDynamicBar is excluded: sec 3.2(1) byte-exact precondition (see question Q1).</summary>
    private static TurthemeItem[] Fixture() => new TurthemeItem[]
    {
        new TurthemeGraphItem
        {
            TypeName = "Data", Enabled = true, Hide = false, Fahrenheit = true, DisplayName = "Label",
            AcceptDataList = new List<string>(), PosX = 11, PosY = 22, MData = DataOf("CPULOAD", 10),
        },
        new TurthemeGraphItem
        {
            TypeName = "Text", Enabled = true, Hide = false, DisplayName = "Static", PosX = 3, PosY = 4,
            AcceptDataList = new List<string>(),
            MData = new TurthemeMData { DataName = "", QueueLen = 0, ShowUnit = false, Content = "Ahoj 漢字", DataQueue = new List<string>(), IsEnabled = true },
        },
        new TurthemeStatuBar
        {
            TypeName = "StatuBar", Enabled = true, Hide = false, DisplayName = "Bar", PosX = 5, PosY = 6,
            AcceptDataList = new List<string>(), MData = DataOf("CPULOAD"),
            Direction = 1, Width = 200, Height = 30, Radius = 4, LineWidth = 1, TrBack = false, FillBack = true,
            UseSubsection = true, SplitBlockWidth = 10, SplitBlankWidth = 2, FrontAlpha = 128,
        },
        new TurthemeArchBar
        {
            TypeName = "ArchBar", Enabled = true, Hide = false, DisplayName = "Ring", PosX = 7, PosY = 8,
            AcceptDataList = new List<string>(), MData = DataOf("CPULOAD"),
            StartPer = 50, TotalAngel = 270, ArchWidth = 11, Diameter = 100, OwnRevert = true, Round = true,
            TrBack = true, UseBlock = true, SplitBlockWidth = 0, SplitBlankWidth = 0, FrontAlpha = 200,
        },
        new TurthemeLine
        {
            TypeName = "Chart", Enabled = true, Hide = false, DisplayName = "Chart", PosX = 9, PosY = 10,
            AcceptDataList = new List<string>(), MData = DataOf("CPULOAD", 10),
            RollDirection = true, Width = 300, Height = 100, MaxValue = 100, ColumnWidth = 10, Coefficient = 0,
            LineWidth = 2, BorderWidth = 1,
        },
        new TurthemeAnimation
        {
            TypeName = "Animation", Enabled = true, Hide = false, DisplayName = "Video", PosX = 12, PosY = 13,
            AcceptDataList = new List<string>(), FilePath = "videos/clip.mp4", Step = 0.25, ZoomRate = 1.75,
            MidLevel = 3, Bitmap = Png(64, 64), SBitmap = Png(32, 32), VideoName = "clip.mp4",
            Crop = new TurthemeTransFormInfo { Ret = 1, Rotate = 90, Rect = new TurthemeRect(1, 2, 300, 400) },
            Direction = 0, PotritMode = true, Ration = 1, SWidth = 960, SHeight = 320,
        },
        new TurthemeImage
        {
            TypeName = "Image", Enabled = true, Hide = false, DisplayName = "Image", PosX = 0, PosY = 0,
            AcceptDataList = new List<string>(), Step = 1.5, ZoomRate = 2.0, Bitmap = Png(64, 64), ImgName = "bg.png",
        },
    };

    // ---------- C16 ----------

    [Theory]
    [InlineData("4.1.1.2")]
    [InlineData("3.1.1.0")]
    public void C16_Byte_exact_tur_to_ot_to_tur_source_equals_canonical_form(string ver)
    {
        byte[] x = Tur(ver, Fixture());
        byte[] c = Canon(x, ver);
        Assert.Equal(c, Canon(c, ver)); // S04 T05: write(read(C(x))) = C(x)
        Assert.Equal(7, ReadTur(x).Items.Count);

        ConvertResult ot = ToOt(x);
        Assert.Empty(ot.Errors);
        ConvertResult back = ToTur(OutputOf(ot), "source");
        Assert.Empty(back.Errors);
        Assert.Equal(c, OutputOf(back));
    }

    // ---------- C17 ----------

    [Fact]
    public void C17_Padding_4096_zero_bytes_dropped_on_round_trip_and_input_hash_unchanged()
    {
        byte[] x = Tur("4.1.1.2", Fixture());
        byte[] c = Canon(x, "4.1.1.2");
        byte[] padded = x.Concat(new byte[4096]).ToArray();
        Assert.Equal(x.Length + 4096, padded.Length);
        byte[] hashBefore = SHA256.HashData(padded);

        ConvertResult ot = ToOt(padded);
        Assert.Empty(ot.Errors);
        ConvertResult back = ToTur(OutputOf(ot), "source");
        Assert.Empty(back.Errors);
        Assert.Equal(c, OutputOf(back));
        Assert.Equal(hashBefore, SHA256.HashData(padded));
    }

    // ---------- C18 ----------

    [Theory]
    [InlineData("1.1.0.0")]
    [InlineData("1.1.1.0")]
    public void C18_Old_version_tur_to_ot_ok_and_ot_to_tur_source_falls_back_to_3_1_1_0(string ver)
    {
        byte[] x = Tur(ver, Fixture());
        ConvertResult ot = ToOt(x);
        Assert.Empty(ot.Errors);
        Assert.NotNull(ot.OutputBytes);

        ConvertResult back = ToTur(OutputOf(ot), "source");
        Assert.Empty(back.Errors);
        Assert.Contains(back.Warnings, w => w.Code == "W-TARGET-FALLBACK");
        byte[] outBytes = OutputOf(back);
        Assert.Equal(outBytes, Canon(outBytes, "3.1.1.0")); // written as 3.1.1.0
        Assert.NotEqual(Canon(outBytes, "4.1.1.2"), outBytes);

        TurthemeTheme t = ReadTur(outBytes);
        Assert.Equal(7, t.Items.Count);
        Assert.Equal(50, (double)t.Items.OfType<TurthemeArchBar>().Single().StartPer);
    }

    // ---------- C19 ----------

    [Fact]
    public void C19_Default_target_writes_4_1_1_2_with_alpha_255_split_0_and_no_ring_border_from_3_1_1_0()
    {
        byte[] x3 = Tur("3.1.1.0", Fixture());
        ConvertResult ot = ToOt(x3);
        Assert.Empty(ot.Errors);

        ConvertResult back = ToTur(OutputOf(ot)); // default target 4.1.1.2
        Assert.Empty(back.Errors);
        byte[] outBytes = OutputOf(back);
        Assert.Equal(outBytes, Canon(outBytes, "4.1.1.2"));

        TurthemeTheme t = ReadTur(outBytes);
        TurthemeStatuBar bar = t.Items.OfType<TurthemeStatuBar>().Single();
        Assert.Equal(255, bar.FrontAlpha);
        Assert.Equal(255, bar.BackAlpha);
        Assert.Equal(0, bar.SplitBlockWidth);
        Assert.Equal(0, bar.SplitBlankWidth);
        Assert.False(t.Items.OfType<TurthemeArchBar>().Single().HasRingBorder);
    }

    [Fact]
    public void C19_Target_3_1_1_0_of_4_1_1_2_source_writes_3_1_1_0_members_and_loss_target()
    {
        byte[] x4 = Tur("4.1.1.2", Fixture()); // StatuBar FrontAlpha 128, Split 10/2
        ConvertResult ot = ToOt(x4);
        Assert.Empty(ot.Errors);

        ConvertResult back = ToTur(OutputOf(ot), "3.1.1.0");
        Assert.Empty(back.Errors);
        Assert.Contains(back.Losses, l => l.Code == "W-LOSS-TARGET"); // exact count: question Q3
        byte[] outBytes = OutputOf(back);
        Assert.Equal(outBytes, Canon(outBytes, "3.1.1.0"));
    }

    // ---------- C20 ----------

    [Fact]
    public void C20_Legacy_precedence_edited_startAngle_and_posX_win_other_legacy_members_kept()
    {
        byte[] x = Tur("4.1.1.2", Fixture());
        byte[] ot1 = OutputOf(ToOt(x));

        OpenThemeDocument doc = LoadOt(ot1);
        OpenRingElement ring = doc.Elements.OfType<OpenRingElement>().Single();
        Assert.Equal(180.0, ring.StartAngle); // startPer 50 -> startAngle 180 (C09)
        ring.StartAngle = 90;
        ring.X = 77;
        byte[] edited = SaveOt(doc);

        TurthemeArchBar arch = ReadTur(OutputOf(ToTur(edited, "source"))).Items.OfType<TurthemeArchBar>().Single();
        Assert.Equal(25, (double)arch.StartPer);
        Assert.Equal(77, arch.PosX);
        Assert.Equal(270, arch.TotalAngel);
        Assert.Equal(11, arch.ArchWidth);
        Assert.Equal(100, arch.Diameter);
        Assert.True(arch.OwnRevert);

        TurthemeArchBar orig = ReadTur(OutputOf(ToTur(ot1, "source"))).Items.OfType<TurthemeArchBar>().Single();
        Assert.Equal(50, (double)orig.StartPer);
        Assert.Equal(7, orig.PosX);
    }

    // ---------- C21 ----------

    [Fact]
    public void C21_Ot_tur_ot_identity_when_legacy_present_and_exact_loss_codes_for_open_native_edits()
    {
        byte[] x = Tur("4.1.1.2", Fixture());
        byte[] ot1 = OutputOf(ToOt(x));
        byte[] ot3 = OutputOf(ToOt(OutputOf(ToTur(ot1, "source"))));
        Assert.Equal(ot1, ot3);

        OpenThemeDocument doc = LoadOt(ot1);
        OpenBarElement bar = doc.Elements.OfType<OpenBarElement>().Single();
        Assert.NotNull(bar.Binding);
        bar.Rotation = 15;
        bar.Alpha = 128;
        bar.Binding!.Unit = "%";
        bar.Binding.Decimals = 2;
        doc.Author = "x";
        doc.RefreshMs = 500;
        byte[] open = InjectRootUnknown(SaveOt(doc), "zzUnknown", 1);

        ConvertResult r2 = ToTur(open, "source");
        Assert.Empty(r2.Errors);
        string[] codes = r2.Losses.Select(l => l.Code).OrderBy(c => c, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[] { "W-LOSS-ALPHA", "W-LOSS-AUTHOR", "W-LOSS-DECIMALS", "W-LOSS-REFRESH", "W-LOSS-ROTATION", "W-LOSS-UNIT", "W-LOSS-UNKNOWN" },
            codes);

        byte[] ot4 = OutputOf(ToOt(OutputOf(r2)));
        OpenThemeDocument d4 = LoadOt(ot4);
        OpenThemeDocument d1 = LoadOt(ot1);
        OpenBarElement b4 = d4.Elements.OfType<OpenBarElement>().Single();
        Assert.Equal(0.0, b4.Rotation);
        Assert.Equal(255, b4.Alpha);
        Assert.NotNull(b4.Binding);
        Assert.Null(b4.Binding!.Unit);
        Assert.Null(b4.Binding.Decimals);
        Assert.Equal(d1.Author, d4.Author);
        Assert.Equal(d1.RefreshMs, d4.RefreshMs);
        Assert.DoesNotContain("zzUnknown", ReadThemeJson(ot4));
    }

    // ---------- C22 ----------

    [Fact]
    public void C22_No_legacy_drops_meta_legacy_and_ot_to_tur_succeeds_with_defaults()
    {
        byte[] x = Tur("4.1.1.2", Fixture());
        ConvertResult ot = ToOt(x, noLegacy: true);
        Assert.Empty(ot.Errors);
        byte[] otBytes = OutputOf(ot);

        OpenThemeDocument doc = LoadOt(otBytes);
        Assert.Equal(7, doc.Elements.Count);
        Assert.False(doc.Meta.ContainsKey("legacy"));
        foreach (OpenElement el in doc.Elements)
            Assert.False(el.Raw.ValueKind == JsonValueKind.Object && el.Raw.TryGetProperty("legacy", out _));

        ConvertResult back = ToTur(otBytes);
        Assert.Empty(back.Errors);
        byte[] outBytes = OutputOf(back);
        Assert.Equal(outBytes, Canon(outBytes, "4.1.1.2"));
        Assert.Equal(7, ReadTur(outBytes).Items.Count);
        // Capacity = smallest power of two >= count and `_version` = count (sec 3.2(4)): not observable through the reader yet (Q2).
    }
}
