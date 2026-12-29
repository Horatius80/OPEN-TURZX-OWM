// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T351 (PM A-103, UD:20): local diagnostics zip holds the app's own logs only.
public sealed class DiagnosticsZipTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t351-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _notes = new();

    public DiagnosticsZipTests() => Directory.CreateDirectory(Logs);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Logs => Path.Combine(_dir, "logs");
    private string Target => Path.Combine(_dir, "out.zip");

    private void Log(string name, string text = "x") => File.WriteAllText(Path.Combine(Logs, name), text);

    private static List<string> Entries(string zip)
    {
        using var z = ZipFile.OpenRead(zip);
        return z.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void CreateZip_ZipsOnlyAppLogs_WithContent()
    {
        Log("app-20261220.log", "first");
        Log("app-20261220.1.log");
        Log("other.log");
        Log("settings.json");

        Assert.True(DiagnosticsZip.CreateZip(Logs, Target, _notes.Add));

        Assert.Equal(new[] { "app-20261220.1.log", "app-20261220.log" }, Entries(Target));
        using var z = ZipFile.OpenRead(Target);
        using var reader = new StreamReader(z.GetEntry("app-20261220.log")!.Open());
        Assert.Equal("first", reader.ReadToEnd());
        Assert.Empty(_notes);
    }

    [Fact]
    public void CreateZip_MissingLogDir_WritesEmptyZip()
    {
        Assert.True(DiagnosticsZip.CreateZip(Path.Combine(_dir, "nope"), Target, _notes.Add));

        Assert.Empty(Entries(Target));
        Assert.Empty(_notes);
    }

    [Fact]
    public void CreateZip_LockedLog_NotifiesAndDeletesPartialZip()
    {
        Log("app-20261220.log");
        using var held = new FileStream(Path.Combine(Logs, "app-20261220.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.False(DiagnosticsZip.CreateZip(Logs, Target, _notes.Add));

        Assert.Equal(new[] { "set.log.error" }, _notes);
        Assert.False(File.Exists(Target));
    }

    [Fact]
    public void CreateZip_TargetInMissingDir_NotifiesAndReturnsFalse()
    {
        string target = Path.Combine(_dir, "gone", "out.zip");

        Assert.False(DiagnosticsZip.CreateZip(Logs, target, _notes.Add));

        Assert.Equal(new[] { "set.log.error" }, _notes);
        Assert.False(File.Exists(target));
    }
}
