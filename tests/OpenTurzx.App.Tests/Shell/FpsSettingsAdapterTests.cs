// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Fps;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// Poll must reload settings.json only when its mtime/length changed (no full Load + parse every second).
public sealed class FpsSettingsAdapterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "otx-fpsadapter-" + Guid.NewGuid().ToString("N"));
    private string File_ => Path.Combine(_dir, "settings.json");

    public FpsSettingsAdapterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void Write(string mode, int bump)
    {
        File.WriteAllText(File_, "{\"schemaVersion\":1,\"fps\":{\"mode\":\"" + mode + "\"}}");
        File.SetLastWriteTimeUtc(File_, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(bump));
    }

    [Fact]
    public void ChangedMode_RaisesChangedOnceWithNewOptions()
    {
        Write("auto", 1);
        using var a = new FpsSettingsAdapter(_dir, Timeout.Infinite);
        Assert.Equal(FpsMode.Auto, a.Options.Mode);
        int n = 0;
        a.Changed += () => n++;
        Write("off", 2);
        a.Poll();
        a.Poll();
        Assert.Equal(1, n);
        Assert.Equal(FpsMode.Off, a.Options.Mode);
    }

    [Fact]
    public void UnchangedFile_NoChangedAndNoReload()
    {
        // v2 fixture: no SCOPE6 migration rewrite can touch the file during the poll loop.
        File.WriteAllText(File_, "{\"schemaVersion\":2,\"fps\":{\"mode\":\"pin\"}}");
        File.SetLastWriteTimeUtc(File_, new DateTime(2026, 1, 1, 0, 0, 1, DateTimeKind.Utc));
        using var a = new FpsSettingsAdapter(_dir, Timeout.Infinite);
        int n = 0;
        a.Changed += () => n++;
        int before = a.ReloadCount;
        for (int i = 0; i < 50; i++) a.Poll();
        Assert.Equal(0, n);
        Assert.Equal(before, a.ReloadCount);
    }

    [Fact]
    public void MissingOrCorruptFile_DoesNotThrow_KeepsLastGood()
    {
        Write("off", 1);
        using var a = new FpsSettingsAdapter(_dir, Timeout.Infinite);
        Assert.Equal(FpsMode.Off, a.Options.Mode);
        File.WriteAllText(File_, "{ not json");
        File.SetLastWriteTimeUtc(File_, new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc));
        a.Poll();
        Assert.Equal(FpsMode.Off, a.Options.Mode);
        File.Delete(File_);
        a.Poll();
        Assert.Equal(FpsMode.Off, a.Options.Mode);
    }

    [Fact]
    public void CorruptFile_PollMustNotMoveOrModifyUserFile_AndKeepsLastGood()
    {
        // Background poller is read-only: a corrupt settings.json must stay in place byte-for-byte (no settings.json.bad rename).
        Write("pin", 1);
        using var a = new FpsSettingsAdapter(_dir, Timeout.Infinite);
        Assert.Equal(FpsMode.Pin, a.Options.Mode);
        const string corrupt = "{ not json";
        File.WriteAllText(File_, corrupt);
        File.SetLastWriteTimeUtc(File_, new DateTime(2026, 1, 1, 1, 0, 0, DateTimeKind.Utc));
        a.Poll();
        Assert.Equal(FpsMode.Pin, a.Options.Mode);
        Assert.True(File.Exists(File_), "poller moved settings.json away");
        Assert.Equal(corrupt, File.ReadAllText(File_));
        Assert.False(File.Exists(File_ + ".bad"), "poller created settings.json.bad");
        Write("off", 2);
        a.Poll();
        Assert.Equal(FpsMode.Off, a.Options.Mode);
    }

    [Fact]
    public void NonObjectSettingsRoot_KeepsLastGoodOptions_AndLeavesFileUntouched()
    {
        // Valid JSON with a non-object root ([]) is treated as unreadable settings: keep last good Options, no move, no .bad.
        Write("pin", 1);
        using var a = new FpsSettingsAdapter(_dir, Timeout.Infinite);
        Assert.Equal(FpsMode.Pin, a.Options.Mode);
        const string arrayRoot = "[]";
        File.WriteAllText(File_, arrayRoot);
        File.SetLastWriteTimeUtc(File_, new DateTime(2026, 1, 1, 2, 0, 0, DateTimeKind.Utc));
        a.Poll();
        Assert.Equal(FpsMode.Pin, a.Options.Mode);
        Assert.True(File.Exists(File_), "poller moved settings.json away");
        Assert.Equal(arrayRoot, File.ReadAllText(File_));
        Assert.False(File.Exists(File_ + ".bad"), "poller created settings.json.bad");
    }
}
