// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S08 sec 5.3 library operations: duplicate, export open format (.openturzx), export manufacturer .turtheme (S05 ot->tur).
// Headless: temp dir only. RED phase: ThemeLibrary methods are throwing stubs.
public sealed class ThemeLibraryOpsTests : IDisposable
{
    private sealed class FakeRecycleSink : IRecycleSink
    {
        public List<string> Recycled { get; } = new();
        public void Recycle(string folderPath) => Recycled.Add(folderPath);
    }

    private const string IdA = "0123456789ab";
    private const string IdB = "fedcba987654";

    // Minimal valid 1x1 PNG (same fixture as ThemeLibraryTests).
    private static readonly byte[] MinimalPng = System.Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly string _base;
    private readonly string _root;
    private readonly FakeRecycleSink _sink = new();

    public ThemeLibraryOpsTests()
    {
        _base = Path.Combine(Path.GetTempPath(), "ot-library-ops-tests", Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "themes");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private ThemeLibrary NewLibrary() => new(_root, _sink);

    private static OpenThemeDocument Doc(string name, string author) => new()
    {
        SchemaVersion = "1.0",
        Name = name,
        Author = author,
        Canvas = new OpenCanvas { Width = 320, Height = 240 },
        Background = "#000000",
        RefreshMs = 1000,
        VideoFrameRate = 30,
        Preview = null,
        Elements = new List<OpenElement>(),
        Meta = new Dictionary<string, JsonElement>(),
        Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["assets/bg.png"] = MinimalPng },
    };

