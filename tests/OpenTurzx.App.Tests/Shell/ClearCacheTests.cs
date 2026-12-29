// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T038 RED: ShellActions.ClearCache deletes only weather-lastgood.json + files under <settingsDir>\cache\.
// The seam is looked up by reflection so a missing API fails with an assertion, not a compile error.
public sealed class ClearCacheShellTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t038-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _notes = new();

    public ClearCacheShellTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private sealed class P : IFilePicker { public string? PickFile(string filter) => null; }
    private sealed class L : IExternalLauncher { public void OpenFolder(string path) { } public void OpenUrl(string url) { } }
    private sealed class W : IWindowFactory { public void ShowSettingsImport(SettingsImportViewModel vm) { } public void ShowWeather() { } }
    private sealed class U : IUpdateCheck { public System.Threading.Tasks.Task CheckNowAsync() => System.Threading.Tasks.Task.CompletedTask; }
    private sealed class S : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => throw new InvalidOperationException();
        public void Apply(IReadOnlyList<SettingsImportRow> rows) => throw new InvalidOperationException();
    }

    private void Run()
    {
        string logDir = Path.Combine(_dir, "logs");
        var sut = new ShellActions(new P(), new L(), new W(), new U(), new S(), _dir, logDir, savePath: _ => null, notify: _notes.Add);
        MethodInfo? m = typeof(ShellActions).GetMethod("ClearCache", BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes);
        Assert.True(m != null, "seam missing: public void ShellActions.ClearCache()");
        m!.Invoke(sut, null);
    }

    private string W2(string rel, string content)
    {
        string p = Path.Combine(_dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
        return p;
    }

    private static string Hash(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));

    private static readonly string[] Protected =
    {
        "settings.json", "weather-settings.json", "devices.json", "update-state.json",
        "themes/a/theme.json", "lang/x.json", "logs/app-1.log", "recovery/r.bin", "cachefile.txt", "other/cache.txt",
    };

    [Fact]
    public void ClearCache_DeletesLastGoodAndCacheDirFiles()
    {
        string lg = W2("weather-lastgood.json", "{}");
        string c1 = W2("cache/a.bin", "a");
        string c2 = W2("cache/sub/b.bin", "b");
        Run();
        Assert.False(File.Exists(lg));
        Assert.False(File.Exists(c1));
        Assert.False(File.Exists(c2));
        Assert.True(Directory.Exists(Path.Combine(_dir, "cache")), "cache dir itself is kept");
    }

    [Fact]
    public void ClearCache_KeepsSettingsWeatherKeyDevicesThemesLangLogsRecovery()
    {
        W2("weather-lastgood.json", "{}");
        W2("cache/a.bin", "a");
        var before = new Dictionary<string, string>();
        foreach (string rel in Protected) before[rel] = Hash(W2(rel, "data-" + rel));
        Run();
        foreach (string rel in Protected)
        {
            string p = Path.Combine(_dir, rel);
            Assert.True(File.Exists(p), rel + " must survive");
            Assert.Equal(before[rel], Hash(p));
        }
    }

    [Fact]
    public void ClearCache_NotifiesClearedKey()
    {
        W2("weather-lastgood.json", "{}");
        Run();
        Assert.Equal(new[] { "set.cache.cleared" }, _notes);
    }

    [Fact]
    public void ClearCache_NothingToClear_NoThrowNotifiesCleared()
    {
        Run();
        Run(); // idempotent
        Assert.Equal(new[] { "set.cache.cleared", "set.cache.cleared" }, _notes);
    }

    [Fact]
    public void ClearCache_LockedFile_NotifiesErrorAndKeepsConfig()
    {
        string lg = W2("weather-lastgood.json", "{}");
        string settings = W2("settings.json", "keep");
        string h = Hash(settings);
        using (new FileStream(lg, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Run();
        }
        Assert.Contains("set.cache.error", _notes);
        Assert.DoesNotContain("set.cache.cleared", _notes);
        Assert.Equal(h, Hash(settings));
    }

    [Fact]
    public void ClearCache_JunctionCacheDir_DoesNotDeleteTarget()
    {
        string outside = Path.Combine(Path.GetTempPath(), "ot-t038-out-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        string victim = Path.Combine(outside, "victim.txt");
        File.WriteAllText(victim, "v");
        string link = Path.Combine(_dir, "cache");
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
            using (var pr = System.Diagnostics.Process.Start(psi)!) { pr.WaitForExit(10000); }
            Assert.True(Directory.Exists(link), "junction setup failed");
            Run();
            Assert.True(File.Exists(victim), "junction target contents must not be deleted");
        }
        finally
        {
            try { Directory.Delete(link); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { Directory.Delete(outside, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public void ClearCache_MissingSettingsDir_NoThrow()
    {
        Directory.Delete(_dir, true);
        Run();
        Assert.Equal(new[] { "set.cache.cleared" }, _notes);
    }
}
