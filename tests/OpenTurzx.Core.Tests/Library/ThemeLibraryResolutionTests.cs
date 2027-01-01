// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// A-140 / B-051: themes live in <root>\<W>x<H>\<id>; the flat layout stays readable. Headless: temp dir only.
public sealed class ThemeLibraryResolutionTests : IDisposable
{
    private readonly string _base;
    private readonly string _root;
    private readonly string _src;

    public ThemeLibraryResolutionTests()
    {
        _base = Path.Combine(Path.GetTempPath(), "ot-library-res-tests", Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "themes");
        _src = Path.Combine(_base, "src");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_src);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private ThemeLibrary NewLibrary() => new(_root);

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

    private string Turtheme(string name)
    {
        string path = Path.Combine(_src, name + ".turtheme");
        File.WriteAllBytes(path, ThemeBytes(name));
        return path;
    }

    // Open-format archive: exported from a theme imported into a throwaway library.
    private string Archive(string name)
    {
        var scratch = new ThemeLibrary(Path.Combine(_base, "scratch"));
        string id = scratch.ImportTurtheme(Turtheme(name), DuplicatePolicy.Skip).ThemeIds.Single();
        string zip = Path.Combine(_src, name + ".zip");
        scratch.ExportOpenFormat(id, zip);
        return zip;
    }

    // Hand-made theme folder <parent>\<id> (theme.json taken from an archive + content.sha256).
    private void MakeTheme(string parent, string id)
    {
        string folder = Path.Combine(parent, id);
        ZipFile.ExtractToDirectory(Archive("fx-" + Guid.NewGuid().ToString("N")), folder);
        File.WriteAllText(Path.Combine(folder, "content.sha256"), "sha-" + id);
    }