    // Creates a library theme folder <root>\<id> exactly as an import would (theme.json + assets\ + content.sha256).
    private string MakeTheme(string id, string name, string author = "")
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(Doc(name, author), ms);
        string zip = Path.Combine(_base, "fixture-" + id + ".zip");
        File.WriteAllBytes(zip, ms.ToArray());
        string folder = Path.Combine(_root, id);
        ZipFile.ExtractToDirectory(zip, folder);
        File.WriteAllText(Path.Combine(folder, "content.sha256"), "sha-" + id);
        return id;
    }

    private static byte[] Serialize(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    private static Dictionary<string, string> Hashes(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private static bool SameHashes(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var h) && h == kv.Value);

    private static string ThemeJsonWithoutName(string path)
    {
        JsonObject o = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        o.Remove("name");
        return o.ToJsonString();
    }

    // ---------- Duplicate (S08 sec 5.3) ----------

    [Fact]
    public void Duplicate_ReturnsNewId_InLibraryIdFormat_AndIndexesIt()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();

        string copy = lib.Duplicate(IdA);

        Assert.NotEqual(IdA, copy);
        Assert.Contains("copy", copy, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(Path.Combine(_root, copy)), "duplicate folder missing");
        Assert.Contains(copy, lib.ThemeIds());
    }

    [Fact]
    public void Duplicate_CopiesFolderByteIdentical_ExceptThemeJsonNameSuffix()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string src = Path.Combine(_root, IdA);

        string copy = lib.Duplicate(IdA);
        string dst = Path.Combine(_root, copy);

        Dictionary<string, string> srcFiles = Hashes(src);
        var srcRel = srcFiles.Keys.Select(f => Path.GetRelativePath(src, f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var dstRel = Directory.GetFiles(dst, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dst, f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(srcRel, dstRel);
        Assert.NotEmpty(srcRel);

        foreach (string rel in srcRel.Where(r => r != "theme.json"))
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(src, rel)), File.ReadAllBytes(Path.Combine(dst, rel)));
        }

        Assert.Equal("Base (copy)", OpenThemeLoader.LoadFolder(dst).Name);
        Assert.Equal(ThemeJsonWithoutName(Path.Combine(src, "theme.json")),
                     ThemeJsonWithoutName(Path.Combine(dst, "theme.json")));
    }

    [Fact]
    public void Duplicate_LeavesOriginalUntouched()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string src = Path.Combine(_root, IdA);
        Dictionary<string, string> before = Hashes(src);
        int countBefore = lib.ThemeIds().Count;

        lib.Duplicate(IdA);

        Assert.True(SameHashes(before, Hashes(src)), "original folder changed");
        Assert.Equal("Base", OpenThemeLoader.LoadFolder(src).Name);
        Assert.Equal(countBefore + 1, lib.ThemeIds().Count);
    }

    [Fact]
    public void DuplicateOfCopy_AppendsSecondSuffix()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();

        string first = lib.Duplicate(IdA);
        string second = lib.Duplicate(first);

        Assert.Equal("Base (copy)", OpenThemeLoader.LoadFolder(Path.Combine(_root, first)).Name);
        Assert.Equal("Base (copy) (copy)", OpenThemeLoader.LoadFolder(Path.Combine(_root, second)).Name);
    }

    [Fact]
    public void Duplicate_UnknownId_ThrowsAndCreatesNothing()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        Dictionary<string, string> before = Hashes(_root);

        Exception? ex = Record.Exception(() => lib.Duplicate(IdB));

        Assert.NotNull(ex);
        Assert.True(ex is ArgumentException or KeyNotFoundException, "unexpected exception type: " + ex!.GetType().Name);
        Assert.True(SameHashes(before, Hashes(_root)), "library changed on failed duplicate");
    }

    // ---------- ExportOpenFormat (S03 open format zip, S08 sec 5.3) ----------

    [Fact]
    public void ExportOpenFormat_WritesZipLoadableByOpenThemeLoader_WithSameDocument()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "base.openturzx");

        lib.ExportOpenFormat(IdA, dest);

        Assert.True(File.Exists(dest), "export file missing");
        OpenThemeDocument expected = OpenThemeLoader.LoadFolder(Path.Combine(_root, IdA));
        OpenThemeDocument actual;
        using (FileStream fs = File.OpenRead(dest)) actual = OpenThemeLoader.Load(fs);

        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(Serialize(expected), Serialize(actual));
        Assert.Equal(expected.Assets.Keys.OrderBy(k => k, StringComparer.Ordinal),
                     actual.Assets.Keys.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var kv in expected.Assets)
            Assert.Equal(kv.Value, actual.Assets[kv.Key]);
    }

    [Fact]
    public void ExportOpenFormat_ExistingDestWithoutOverwrite_Refuses_AndKeepsFile()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "base.openturzx");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        byte[] sentinel = { 1, 2, 3, 4, 5 };
        File.WriteAllBytes(dest, sentinel);

        Exception? ex = Record.Exception(() => lib.ExportOpenFormat(IdA, dest));

        Assert.NotNull(ex);
        Assert.True(ex is IOException or InvalidOperationException or ArgumentException, "unexpected exception type: " + ex!.GetType().Name);
        Assert.Equal(sentinel, File.ReadAllBytes(dest));
    }

    [Fact]
    public void ExportOpenFormat_WithOverwrite_ReplacesExistingDest()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "base.openturzx");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllBytes(dest, new byte[] { 9, 9, 9 });

        lib.ExportOpenFormat(IdA, dest, overwrite: true);

        OpenThemeDocument actual;
        using (FileStream fs = File.OpenRead(dest)) actual = OpenThemeLoader.Load(fs);
        Assert.Equal("Base", actual.Name);
    }

    [Fact]
    public void ExportOpenFormat_WritesOnlyDestFile_NothingElsewhere()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        Dictionary<string, string> before = Hashes(_base);
        string dest = Path.Combine(_base, "exports", "base.openturzx");

        lib.ExportOpenFormat(IdA, dest);

        Dictionary<string, string> after = Hashes(_base);
        Assert.True(after.ContainsKey(dest), "dest not written");
        after.Remove(dest);
        Assert.True(SameHashes(before, after), "files outside dest were created or modified");
    }

    // ---------- ExportTurtheme (S05 ot -> tur, S04 reader) ----------

    [Fact]
    public void ExportTurtheme_WritesFileReadableByTurthemeReader()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "base.turtheme");

        lib.ExportTurtheme(IdA, dest, "4.1.1.2");

        Assert.True(File.Exists(dest), "turtheme file missing");
        TurthemeTheme theme;
        using (FileStream fs = File.OpenRead(dest)) theme = TurthemeReader.Read(fs);
        Assert.Equal("4.1.1.2", theme.SourceVersion);
    }

    [Fact]
    public void ExportTurtheme_ReturnsConverterLossWarnings_W_LOSS()
    {
        MakeTheme(IdA, "Base", author: "Someone");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "base.turtheme");

        IReadOnlyList<ConvertDiagnostic> losses = lib.ExportTurtheme(IdA, dest, "4.1.1.2");

        Assert.Contains(losses, d => d.Code == "W-LOSS-AUTHOR");
        Assert.All(losses, d => Assert.StartsWith("W-LOSS-", d.Code));
    }

    [Fact]
    public void ExportTurtheme_ExistingDestWithoutOverwrite_Refuses_AndKeepsFile()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "base.turtheme");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        byte[] sentinel = { 7, 7, 7 };
        File.WriteAllBytes(dest, sentinel);

        Exception? ex = Record.Exception(() => lib.ExportTurtheme(IdA, dest, "4.1.1.2"));

        Assert.NotNull(ex);
        Assert.True(ex is IOException or InvalidOperationException or ArgumentException, "unexpected exception type: " + ex!.GetType().Name);
        Assert.Equal(sentinel, File.ReadAllBytes(dest));
    }

    [Fact]
    public void ExportTurtheme_UnknownId_Throws()
    {
        MakeTheme(IdA, "Base");
        ThemeLibrary lib = NewLibrary();
        string dest = Path.Combine(_base, "exports", "unknown.turtheme");

        Exception? ex = Record.Exception(() => lib.ExportTurtheme(IdB, dest, "4.1.1.2"));

        Assert.NotNull(ex);
        Assert.True(ex is ArgumentException or KeyNotFoundException, "unexpected exception type: " + ex!.GetType().Name);
        Assert.False(File.Exists(dest), "dest written for unknown id");
    }
}
