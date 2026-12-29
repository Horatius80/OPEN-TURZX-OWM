// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Tests.Turtheme;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Library;

// S19 sec 2 (GAP G5 Core): IManufacturerThemeLocator (probes a, b, c), read-only, AutoImporter run-once.
// Headless: temp dirs and fake probes only; no real registry, processes or drives. RED until the API below exists.
public sealed class S19AutoImportTests : IDisposable
{
    private sealed class FakeRecycleSink : IRecycleSink
    {
        public List<string> Recycled { get; } = new();
        public void Recycle(string folderPath) => Recycled.Add(folderPath);
    }

    private sealed class FakeLocator : IManufacturerThemeLocator
    {
        private readonly Func<IReadOnlyList<string>> _find;
        public int FindCalls { get; private set; }
        public FakeLocator(Func<IReadOnlyList<string>> find) => _find = find;
        public IReadOnlyList<string> Find()
        {
            FindCalls++;
            return _find();
        }
    }

    // Minimal valid 1x1 PNG; same fixture as S19ThemeStorageTests so strict import accepts the synthetic bitmap.
    private static readonly byte[] MinimalPng = System.Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==");

    private readonly string _base;
    private readonly string _root;
    private readonly string _src;
    private readonly string _settingsDir;
    private readonly FakeRecycleSink _sink = new();