    private static Dictionary<string, string> Hashes(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public void ImportTurtheme_WithResolution_WritesUnderResolutionFolder()
    {
        ThemeLibrary lib = NewLibrary();
        string id = lib.ImportTurtheme(Turtheme("a"), DuplicatePolicy.Skip, 960, 320).ThemeIds.Single();

        Assert.True(File.Exists(Path.Combine(_root, "320960", id, "theme.json")));
        Assert.False(Directory.Exists(Path.Combine(_root, id)));
        Assert.Equal(new[] { id }, lib.ThemeIds());
    }

    [Fact]
    public void ImportArchive_WithResolution_WritesUnderResolutionFolder()
    {
        string zip = Archive("a");
        ThemeLibrary lib = NewLibrary();
        string id = lib.ImportArchive(zip, DuplicatePolicy.Skip, 480, 320).ThemeIds.Single();

        Assert.True(File.Exists(Path.Combine(_root, "320960", id, "theme.json")));
        Assert.False(Directory.Exists(Path.Combine(_root, id)));
        Assert.Equal(new[] { id }, lib.ThemeIds());
    }

    [Fact]
    public void Import_WithoutResolution_UsesTheCanvasFolder()
    {
        string zip = Archive("b");
        ThemeLibrary lib = NewLibrary();
        string a = lib.ImportTurtheme(Turtheme("a"), DuplicatePolicy.Skip).ThemeIds.Single();
        string b = lib.ImportArchive(zip, DuplicatePolicy.Skip).ThemeIds.Single();

        Assert.True(File.Exists(Path.Combine(_root, "320960", a, "theme.json")));
        Assert.True(File.Exists(Path.Combine(_root, "320960", b, "theme.json")));
    }

    [Theory]
    [InlineData(0, 320)]
    [InlineData(960, 0)]
    public void Import_WithZeroDimension_UsesTheCanvasFolder(int width, int height)
    {
        ThemeLibrary lib = NewLibrary();
        string id = lib.ImportTurtheme(Turtheme("a"), DuplicatePolicy.Skip, width, height).ThemeIds.Single();

        Assert.True(File.Exists(Path.Combine(_root, "320960", id, "theme.json")));
        Assert.Single(Directory.GetDirectories(_root));
    }

    [Fact]
    public void Dedupe_IsGlobalAcrossLayouts()
    {
        string src = Turtheme("a");
        ThemeLibrary lib = NewLibrary();
        string id = lib.ImportTurtheme(src, DuplicatePolicy.Skip).ThemeIds.Single();

        // A theme an earlier version left in the root.
        Directory.Move(Path.Combine(_root, "320960", id), Path.Combine(_root, id));

        ThemeImportResult skipped = lib.ImportTurtheme(src, DuplicatePolicy.Skip, 960, 320);
        Assert.Equal(1, skipped.Skipped);
        Assert.False(Directory.Exists(Path.Combine(_root, "320960", id)));

        // T864: the copy lands in another theme folder and must get its own id, not reuse <hash12>.
        string copyId = lib.ImportTurtheme(src, DuplicatePolicy.ImportAsCopy, 960, 320).ThemeIds.Single();
        Assert.NotEqual(id, copyId);
        Assert.True(Directory.Exists(Path.Combine(_root, "320960", copyId)));
        Assert.Equal(new[] { id, copyId }, lib.ThemeIds());
    }

    [Fact]
    public void ThemeIds_IsSortedUnion_AndRescanChangesNothing()
    {
        MakeTheme(_root, "fedcba987654");
        MakeTheme(Path.Combine(_root, "320960"), "0123456789ab");
        MakeTheme(Path.Combine(_root, "320960"), "fedcba987654");
        ThemeLibrary lib = NewLibrary();
        var before = Hashes(_root);

        ThemeImportResult r = lib.Rescan();

        Assert.Equal(0, r.Imported);
        Assert.Equal(new[] { "0123456789ab", "fedcba987654" }, lib.ThemeIds());
        Assert.Equal(before, Hashes(_root));
    }

    [Fact]
    public void ThemeIds_IgnoresNonResolutionSubfolders()
    {
        MakeTheme(Path.Combine(_root, ".tmp-x"), "0123456789ab");
        MakeTheme(Path.Combine(_root, "abc"), "fedcba987654");

        Assert.Empty(NewLibrary().ThemeIds());
    }

    [Fact]
    public void ExportAndDuplicate_ReadSubfolderTheme_UnknownIdThrows()
    {
        ThemeLibrary lib = NewLibrary();
        string id = lib.ImportTurtheme(Turtheme("a"), DuplicatePolicy.Skip, 960, 320).ThemeIds.Single();
        string dest = Path.Combine(_base, "out.zip");

        lib.ExportOpenFormat(id, dest);
        string copy = lib.Duplicate(id);

        Assert.True(new FileInfo(dest).Length > 0);
        Assert.Contains(copy, lib.ThemeIds());
        Assert.Throws<KeyNotFoundException>(() => lib.ExportOpenFormat("ffffffffffff", Path.Combine(_base, "no.zip")));
    }

    [Fact]
    public void Import_WithoutDisplaySize_UsesTheCanvasResolutionFolder()
    {
        ThemeLibrary lib = NewLibrary();
        string single = lib.ImportTurtheme(Turtheme("a"), DuplicatePolicy.Skip).ThemeIds.Single();
        string folder = Path.Combine(_base, "vendor");
        Directory.CreateDirectory(folder);
        File.Copy(Turtheme("b"), Path.Combine(folder, "b.turtheme"));
        string fromFolder = lib.ImportManufacturerFolder(folder, DuplicatePolicy.Skip).ThemeIds.Single();
        string fromArchive = lib.ImportArchive(Archive("c"), DuplicatePolicy.Skip).ThemeIds.Single();

        foreach (string id in new[] { single, fromFolder, fromArchive })
        {
            Assert.True(File.Exists(Path.Combine(_root, "320960", id, "theme.json")), id);
            Assert.False(Directory.Exists(Path.Combine(_root, id)), id);
        }
        Assert.Equal(3, lib.ThemeIds().Count);
    }

    [Fact]
    public void Duplicate_OfARootTheme_GoesToTheResolutionFolder_AndTheRootThemeStays()
    {
        MakeTheme(_root, "0123456789ab");
        ThemeLibrary lib = NewLibrary();

        string copy = lib.Duplicate("0123456789ab");

        Assert.True(File.Exists(Path.Combine(_root, "320960", copy, "theme.json")));
        Assert.False(Directory.Exists(Path.Combine(_root, copy)));
        Assert.True(File.Exists(Path.Combine(_root, "0123456789ab", "theme.json")));
        Assert.Contains("0123456789ab", lib.ThemeIds());
        Assert.Contains(copy, lib.ThemeIds());
    }

    [Fact]
    public void CopyContentsTo_PreservesLayout()
    {
        MakeTheme(_root, "0123456789ab");
        MakeTheme(Path.Combine(_root, "320960"), "fedcba987654");
        string dest = Path.Combine(_base, "moved");
        var before = Hashes(_root);

        LibraryCopyResult r = NewLibrary().CopyContentsTo(dest);

        Assert.Equal(new LibraryCopyResult(2, 0, 0), r);
        Assert.True(File.Exists(Path.Combine(dest, "0123456789ab", "theme.json")));
        Assert.True(File.Exists(Path.Combine(dest, "320960", "fedcba987654", "theme.json")));
        Assert.Equal(before, Hashes(_root));
        Assert.Equal(new LibraryCopyResult(0, 2, 0), NewLibrary().CopyContentsTo(dest));
    }

    [Fact]
    public void SwitchRoot_SeesBothLayouts()
    {
        string other = Path.Combine(_base, "other");
        MakeTheme(other, "0123456789ab");
        MakeTheme(Path.Combine(other, "320960"), "fedcba987654");
        ThemeLibrary lib = NewLibrary();

        lib.SwitchRoot(other);

        Assert.Equal(new[] { "0123456789ab", "fedcba987654" }, lib.ThemeIds());
    }

    // T870: ResolveFolder — flat, sized, both (flat wins), missing theme, missing root.
    [Fact]
    public void ResolveFolder_FlatTheme_ReturnsFlatPath()
    {
        MakeTheme(_root, "aaa");
        string result = ThemeLibrary.ResolveFolder(_root, "aaa");
        Assert.Equal(Path.Combine(_root, "aaa"), result);
    }

    [Fact]
    public void ResolveFolder_SizedTheme_ReturnsSizedPath()
    {
        Directory.CreateDirectory(Path.Combine(_root, "320960"));
        MakeTheme(Path.Combine(_root, "320960"), "bbb");
        string result = ThemeLibrary.ResolveFolder(_root, "bbb");
        Assert.Equal(Path.Combine(_root, "320960", "bbb"), result);
    }

    [Fact]
    public void ResolveFolder_BothFlatAndSized_FlatWins()
    {
        Directory.CreateDirectory(Path.Combine(_root, "320960"));
        MakeTheme(_root, "ccc");
        MakeTheme(Path.Combine(_root, "320960"), "ccc");
        string result = ThemeLibrary.ResolveFolder(_root, "ccc");
        Assert.Equal(Path.Combine(_root, "ccc"), result);
    }

    [Fact]
    public void ResolveFolder_MissingTheme_ReturnsFlatPath()
    {
        Directory.CreateDirectory(_root);
        string result = ThemeLibrary.ResolveFolder(_root, "nonexistent");
        Assert.Equal(Path.Combine(_root, "nonexistent"), result);
    }

    [Fact]
    public void ResolveFolder_MissingRoot_ReturnsFlatPath()
    {
        string missingRoot = Path.Combine(_base, "does-not-exist");
        string result = ThemeLibrary.ResolveFolder(missingRoot, "ddd");
        Assert.Equal(Path.Combine(missingRoot, "ddd"), result);
    }
}
