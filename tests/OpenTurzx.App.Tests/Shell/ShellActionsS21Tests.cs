// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S21 sec 7 (Set.DownloadLog) -> S08 sec 6.3 (log export zips logs only). RED tests: seams are injected, no real desktop writes,
// no real Save dialog. Every path lives under a per-test temp root.
//
// Seams required from the GREEN change (ShellActions named optional ctor args):
//   Func<string, string?> savePath  (suggested file name -> chosen full path, null = cancelled)
//   Action<string> notify           (user feedback line)
public sealed class ShellActionsS21Tests : IDisposable
{
    private readonly string _root;
    private readonly string _settingsDir;
    private readonly string _logDir;

    public ShellActionsS21Tests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ota-shell-s21-" + Guid.NewGuid().ToString("N"));
        _settingsDir = Path.Combine(_root, "settings");
        _logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_settingsDir);
        Directory.CreateDirectory(_logDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void DownloadLog_PickedPath_WritesZipWithExactlyTheLogFiles()
    {
        File.WriteAllText(Path.Combine(_logDir, "app-20261117.log"), "line a\n");
        File.WriteAllText(Path.Combine(_logDir, "app-20261118.log"), "line b\n");
        File.WriteAllText(Path.Combine(_logDir, "app-20261118.1.log"), "line c\n");
        File.WriteAllText(Path.Combine(_logDir, "notes.txt"), "not a log\n");
        File.WriteAllText(Path.Combine(_logDir, "settings.json"), "{\"apiKey\":\"fake-weather-key\"}\n");
        File.WriteAllText(Path.Combine(_logDir, "device.json"), "{\"device\":\"sensor-x\"}\n");
        var outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        var zipPath = Path.Combine(outDir, "logs.zip");
        var chooser = new FakeSavePath(zipPath);
        var sut = NewSut(savePath: chooser.Choose);

        sut.DownloadLog();

        Assert.Equal(1, chooser.Calls);
        Assert.EndsWith(".zip", chooser.LastSuggestedName, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(zipPath), "zip must be written to the chosen path");
        using var zip = ZipFile.OpenRead(zipPath);
        var names = zip.Entries.Select(e => e.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "app-20261117.log", "app-20261118.1.log", "app-20261118.log" }, names);
        using var reader = new StreamReader(zip.GetEntry("app-20261118.log")!.Open());
        Assert.Equal("line b\n", reader.ReadToEnd());
    }

    [Fact]
    public void DownloadLog_Cancelled_WritesNothing()
    {
        File.WriteAllText(Path.Combine(_logDir, "app-20261118.log"), "line\n");
        var outDir = Path.Combine(_root, "out");
        Directory.CreateDirectory(outDir);
        var chooser = new FakeSavePath(null);
        var notes = new List<string>();
        var sut = NewSut(savePath: chooser.Choose, notes: notes);

        var ex = Record.Exception(() => sut.DownloadLog());

        Assert.Null(ex);
        Assert.Equal(1, chooser.Calls);
        Assert.Empty(Directory.GetFiles(outDir));
        Assert.Empty(notes);
    }

    [Fact]
    public void DownloadLog_WriteFails_ShowsErrorMessageAndWritesNothing()
    {
        File.WriteAllText(Path.Combine(_logDir, "app-20261118.log"), "line\n");
        // A regular file in place of the parent folder: the zip cannot be created at any OS.
        var blocker = Path.Combine(_root, "blocker");
        File.WriteAllText(blocker, "x");
        var target = Path.Combine(blocker, "logs.zip");
        var chooser = new FakeSavePath(target);
        var notes = new List<string>();
        var sut = NewSut(savePath: chooser.Choose, notes: notes);

        var ex = Record.Exception(() => sut.DownloadLog());

        Assert.Null(ex);
        Assert.False(File.Exists(target));
        var message = Assert.Single(notes);
        Assert.False(string.IsNullOrWhiteSpace(message));
    }

    private ShellActions NewSut(
        Func<string, string?>? savePath = null,
        List<string>? notes = null) =>
        new(
            new ShellActionsTestsPicker(),
            new ShellActionsTestsLauncher(),
            new ShellActionsTestsWindows(),
            new ShellActionsTestsUpdate(),
            new ShellActionsTestsImportSource(),
            _settingsDir,
            _logDir,
            savePath: savePath ?? (_ => null),
            notify: msg => (notes ?? new List<string>()).Add(msg));

    private sealed class FakeSavePath
    {
        private readonly string? _result;

        public FakeSavePath(string? result) => _result = result;

        public int Calls { get; private set; }
        public string LastSuggestedName { get; private set; } = string.Empty;

        public string? Choose(string suggestedName)
        {
            Calls++;
            LastSuggestedName = suggestedName;
            return _result;
        }
    }

    private sealed class ShellActionsTestsPicker : IFilePicker
    {
        public string? PickFile(string filter) => null;
    }

    private sealed class ShellActionsTestsLauncher : IExternalLauncher
    {
        public void OpenFolder(string path) { }
        public void OpenUrl(string url) { }
    }

    private sealed class ShellActionsTestsWindows : IWindowFactory
    {
        public void ShowSettingsImport(SettingsImportViewModel vm) { }
        public void ShowWeather() { }
    }

    private sealed class ShellActionsTestsUpdate : IUpdateCheck
    {
        public System.Threading.Tasks.Task CheckNowAsync() => System.Threading.Tasks.Task.CompletedTask;
    }

    private sealed class ShellActionsTestsImportSource : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => throw new InvalidOperationException("not used by S21");
        public void Apply(IReadOnlyList<SettingsImportRow> rows) => throw new InvalidOperationException("not used by S21");
    }
}
