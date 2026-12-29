// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S08 sec 7 acceptance tests A12-A15 (+ sec 5.2 archive rules, sec 5.2 (b) S05 convert + S03 load path). Headless: temp dir only.
public sealed class ThemeLibraryTests : IDisposable
{
    private sealed class FakeRecycleSink : IRecycleSink
    {
        public List<string> Recycled { get; } = new();
        public void Recycle(string folderPath) => Recycled.Add(folderPath);
    }

    private readonly string _base;
    private readonly string _root;
    private readonly string _src;
    private readonly FakeRecycleSink _sink = new();

    public ThemeLibraryTests()
    {
        _base = Path.Combine(Path.GetTempPath(), "ot-library-tests", Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "themes");
        _src = Path.Combine(_base, "src");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_src);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private ThemeLibrary NewLibrary(ImportLimits? limits = null) => new(_root, _sink, limits);

    // Synthetic manufacturer .turtheme bytes via the S04 NRBF builder of TurthemeReaderTests (reflection, as in TurthemeWriterTests).
    // Minimal valid 1x1 PNG; every synthetic bitmap is replaced with it so strict import accepts the fixture.
    private static readonly byte[] MinimalPng = System.Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private static byte[] ThemeBytes(string name)
    {
        const BindingFlags priv = BindingFlags.NonPublic | BindingFlags.Static;
        var t = typeof(TurthemeReaderTests);
        var full = (TurthemeItem[])t.GetMethod("FullItems", priv)!.Invoke(null, null)!;
        var strip = t.GetMethod("Strip", priv)!;
        TurthemeItem[] items = full.Select(i => (TurthemeItem)strip.Invoke(null, new object[] { i, "4.1.1.2" })!).Select(i => i with { MData = i.MData is null ? null : i.MData with { DataName = "CPULOAD" } }).ToArray();
        foreach (TurthemeItem it in items)
            foreach (PropertyInfo p in it.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.PropertyType == typeof(byte[]) && p.Name.EndsWith("Bitmap", StringComparison.Ordinal) && p.GetValue(it) is byte[])
                    p.SetValue(it, MinimalPng);
        return (byte[])t.GetMethod("BuildThemeFile", priv)!.Invoke(null, new object[] { "4.1.1.2", name, 960, 320, false, 30, items })!;
    }

    private string WriteSource(string fileName, byte[] data)
    {
        string path = Path.Combine(_src, fileName);
        File.WriteAllBytes(path, data);
        return path;
    }

    // Imports one synthetic theme and returns its library id.
    private string ImportOne(ThemeLibrary lib, string name)
    {
        ThemeImportResult r = lib.ImportTurtheme(WriteSource(name + ".turtheme", ThemeBytes(name)), DuplicatePolicy.Skip);
        return r.ThemeIds.Single();
    }

    private static Dictionary<string, string> Hashes(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    private static bool SameHashes(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var h) && h == kv.Value);

