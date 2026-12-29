// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Turtheme;
using Xunit;
using Lib = OpenTurzx.Core.Library;

namespace OpenTurzx.App.Tests.Shell;

// T739 (A-140 / B-051): shell import stores under <root>\<W>x<H>\ of the selected device. Temp dir only.
public sealed class ThemeImportResolutionTests : IDisposable
{
    private sealed class FakeRecycleSink : Lib.IRecycleSink
    {
        public void Recycle(string folderPath) => Directory.Delete(folderPath, recursive: true);
    }

    private readonly string _base = Path.Combine(Path.GetTempPath(), "ot-import-res-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly Lib.ThemeLibrary _lib;

    public ThemeImportResolutionTests()
    {
        _root = Path.Combine(_base, "themes");
        Directory.CreateDirectory(_root);
        _lib = new Lib.ThemeLibrary(_root, new FakeRecycleSink());
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private string Archive()
    {
        string path = Path.Combine(_base, "a.openturzx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("theme.json").Open());
        w.Write("{\"schemaVersion\":\"1.0\",\"name\":\"a\",\"canvas\":{\"width\":960,\"height\":320},\"elements\":[]}");
        return path;
    }

    private string Turtheme(string folder)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "b.turtheme");
        using var s = File.Create(path);
        TurthemeWriter.Write(new TurthemeTheme("b", 960, 320, false, 30, Array.Empty<TurthemeItem>()), s);
        return path;
    }

    private ThemeImportOutcome Import(string path, Func<(int Width, int Height)?>? resolution) =>
        new LibraryThemeSource(_lib, _root, resolution).ImportFile(path, DuplicatePolicy.Skip);

    private void AssertStoredUnder(string parent)
    {
        string id = Assert.Single(_lib.ThemeIds());
        Assert.True(File.Exists(Path.Combine(parent, id, "theme.json")));
    }

    [Fact]
    public void ImportArchive_SelectedDevice_StoresUnderResolutionFolder()
    {
        Assert.Equal(ThemeImportStatus.Imported, Import(Archive(), () => (960, 320)).Status);
        AssertStoredUnder(Path.Combine(_root, "960x320"));
    }

    [Fact]
    public void ImportTurtheme_SelectedDevice_StoresUnderResolutionFolder()
    {
        Assert.Equal(ThemeImportStatus.Imported, Import(Turtheme(Path.Combine(_base, "src")), () => (480, 320)).Status);
        AssertStoredUnder(Path.Combine(_root, "480x320"));
    }

    [Fact]
    public void Import_NoResolutionSource_StoresFlat()
    {
        Assert.Equal(ThemeImportStatus.Imported, Import(Archive(), null).Status);
        AssertStoredUnder(_root);
    }

    [Fact]
    public void Import_NoDeviceSelected_StoresFlat()
    {
        Assert.Equal(ThemeImportStatus.Imported, Import(Archive(), () => null).Status);
        AssertStoredUnder(_root);
    }

    [Theory]
    [InlineData(0, 320)]
    [InlineData(960, 0)]
    public void Import_UnknownSize_StoresFlat(int width, int height)
    {
        Assert.Equal(ThemeImportStatus.Imported, Import(Archive(), () => (width, height)).Status);
        AssertStoredUnder(_root);
    }

    [Fact]
    public void ImportManufacturerFolder_SelectedDevice_StaysFlat()
    {
        string folder = Path.Combine(_base, "maker");
        Turtheme(folder);

        Assert.Equal(ThemeImportStatus.Imported, Import(folder, () => (960, 320)).Status);
        AssertStoredUnder(_root);
    }

    [Fact]
    public void Import_SameContentTwice_IsDuplicate()
    {
        string archive = Archive();
        Import(archive, () => (960, 320));

        Assert.Equal(ThemeImportStatus.Duplicate, Import(archive, () => (960, 320)).Status);
        Assert.Single(_lib.ThemeIds());
    }

    // T912: DisplayName resolves theme.json in a sized folder (480x320/<id>).
    [Fact]
    public void T912_DisplayName_SizedFolder_ReturnsNameFromThemeJson()
    {
        string id = "sized912";
        string sizedDir = Path.Combine(_root, "480x320", id);
        Directory.CreateDirectory(sizedDir);
        File.WriteAllText(Path.Combine(sizedDir, "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"name\":\"Sized Theme 912\",\"canvas\":{\"width\":480,\"height\":320},\"elements\":[]}");

        var source = new LibraryThemeSource(_lib, _root);

        Assert.Equal("Sized Theme 912", source.DisplayName(id));
    }

    // T912: DisplayName returns key when theme.json is missing even in a sized folder.
    [Fact]
    public void T912_DisplayName_SizedFolder_MissingJson_ReturnsKey()
    {
        var source = new LibraryThemeSource(_lib, _root);

        Assert.Equal("nonexistent", source.DisplayName("nonexistent"));
    }

    // T912: HasContentHash finds content.sha256 in a sized folder (480x320/<id>).
    [Fact]
    public void T912_HasContentHash_SizedFolder_ReturnsTrue()
    {
        string id = "hash912";
        string sizedDir = Path.Combine(_root, "480x320", id);
        Directory.CreateDirectory(sizedDir);
        File.WriteAllText(Path.Combine(sizedDir, "theme.json"),
            "{\"schemaVersion\":\"1.0\",\"name\":\"hash912\",\"canvas\":{\"width\":480,\"height\":320},\"elements\":[]}");
        File.WriteAllText(Path.Combine(sizedDir, "content.sha256"), "abc123hash");

        var source = new LibraryThemeSource(_lib, _root);

        Assert.True(source.HasContentHash("abc123hash"));
    }

    // T912: HasContentHash returns false for wrong hash in a sized folder.
    [Fact]
    public void T912_HasContentHash_SizedFolder_WrongHash_ReturnsFalse()
    {
        string id = "hash912b";
        string sizedDir = Path.Combine(_root, "480x320", id);
        Directory.CreateDirectory(sizedDir);
        File.WriteAllText(Path.Combine(sizedDir, "content.sha256"), "real-hash");

        var source = new LibraryThemeSource(_lib, _root);

        Assert.False(source.HasContentHash("wrong-hash"));
    }

    [Fact]
    public void Import_UnsupportedExtension_Fails()
    {
        Assert.Equal(ThemeImportStatus.Failed, Import(Path.Combine(_base, "x.exe"), () => (960, 320)).Status);
        Assert.Empty(_lib.ThemeIds());
    }
}