    public S19AutoImportTests()
    {
        _base = Path.Combine(Path.GetTempPath(), "ot-s19-autoimport-tests", Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "themes");
        _src = Path.Combine(_base, "src");
        _settingsDir = Path.Combine(_base, "settings");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_src);
        Directory.CreateDirectory(_settingsDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_base)) Directory.Delete(_base, recursive: true);
    }

    private ThemeLibrary NewLibrary() => new(_root, _sink);

    // Synthetic .turtheme bytes via the S04 NRBF builder (reflection, as in S19ThemeStorageTests). Name is embedded, so distinct names -> distinct hashes.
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

    private static string WriteFile(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
        return path;
    }

    private static string Snapshot(string dir)
    {
        // Relative path, length and last-write time of every entry, for "source tree unchanged" checks.
        var sb = new System.Text.StringBuilder();
        foreach (string e in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(dir, e);
            if (File.Exists(e))
            {
                var fi = new FileInfo(e);
                sb.Append(rel).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
            }
            else
            {
                sb.Append(rel).Append("|dir\n");
            }
        }
        return sb.ToString();
    }

    private static IManufacturerThemeLocator LocatorFrom(
        IEnumerable<string>? uninstall = null,
        IEnumerable<string>? defaultParents = null,
        IEnumerable<string>? runningExeFolders = null)
    {
        return new ManufacturerThemeLocator(new ManufacturerProbes(
            () => uninstall ?? Array.Empty<string>(),
            () => defaultParents ?? Array.Empty<string>(),
            () => runningExeFolders ?? Array.Empty<string>()));
    }

    private static void AssertSameFolders(IEnumerable<string> expected, IReadOnlyList<string> actual)
    {
        var exp = expected.Select(Path.GetFullPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        var act = actual.Select(Path.GetFullPath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(exp, act);
    }

    // ---------- 2.1 (a): uninstall / App Paths entries -> install folder ----------

    [Fact]
    public void Locator_UninstallProbe_ReturnsEverySubfolderWithTurthemeIncludingPortrait()
    {
        string install = Path.Combine(_base, "Programs", "TURZX Monitor");
        string landscape = Path.Combine(install, "480x480");
        string portrait = Path.Combine(landscape, "portrait");
        WriteFile(Path.Combine(landscape, "a.turtheme"), ThemeBytes("a"));
        WriteFile(Path.Combine(portrait, "b.turtheme"), ThemeBytes("b"));
        WriteFile(Path.Combine(install, "TURZX.exe"), new byte[] { 0x4D, 0x5A });
        WriteFile(Path.Combine(install, "bin", "helper.dll"), new byte[] { 1, 2, 3 });

        IReadOnlyList<string> found = LocatorFrom(uninstall: new[] { install }).Find();

        AssertSameFolders(new[] { landscape, portrait }, found);
    }

    // ---------- 2.1 (b): default install parents + fixed-drive roots, child TURZX* only ----------

    [Fact]
    public void Locator_DefaultParentProbe_MatchesOnlyTurzxPrefixedChildren()
    {
        string parent = Path.Combine(_base, "ProgramFiles");
        string turzx = Path.Combine(parent, "TURZX Monitor", "480x480");
        string other = Path.Combine(parent, "OtherVendor", "480x480");
        WriteFile(Path.Combine(turzx, "a.turtheme"), ThemeBytes("a"));
        WriteFile(Path.Combine(other, "x.turtheme"), ThemeBytes("x"));

        IReadOnlyList<string> found = LocatorFrom(defaultParents: new[] { parent }).Find();

        AssertSameFolders(new[] { turzx }, found);
    }

    [Fact]
    public void Locator_FixedDriveRootProbe_FindsTurzxFolderAtRoot()
    {
        string driveRoot = Path.Combine(_base, "D");
        string turzx = Path.Combine(driveRoot, "TURZX-Old", "320x240");
        WriteFile(Path.Combine(turzx, "a.turtheme"), ThemeBytes("a"));

        IReadOnlyList<string> found = LocatorFrom(defaultParents: new[] { driveRoot }).Find();

        AssertSameFolders(new[] { turzx }, found);
    }

    // ---------- 2.1 (c): running process exe folder (injected folder only) ----------

    [Fact]
    public void Locator_RunningProcessProbe_ReturnsSourcesUnderExeFolder()
    {
        string exeFolder = Path.Combine(_base, "running", "TURZX");
        string sub = Path.Combine(exeFolder, "720x720");
        WriteFile(Path.Combine(sub, "a.turtheme"), ThemeBytes("a"));
        WriteFile(Path.Combine(exeFolder, "TURZX.exe"), new byte[] { 0x4D, 0x5A });

        IReadOnlyList<string> found = LocatorFrom(runningExeFolders: new[] { exeFolder }).Find();

        AssertSameFolders(new[] { sub }, found);
    }

    [Fact]
    public void Locator_AllThreeProbes_ReturnsDistinctUnionOfSources()
    {
        string fromUninstall = Path.Combine(_base, "u", "TURZX-U", "480x480");
        string fromParent = Path.Combine(_base, "p", "TURZX-P", "480x480");
        string fromProcess = Path.Combine(_base, "r", "TURZX-R", "480x480");
        WriteFile(Path.Combine(fromUninstall, "a.turtheme"), ThemeBytes("a"));
        WriteFile(Path.Combine(fromParent, "b.turtheme"), ThemeBytes("b"));
        WriteFile(Path.Combine(fromProcess, "c.turtheme"), ThemeBytes("c"));

        IReadOnlyList<string> found = new ManufacturerThemeLocator(new ManufacturerProbes(
            () => new[] { Path.Combine(_base, "u", "TURZX-U"), Path.Combine(_base, "u", "TURZX-U") },
            () => new[] { Path.Combine(_base, "p") },
            () => new[] { Path.Combine(_base, "r", "TURZX-R") })).Find();

        AssertSameFolders(new[] { fromUninstall, fromParent, fromProcess }, found);
    }

    // ---------- 2.1 negative tree: empty result, no exception ----------

    [Fact]
    public void Locator_NegativeTree_ReturnsEmptyWithoutException()
    {
        string emptyParent = Path.Combine(_base, "ProgramFiles");
        string noTurzx = Path.Combine(emptyParent, "Unrelated", "app");
        WriteFile(Path.Combine(noTurzx, "readme.txt"), new byte[] { 65 });
        string missing = Path.Combine(_base, "does-not-exist");

        IReadOnlyList<string> found = LocatorFrom(
            uninstall: new[] { missing },
            defaultParents: new[] { emptyParent, missing },
            runningExeFolders: new[] { missing }).Find();

        Assert.NotNull(found);
        Assert.Empty(found);
    }

    // ---------- 2.1 read-only: the source tree is not written, moved or deleted ----------

    [Fact]
    public void Locator_ReadOnly_LeavesSourceTreeByteAndTimestampIdentical()
    {
        string install = Path.Combine(_base, "Programs", "TURZX Monitor");
        WriteFile(Path.Combine(install, "480x480", "a.turtheme"), ThemeBytes("a"));
        WriteFile(Path.Combine(install, "480x480", "portrait", "b.turtheme"), ThemeBytes("b"));
        WriteFile(Path.Combine(install, "TURZX.exe"), new byte[] { 0x4D, 0x5A });
        string before = Snapshot(install);

        IReadOnlyList<string> found = LocatorFrom(uninstall: new[] { install }).Find();

        Assert.NotEmpty(found);
        Assert.Equal(before, Snapshot(install));
    }

    // ---------- 2.3 AutoImporter: run once ----------

    [Fact]
    public async Task AutoImport_FlagFalse_ImportsGoodFilesSkipsCorruptAndSetsFlagTrue()
    {
        string source = Path.Combine(_src, "480x480");
        WriteFile(Path.Combine(source, "a.turtheme"), ThemeBytes("a"));
        WriteFile(Path.Combine(source, "b.turtheme"), ThemeBytes("b"));
        WriteFile(Path.Combine(source, "c.turtheme"), ThemeBytes("c"));
        WriteFile(Path.Combine(source, "bad.turtheme"), System.Text.Encoding.ASCII.GetBytes("not a turtheme"));
        var store = new SettingsStore(_settingsDir);
        store.Load();
        var locator = new FakeLocator(() => new[] { source });

        AutoImportResult? result = await AutoImporter.RunOnceAsync(store, NewLibrary(), locator, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(4, result!.Found);
        Assert.Equal(3, result.Imported);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(1, result.Failed);
        Assert.Equal(3, Directory.EnumerateFiles(_root, "theme.json", SearchOption.AllDirectories).Count());
        JsonNode? flag = store.Model.Get("themes.autoImportDone");
        Assert.NotNull(flag);
        Assert.True(flag!.GetValue<bool>());
        Assert.Equal(1, locator.FindCalls);
    }

    [Fact]
    public async Task AutoImport_UsesSkipPolicy_ExistingThemeIsSkippedNotDuplicated()
    {
        string source = Path.Combine(_src, "480x480");
        string file = WriteFile(Path.Combine(source, "dup.turtheme"), ThemeBytes("dup"));
        NewLibrary().ImportTurtheme(file, DuplicatePolicy.Skip);
        var store = new SettingsStore(_settingsDir);
        store.Load();

        AutoImportResult? result = await AutoImporter.RunOnceAsync(store, NewLibrary(), new FakeLocator(() => new[] { source }), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(1, result!.Found);
        Assert.Equal(0, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(0, result.Failed);
        Assert.Single(Directory.EnumerateFiles(_root, "theme.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AutoImport_NothingFound_ReportsZeroCountsAndSetsFlagTrue()
    {
        var store = new SettingsStore(_settingsDir);
        store.Load();

        AutoImportResult? result = await AutoImporter.RunOnceAsync(store, NewLibrary(), new FakeLocator(() => Array.Empty<string>()), CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(0, result!.Found);
        Assert.Equal(0, result.Imported);
        Assert.Equal(0, result.Failed);
        JsonNode? flag = store.Model.Get("themes.autoImportDone");
        Assert.NotNull(flag);
        Assert.True(flag!.GetValue<bool>());
    }

    [Fact]
    public async Task AutoImport_SecondStart_DoesNotDetectOrImportAgain()
    {
        string source = Path.Combine(_src, "480x480");
        WriteFile(Path.Combine(source, "a.turtheme"), ThemeBytes("a"));
        var first = new SettingsStore(_settingsDir);
        first.Load();
        await AutoImporter.RunOnceAsync(first, NewLibrary(), new FakeLocator(() => new[] { source }), CancellationToken.None);
        first.Save();

        // Second start: fresh settings instance read from disk, and a locator that must not be consulted.
        var second = new SettingsStore(_settingsDir);
        second.Load();
        var locator = new FakeLocator(() => new[] { source });

        AutoImportResult? result = await AutoImporter.RunOnceAsync(second, NewLibrary(), locator, CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, locator.FindCalls);
        Assert.Single(Directory.EnumerateFiles(_root, "theme.json", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task AutoImport_FailedDetection_LeavesFlagFalseAndRetriesOnNextStart()
    {
        var store = new SettingsStore(_settingsDir);
        store.Load();
        var failing = new FakeLocator(() => throw new IOException("probe failed"));

        await Assert.ThrowsAsync<IOException>(() => AutoImporter.RunOnceAsync(store, NewLibrary(), failing, CancellationToken.None));

        JsonNode? flag = store.Model.Get("themes.autoImportDone");
        Assert.NotNull(flag);
        Assert.False(flag!.GetValue<bool>());

        string source = Path.Combine(_src, "480x480");
        WriteFile(Path.Combine(source, "a.turtheme"), ThemeBytes("a"));
        var retry = new FakeLocator(() => new[] { source });
        AutoImportResult? result = await AutoImporter.RunOnceAsync(store, NewLibrary(), retry, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(1, retry.FindCalls);
        Assert.Equal(1, result!.Imported);
    }

    [Fact]
    public async Task AutoImport_CancelledRun_LeavesFlagFalseAndImportsNothing()
    {
        string source = Path.Combine(_src, "480x480");
        WriteFile(Path.Combine(source, "a.turtheme"), ThemeBytes("a"));
        var store = new SettingsStore(_settingsDir);
        store.Load();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            AutoImporter.RunOnceAsync(store, NewLibrary(), new FakeLocator(() => new[] { source }), cts.Token));

        JsonNode? flag = store.Model.Get("themes.autoImportDone");
        Assert.NotNull(flag);
        Assert.False(flag!.GetValue<bool>());
        Assert.Empty(Directory.EnumerateFiles(_root, "theme.json", SearchOption.AllDirectories));
    }

    // ---------- S19 review 3/4/5 ----------
#pragma warning disable xUnit1031 // deliberate blocking: await cannot sit inside lock

    [Fact]
    public void S19Review_Locator_NonTurzxRoot_Ignored()
    {
        string plain = Path.Combine(_base, "Plain");
        WriteFile(Path.Combine(plain, "a.turtheme"), ThemeBytes("a"));
        Assert.Empty(LocatorFrom(uninstall: new[] { plain }).Find());
    }

    [Fact]
    public void S19Review_Locator_DepthCapped_AtThree()
    {
        string root = Path.Combine(_base, "TURZX-D");
        string d3 = Path.Combine(root, "a", "b", "c");
        string d4 = Path.Combine(d3, "d");
        WriteFile(Path.Combine(d3, "ok.turtheme"), ThemeBytes("ok"));
        WriteFile(Path.Combine(d4, "deep.turtheme"), ThemeBytes("deep"));
        AssertSameFolders(new[] { d3 }, LocatorFrom(uninstall: new[] { root }).Find());
    }

    [Fact]
    public async Task S19Review_RunOnce_FlagWriteWaitsForSettingsLock()
    {
        var store = new SettingsStore(_settingsDir);
        store.Load();
        var io = new object();
        var found = new ManualResetEventSlim();
        var locator = new FakeLocator(() => { found.Set(); return Array.Empty<string>(); });
        Task<AutoImportResult?> run;
        lock (io)
        {
            run = AutoImporter.RunOnceAsync(store, NewLibrary(), locator, CancellationToken.None, io);
            Assert.True(found.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(run.Wait(300)); // blocked on the lock: flag not written yet
            Assert.NotEqual(true, store.Model.Get("themes.autoImportDone")?.GetValue<bool>());
        }
        await run;
        Assert.True(store.Model.Get("themes.autoImportDone")!.GetValue<bool>());
    }

    [Fact]
    public void S19Review_Library_ParallelImportAndRescan_NoExceptionNoDuplicates()
    {
        var lib = NewLibrary();
        for (int i = 0; i < 6; i++) WriteFile(Path.Combine(_root, "loose" + i + ".turtheme"), ThemeBytes("l" + i));
        string[] files = Enumerable.Range(0, 6).Select(i => Path.Combine(_src, "s" + i + ".turtheme")).ToArray();
        for (int i = 0; i < 6; i++) WriteFile(files[i], ThemeBytes("l" + i)); // same content as the loose ones
        using var go = new ManualResetEventSlim();
        var tasks = new[]
        {
            Task.Run(() => { go.Wait(); foreach (string f in files) lib.ImportTurtheme(f, DuplicatePolicy.Skip); }),
            Task.Run(() => { go.Wait(); for (int i = 0; i < 6; i++) { lib.Rescan(); lib.ThemeIds(); } }),
        };
        go.Set();
        Task.WaitAll(tasks);
        lib.Rescan();
        Assert.Equal(6, lib.ThemeIds().Count);
    }
}
