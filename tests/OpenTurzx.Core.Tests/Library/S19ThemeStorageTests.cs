// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S19 sec 1-4 and 7 (GAP G1-G3 only): root switch, Rescan, copy-to-new-root, SHA-256 de-dup, folder mode, probe, settings seed, perf.
// Headless: temp dirs only, no real %APPDATA%, no registry, no UI. RED until Vulcan implements the API named in the report.
public sealed class S19ThemeStorageTests : IDisposable
{
    private sealed class FakeRecycleSink : IRecycleSink
    {
        public List<string> Recycled { get; } = new();
        public void Recycle(string folderPath) => Recycled.Add(folderPath);
    }

    // Minimal valid 1x1 PNG; same fixture as ThemeLibraryTests so strict import accepts the synthetic bitmap.
    private static readonly byte[] MinimalPng = System.Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly string _base;
    private readonly string _root;
    private readonly string _src;
    private readonly FakeRecycleSink _sink = new();
    private readonly List<string> _aclDirs = new();

    public S19ThemeStorageTests()
    {
        _base = Path.Combine(Path.GetTempPath(), "ot-s19-tests", Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "themes");
        _src = Path.Combine(_base, "src");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_src);
    }

    public void Dispose()
    {
        foreach (string d in _aclDirs)
        {
            if (!Directory.Exists(d)) continue;
            var di = new DirectoryInfo(d);
            DirectorySecurity sec = di.GetAccessControl();
            sec.PurgeAccessRules(new SecurityIdentifier(WellKnownSidType.WorldSid, null));
            di.SetAccessControl(sec);
        }
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private ThemeLibrary NewLibrary(string? root = null) => new(root ?? _root, _sink);

    // Synthetic .turtheme bytes via the S04 NRBF builder (reflection, as in ThemeLibraryTests). Name is embedded, so distinct names -> distinct hashes.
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

    // Loose file: lies directly in the library root (S19 terms).
    private string DropLoose(string root, string fileName, byte[] data)
    {
        string path = Path.Combine(root, fileName);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string Snapshot(string dir)
    {
        // Relative path + SHA-256 of every file, for "old root hash-identical" checks.
        var sb = new System.Text.StringBuilder();
        foreach (string f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            sb.Append(Path.GetRelativePath(dir, f)).Append('|')
              .Append(System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).Append('\n');
        }
        return sb.ToString();
    }

    // ---------- G1: Rescan (S19 3.2, 3.5, 4.5, 7) ----------

    [Fact]
    public void Rescan_TwoDroppedLooseFiles_ImportsTwoEntries()
    {
        DropLoose(_root, "alpha.turtheme", ThemeBytes("alpha"));
        DropLoose(_root, "beta.turtheme", ThemeBytes("beta"));
        ThemeLibrary lib = NewLibrary();

        ThemeImportResult r = lib.Rescan();

        Assert.Equal(2, r.Imported);
        Assert.Equal(2, lib.ThemeIds().Count);
        Assert.True(File.Exists(Path.Combine(_root, "alpha.turtheme")), "loose file must stay in place");
    }

    [Fact]
    public void Rescan_SecondPassWithoutChanges_ImportsNothing()
    {
        DropLoose(_root, "alpha.turtheme", ThemeBytes("alpha"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);

        ThemeImportResult again = lib.Rescan();

        Assert.Equal(0, again.Imported);
        Assert.Single(lib.ThemeIds());
    }

    [Fact]
    public void Rescan_RenamedCopyWithSameBytes_ImportsNothing_ByHashDedup()
    {
        byte[] data = ThemeBytes("alpha");
        DropLoose(_root, "alpha.turtheme", data);
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);

        DropLoose(_root, "renamed-copy.turtheme", data);
        ThemeImportResult r = lib.Rescan();

        Assert.Equal(0, r.Imported);
        Assert.Single(lib.ThemeIds());
    }

    [Fact]
    public void Rescan_ChangedLooseFile_ImportsNewEntry()
    {
        string path = DropLoose(_root, "alpha.turtheme", ThemeBytes("alpha"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);

        File.WriteAllBytes(path, ThemeBytes("alpha-revised"));
        ThemeImportResult r = lib.Rescan();

        Assert.Equal(1, r.Imported);
        Assert.Equal(2, lib.ThemeIds().Count);
    }

    [Fact]
    public void Rescan_UnchangedEntry_IsNotRehashed_SizeAndMtimeMatch()
    {
        // S19 7: SHA-256 only for new/changed files. Same size + same mtime = unchanged, so a same-length content swap is not re-read.
        string path = DropLoose(_root, "alpha.turtheme", ThemeBytes("aaaa"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);
        DateTime mtime = File.GetLastWriteTimeUtc(path);
        long size = new FileInfo(path).Length;
        byte[] swapped = ThemeBytes("bbbb");
        Assert.Equal(size, swapped.Length);

        File.WriteAllBytes(path, swapped);
        File.SetLastWriteTimeUtc(path, mtime);
        ThemeImportResult r = lib.Rescan();

        Assert.Equal(0, r.Imported);
        Assert.Single(lib.ThemeIds());
    }

    [Fact]
    public void Rescan_RemovedLooseFile_DeletesNothingAndKeepsEntry()
    {
        string path = DropLoose(_root, "alpha.turtheme", ThemeBytes("alpha"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);
        string id = lib.ThemeIds().Single();

        File.Delete(path);
        ThemeImportResult r = lib.Rescan();

        Assert.Equal(0, r.Imported);
        Assert.Empty(_sink.Recycled);
        Assert.Equal(new[] { id }, lib.ThemeIds());
    }

    [Fact]
    public void ThemeIds_ExternallyRemovedEntryFolder_IsPruned_WithoutAppDelete()
    {
        DropLoose(_root, "alpha.turtheme", ThemeBytes("alpha"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);
        string id = lib.ThemeIds().Single();

        Directory.Delete(Path.Combine(_root, id), recursive: true);

        Assert.Empty(lib.ThemeIds());
        Assert.Empty(_sink.Recycled);
    }

    [Fact]
    public void SwitchRoot_ReloadsFromNewRoot_AndUpdatesRootPath()
    {
        string rootB = Path.Combine(_base, "themes-b");
        Directory.CreateDirectory(rootB);
        DropLoose(_root, "alpha.turtheme", ThemeBytes("alpha"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(1, lib.Rescan().Imported);
        string idInA = lib.ThemeIds().Single();
        DropLoose(rootB, "gamma.turtheme", ThemeBytes("gamma"));

        lib.SwitchRoot(rootB);

        Assert.Equal(Path.GetFullPath(rootB), lib.Root);
        Assert.Single(lib.ThemeIds());
        Assert.DoesNotContain(idInA, lib.ThemeIds());
    }

    // ---------- G1: copy-to-new-root (S19 1.7) ----------

    [Fact]
    public void CopyContentsTo_CopiesNonCollidingEntries_SkipsCollision_NeverTouchesSource()
    {
        string rootB = Path.Combine(_base, "themes-b");
        Directory.CreateDirectory(rootB);
        ThemeLibrary libA = NewLibrary();
        libA.ImportTurtheme(DropLoose(_src, "a.turtheme", ThemeBytes("a")), DuplicatePolicy.Skip);
        libA.ImportTurtheme(DropLoose(_src, "b.turtheme", ThemeBytes("b")), DuplicatePolicy.Skip);
        libA.ImportTurtheme(DropLoose(_src, "c.turtheme", ThemeBytes("c")), DuplicatePolicy.Skip);
        Assert.Equal(3, libA.ThemeIds().Count);
        // Destination already holds "a" under the same id -> collision.
        ThemeLibrary libB = NewLibrary(rootB);
        libB.ImportTurtheme(Path.Combine(_src, "a.turtheme"), DuplicatePolicy.Skip);
        Assert.Single(libB.ThemeIds());
        string before = Snapshot(_root);

        LibraryCopyResult r = libA.CopyContentsTo(rootB);

        Assert.Equal(2, r.Copied);
        Assert.Equal(1, r.Skipped);
        Assert.Equal(0, r.Failed);
        Assert.Equal(3, libB.ThemeIds().Count);
        Assert.Equal(before, Snapshot(_root));
    }

    // ---------- G2: folder mode derivation (S19 1.2) ----------

    [Theory]
    [InlineData("{app}", LibraryFolderMode.App)]
    [InlineData("{app}\\", LibraryFolderMode.App)]
    [InlineData("{APPDATA}", LibraryFolderMode.Appdata)]
    [InlineData("{appdata}", LibraryFolderMode.Appdata)]
    [InlineData("X:\\Elsewhere\\themes", LibraryFolderMode.Custom)]
    public void DeriveMode_ComparesFullPathAgainstFixedPaths(string token, LibraryFolderMode expected)
    {
        string appThemes = Path.GetFullPath(Path.Combine(_base, "exe", "themes"));
        string appdataThemes = Path.GetFullPath(Path.Combine(_base, "appdata", "OpenTURZX", "themes"));
        string input = token.Replace("{app}", appThemes).Replace("{APPDATA}", appdataThemes.ToUpperInvariant()).Replace("{appdata}", appdataThemes);

        LibraryFolderMode mode = LibraryFolders.Derive(input, appThemes, appdataThemes);

        Assert.Equal(expected, mode);
    }

    [Fact]
    public void DeriveMode_NullPath_IsAppdataDefault()
    {
        string appThemes = Path.GetFullPath(Path.Combine(_base, "exe", "themes"));
        string appdataThemes = Path.GetFullPath(Path.Combine(_base, "appdata", "OpenTURZX", "themes"));

        LibraryFolderMode mode = LibraryFolders.Derive(null, appThemes, appdataThemes);

        Assert.Equal(LibraryFolderMode.Appdata, mode);
    }

    // ---------- G2: create + probe validation (S19 1.4) ----------

    [Fact]
    public void Validate_DestNestedInCurrentRoot_OrContainingIt_RejectedNothingCreated()
    {
        string root = Path.Combine(_base, "nroot");
        Directory.CreateDirectory(root);
        string inner = Path.Combine(root, "sub", "deep");

        Assert.False(LibraryFolders.Validate(inner, mustExist: false, currentRoot: root).Ok);
        Assert.False(Directory.Exists(inner));
        Assert.Equal("set.error.libdir", LibraryFolders.Validate(_base, mustExist: false, currentRoot: root).ErrorKey);
    }

    [Fact]
    public void Validate_DestInsideReservedVendorFolder_Rejected()
    {
        string vendor = Path.Combine(_base, "vendor");
        Directory.CreateDirectory(vendor);

        Assert.False(LibraryFolders.Validate(Path.Combine(vendor, "x"), mustExist: false, reserved: new[] { vendor }).Ok);
        Assert.False(Directory.Exists(Path.Combine(vendor, "x")));
        Assert.False(LibraryFolders.Validate(vendor, mustExist: false, reserved: new[] { vendor }).Ok);
    }

    [Fact]
    public void CopyContentsTo_NestedDest_ThrowsAndCreatesNothing()
    {
        string root = Path.Combine(_base, "croot");
        var lib = new ThemeLibrary(root, new FakeRecycleSink());
        string nested = Path.Combine(root, "inner");

        Assert.Throws<IOException>(() => lib.CopyContentsTo(nested));
        Assert.False(Directory.Exists(nested));
    }

    [Fact]
    public void Validate_AppOrAppdataMissingFolder_IsCreatedAndProbeLeavesNoFile()
    {
        string target = Path.Combine(_base, "new-app-themes");

        FolderCheck r = LibraryFolders.Validate(target, mustExist: false);

        Assert.True(r.Ok, $"expected ok, error key '{r.ErrorKey}'");
        Assert.True(Directory.Exists(target));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Fact]
    public void Validate_CustomNonexistentPath_ReturnsSetErrorLibdir()
    {
        string target = Path.Combine(_base, "does-not-exist");

        FolderCheck r = LibraryFolders.Validate(target, mustExist: true);

        Assert.False(r.Ok);
        Assert.Equal("set.error.libdir", r.ErrorKey);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void Validate_PathIsAFile_ReturnsSetErrorLibdir()
    {
        string file = Path.Combine(_base, "plain.txt");
        File.WriteAllText(file, "x");

        FolderCheck r = LibraryFolders.Validate(file, mustExist: true);

        Assert.False(r.Ok);
        Assert.Equal("set.error.libdir", r.ErrorKey);
    }

    [Fact]
    public void Validate_ReadOnlyFolder_ReturnsSetErrorLibdir_AndCreatesNothing()
    {
        string ro = Path.Combine(_base, "ro");
        Directory.CreateDirectory(ro);
        var di = new DirectoryInfo(ro);
        DirectorySecurity sec = di.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.WriteData | FileSystemRights.CreateFiles | FileSystemRights.AppendData,
            AccessControlType.Deny));
        di.SetAccessControl(sec);
        _aclDirs.Add(ro);

        FolderCheck r = LibraryFolders.Validate(ro, mustExist: true);

        Assert.False(r.Ok);
        Assert.Equal("set.error.libdir", r.ErrorKey);
        Assert.Empty(Directory.EnumerateFileSystemEntries(ro));
    }

    // ---------- G3: settings seed (S19 1.2, 1.3, 2.3) ----------

    [Fact]
    public void SettingsSeed_FreshStore_LibraryDirIsAppdataThemes_AndAutoImportFlagFalse()
    {
        string dir = Path.Combine(_base, "settings");
        Directory.CreateDirectory(dir);
        var store = new SettingsStore(dir);
        store.Load();

        JsonNode? lib = store.Model.Get("themes.libraryDir");
        JsonNode? auto = store.Model.Get("themes.autoImportDone");

        Assert.NotNull(lib);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenTURZX", "themes"), lib!.GetValue<string>());
        Assert.NotNull(auto);
        Assert.False(auto!.GetValue<bool>());
    }

    // ---------- Perf (S19 7): rescan of 500 unchanged entries < 50 ms ----------

    [Trait("Category", "Perf")]
    [Fact]
    public void Rescan_500UnchangedEntries_CompletesUnder50Ms()
    {
        const int count = 500;
        for (int i = 0; i < count; i++)
            DropLoose(_root, $"p{i:D3}.turtheme", ThemeBytes($"p{i:D3}"));
        ThemeLibrary lib = NewLibrary();
        Assert.Equal(count, lib.Rescan().Imported);

        var sw = Stopwatch.StartNew();
        ThemeImportResult r = lib.Rescan();
        sw.Stop();

        Assert.Equal(0, r.Imported);
        Assert.Equal(count, lib.ThemeIds().Count);
        Assert.True(sw.ElapsedMilliseconds < 50, $"rescan took {sw.ElapsedMilliseconds} ms (budget 50 ms)");
    }
}