    private static void WriteZip(string path, params (string Name, byte[] Data)[] entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, data) in entries)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(data, 0, data.Length);
        }
    }

    // Shared archive assertion: rejected with the expected reason, nothing imported, nothing written under the library root.
    private void AssertArchiveRejected(string zip, ImportLimits? limits, ImportRejectReason expected)
    {
        ThemeLibrary lib = NewLibrary(limits);
        ThemeImportResult r = lib.ImportArchive(zip, DuplicatePolicy.Skip);
        Assert.Equal(0, r.Imported);
        Assert.Empty(lib.ThemeIds());
        Assert.Contains(r.Errors, e => e.Reason == expected);
        Assert.Empty(Directory.GetFiles(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void ImportTurtheme_ProducesOpenFormatThemeReadableByS03Loader()
    {
        ThemeLibrary lib = NewLibrary();
        string id = ImportOne(lib, "Synthetic Loader");
        string folder = Path.Combine(_root, id);
        Assert.True(File.Exists(Path.Combine(folder, "theme.json")), "S05 converter output theme.json missing");
        OpenThemeDocument doc = OpenThemeLoader.LoadFolder(folder);
        Assert.Equal("Synthetic Loader", doc.Name);
    }

    // S08 sec 5.1: each theme is a folder <id>\theme.json (plain JSON) + <id>\assets\, never zip bytes.
    [Fact]
    public void Library_StoresPlainJsonFolderWithAssets_NotZipBytes()
    {
        ThemeLibrary lib = NewLibrary();
        string id = ImportOne(lib, "Synthetic Folder");
        string folder = Path.Combine(_root, id);
        byte[] raw = File.ReadAllBytes(Path.Combine(folder, "theme.json"));
        Assert.False(raw.Length >= 2 && raw[0] == (byte)'P' && raw[1] == (byte)'K', "theme.json holds zip bytes");
        JsonNode? node = JsonNode.Parse(raw);
        Assert.NotNull(node);
        Assert.IsType<JsonObject>(node);
        Assert.True(Directory.Exists(Path.Combine(folder, "assets")), "assets folder missing");
    }

    // S08 sec 5.2 (S05 warnings included) + strict default: a lossy fixture (name over 128 chars, W-RANGE) imports and its warning is in the result.
    [Fact]
    public void Import_LossyFixture_WarningAppearsInImportResult()
    {
        string file = WriteSource("lossy.turtheme", ThemeBytes(new string('L', 130)));
        ThemeLibrary lib = NewLibrary();

        ThemeImportResult r = lib.ImportTurtheme(file, DuplicatePolicy.Skip);

        Assert.Equal(1, r.Imported);
        Assert.Contains(r.Warnings, e => e.Message.Contains("W-RANGE", StringComparison.Ordinal));
        Assert.DoesNotContain(r.Errors, e => e.Message.Contains("W-RANGE", StringComparison.Ordinal));
    }

    // A12
    [Fact]
    public void A12_ManufacturerFolder_ThreeFiles_OneBroken_ImportsTwoAndReportsOneError()
    {
        string folder = Path.Combine(_src, "manufacturer");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "one.turtheme"), ThemeBytes("Synthetic One"));
        File.WriteAllBytes(Path.Combine(folder, "two.turtheme"), ThemeBytes("Synthetic Two"));
        File.WriteAllBytes(Path.Combine(folder, "broken.turtheme"), new byte[] { 0x01, 0x02, 0x03 });
        var before = Hashes(folder);
        Assert.Equal(3, before.Count);

        ThemeLibrary lib = NewLibrary();
        ThemeImportResult result = lib.ImportManufacturerFolder(folder, DuplicatePolicy.Skip);

        Assert.Equal(2, result.Imported);
        Assert.Equal(2, lib.ThemeIds().Count);
        Assert.Single(result.Errors);
        Assert.Contains("broken.turtheme", result.Errors[0].Source);
        Assert.True(SameHashes(before, Hashes(folder)), "source files changed by import");
    }

    // A13 (skip)
    [Fact]
    public void A13_DuplicateSkippedByContentHash()
    {
        string file = WriteSource("dup.turtheme", ThemeBytes("Synthetic Dup"));
        ThemeLibrary lib = NewLibrary();
        ThemeImportResult first = lib.ImportTurtheme(file, DuplicatePolicy.Skip);
        Assert.Equal(1, first.Imported);

        ThemeImportResult second = lib.ImportTurtheme(file, DuplicatePolicy.Skip);

        Assert.Equal(0, second.Imported);
        Assert.Equal(1, second.Skipped);
        Assert.Single(lib.ThemeIds());
    }

    // A13 (import as copy)
    [Fact]
    public void A13_DuplicateImportAsCopy_CreatesNewId()
    {
        string file = WriteSource("copy.turtheme", ThemeBytes("Synthetic Copy"));
        ThemeLibrary lib = NewLibrary();
        ThemeImportResult first = lib.ImportTurtheme(file, DuplicatePolicy.Skip);
        Assert.Equal(1, first.Imported);

        ThemeImportResult second = lib.ImportTurtheme(file, DuplicatePolicy.ImportAsCopy);

        Assert.Equal(1, second.Imported);
        Assert.Equal(0, second.Skipped);
        IReadOnlyList<string> ids = lib.ThemeIds();
        Assert.Equal(2, ids.Count);
        Assert.Equal(2, ids.Distinct().Count());
        Assert.Equal(second.ThemeIds.Single(), ids.Except(first.ThemeIds).Single());
    }

    // A14 (archive safety)
    [Fact]
    public void A14_ArchiveWithPathTraversalEntry_IsRejected()
    {
        string zip = Path.Combine(_src, "traversal.openturzx");
        WriteZip(zip, ("theme.json", Encoding.UTF8.GetBytes("{}")), ("../escape.txt", Encoding.UTF8.GetBytes("x")));
        AssertArchiveRejected(zip, null, ImportRejectReason.PathTraversal);
        Assert.False(File.Exists(Path.Combine(_base, "escape.txt")));
    }

    [Fact]
    public void A14_ArchiveWithAbsolutePathEntry_IsRejected()
    {
        string zip = Path.Combine(_src, "absolute.openturzx");
        WriteZip(zip, ("theme.json", Encoding.UTF8.GetBytes("{}")), ("/abs-escape.txt", Encoding.UTF8.GetBytes("x")));
        AssertArchiveRejected(zip, null, ImportRejectReason.AbsolutePath);
    }

    [Fact]
    public void A14_ArchiveWithExecutableEntry_IsRejected()
    {
        string zip = Path.Combine(_src, "exec.openturzx");
        WriteZip(zip, ("theme.json", Encoding.UTF8.GetBytes("{}")), ("payload.exe", new byte[] { 0x4D, 0x5A, 0x90, 0x00 }));
        AssertArchiveRejected(zip, null, ImportRejectReason.Executable);
    }

    [Fact]
    public void A14_ArchiveWithTooManyEntries_IsRejected()
    {
        string zip = Path.Combine(_src, "count-bomb.openturzx");
        WriteZip(zip, Enumerable.Range(0, 5001).Select(i => ($"f{i}.txt", new byte[] { 1 })).ToArray());
        AssertArchiveRejected(zip, null, ImportRejectReason.EntryCount);
    }

    [Fact]
    public void A14_ArchiveOverTotalSizeLimit_IsRejected()
    {
        string zip = Path.Combine(_src, "size-bomb.openturzx");
        WriteZip(zip, ("theme.json", Encoding.UTF8.GetBytes("{}")), ("big.bin", new byte[2 * 1024 * 1024]));
        AssertArchiveRejected(zip, new ImportLimits(MaxTotalBytes: 1024 * 1024), ImportRejectReason.TotalSize);
    }

    // A15
    [Fact]
    public void A15_DeleteMovesThemeFolderToRecycleSink()
    {
        ThemeLibrary lib = NewLibrary();
        string id = ImportOne(lib, "Synthetic Del");
        string folder = Path.Combine(_root, id);
        Assert.True(Directory.Exists(folder), "precondition: imported folder missing");

        lib.Delete(id);

        Assert.Single(_sink.Recycled);
        Assert.Equal(Path.GetFullPath(folder), Path.GetFullPath(_sink.Recycled[0]));
        Assert.False(Directory.Exists(folder));
        Assert.Empty(lib.ThemeIds());
    }

    [Fact]
    public void A15_DeleteActiveTheme_FallsBackToNone_OtherThemesUntouched()
    {
        ThemeLibrary lib = NewLibrary();
        string a = ImportOne(lib, "Synthetic A");
        string b = ImportOne(lib, "Synthetic B");
        string c = ImportOne(lib, "Synthetic C");
        lib.SetActive("dev-A", b);
        Assert.Equal(b, lib.ActiveThemeOf("dev-A"));

        lib.Delete(b);

        Assert.Null(lib.ActiveThemeOf("dev-A"));
        Assert.True(Directory.Exists(Path.Combine(_root, a)), "unrelated theme was touched");
        Assert.True(Directory.Exists(Path.Combine(_root, c)), "unrelated theme was touched");
    }

    [Fact]
    public void A15_DeleteActiveTheme_WithNoNext_FallsBackToNone()
    {
        ThemeLibrary lib = NewLibrary();
        string a = ImportOne(lib, "Synthetic Only");
        lib.SetActive("dev-A", a);
        Assert.Equal(a, lib.ActiveThemeOf("dev-A"));

        lib.Delete(a);

        Assert.Null(lib.ActiveThemeOf("dev-A"));
    }
}
