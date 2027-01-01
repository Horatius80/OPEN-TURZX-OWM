// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A22 (E27) (sec 7, 3.4): 60 s autosave to the recovery folder, keep last 3, crash recovery, Save deletes.
public class AutosaveRecoveryTests
{
    private const string OrigPath = @"C:\themes\t.otheme";
    private const string RecoveryFolder = @"C:\recovery";
    private const string Key = "key-A";

    [Fact]
    public void A22_DirtyFor60s_WritesOneRecoveryFile_OriginalUntouched()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        byte[] original = { 1, 2, 3, 4 };
        fs.Files[OrigPath] = original;
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");
        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("c")));

        autosave.Tick(Key, doc, dirty: true); // first dirty tick starts the 60 s timer
        clock.Advance(TimeSpan.FromSeconds(59));
        autosave.Tick(Key, doc, dirty: true);
        Assert.Empty(autosave.RecoveryFiles(Key));

        clock.Advance(TimeSpan.FromSeconds(1));
        autosave.Tick(Key, doc, dirty: true);
        IReadOnlyList<string> files = autosave.RecoveryFiles(Key);
        Assert.Single(files);
        Assert.StartsWith(RecoveryFolder, files[0], StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(OrigPath, files[0]);
        Assert.Equal(original, fs.Files[OrigPath]);
    }

    [Fact]
    public void A22_KeepsOnlyLastThreeRecoveryFiles()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a");
        autosave.Tick(Key, doc, dirty: true);

        string? first = null;
        for (int i = 0; i < 4; i++)
        {
            clock.Advance(AutosaveService.Interval);
            doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("e" + i)));
            autosave.Tick(Key, doc, dirty: true);
            if (i == 0)
            {
                IReadOnlyList<string> afterFirst = autosave.RecoveryFiles(Key);
                Assert.Single(afterFirst);
                first = afterFirst[0];
            }
        }

        IReadOnlyList<string> files = autosave.RecoveryFiles(Key);
        Assert.Equal(AutosaveService.KeepTotal, files.Count);
        Assert.DoesNotContain(first, files);
    }

    [Fact]
    public void A22_AfterSimulatedCrash_RecoverListsAndRestoresUnsavedCopy()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var before = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");
        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("c")));
        before.Tick(Key, doc, dirty: true);
        clock.Advance(AutosaveService.Interval);
        before.Tick(Key, doc, dirty: true);

        // Simulated crash: the first service instance is dropped; a new one starts on the same folder.
        var restarted = new AutosaveService(fs, clock, RecoveryFolder);
        RecoveryEntry entry = Assert.Single(restarted.ListRecovery());
        Assert.Equal(Key, entry.RecoveryKey);

        EditorDocument? restored = restarted.Restore(entry);
        Assert.NotNull(restored);
        Assert.Equal(EditorTestKit.Ids(doc), EditorTestKit.Ids(restored!));
    }

    [Fact]
    public void A22_NormalSave_DeletesRecoveryFiles()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");
        autosave.Tick(Key, doc, dirty: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick(Key, doc, dirty: true);
        Assert.Single(autosave.RecoveryFiles(Key));

        SaveResult saved = new SaveService(fs, autosave).Save(doc, OrigPath, Key);

        Assert.True(saved.Success, saved.Error);
        Assert.True(fs.Files.ContainsKey(OrigPath));
        Assert.Empty(autosave.RecoveryFiles(Key));
    }

    // T879: path-based key must be hashed, recovery file lands in RecoveryFolder
    [Fact]
    public void T879_PathKey_WritesOnlyInsideRecoveryFolder()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");

        autosave.Tick(@"C:\themes\a.otheme", doc, dirty: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick(@"C:\themes\a.otheme", doc, dirty: true);

        IReadOnlyList<string> files = autosave.RecoveryFiles(@"C:\themes\a.otheme");
        Assert.Single(files);
        // Every recovery file must start with RecoveryFolder, never the original path
        foreach (string f in files)
        {
            Assert.StartsWith(RecoveryFolder, f, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\themes", f, StringComparison.OrdinalIgnoreCase);
        }
    }

    // T879: two different paths produce independent recovery entries
    [Fact]
    public void T879_TwoPathsDoNotMixRecoveryEntries()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc1 = EditorTestKit.NewDoc(clock, "a");
        EditorDocument doc2 = EditorTestKit.NewDoc(clock, "b");

        autosave.Tick(@"C:\themes\a.otheme", doc1, dirty: true);
        autosave.Tick(@"C:\themes\b.otheme", doc2, dirty: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick(@"C:\themes\a.otheme", doc1, dirty: true);
        autosave.Tick(@"C:\themes\b.otheme", doc2, dirty: true);

        IReadOnlyList<RecoveryEntry> entries = autosave.ListRecovery();
        Assert.Equal(2, entries.Count);

        IReadOnlyList<string> filesA = autosave.RecoveryFiles(@"C:\themes\a.otheme");
        IReadOnlyList<string> filesB = autosave.RecoveryFiles(@"C:\themes\b.otheme");
        Assert.Single(filesA);
        Assert.Single(filesB);
        Assert.NotEqual(filesA[0], filesB[0]);

        autosave.Discard(@"C:\themes\a.otheme");
        Assert.Empty(autosave.RecoveryFiles(@"C:\themes\a.otheme"));
        Assert.Single(autosave.RecoveryFiles(@"C:\themes\b.otheme"));
    }

    // T879: plain (non-path) key keeps its file name unchanged
    [Fact]
    public void T879_PlainKey_KeepsFileName()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a");
        autosave.Tick("plain-key", doc, dirty: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("plain-key", doc, dirty: true);

        IReadOnlyList<string> files = autosave.RecoveryFiles("plain-key");
        Assert.Single(files);
        // The file name should contain the plain key (not hashed)
        Assert.Contains("plain-key", System.IO.Path.GetFileNameWithoutExtension(files[0]), StringComparison.Ordinal);
    }

    // T1002 (1): readable name with local time stamp and diacritic-free key.
    [Fact]
    public void T1002_Name_UsesReadableLocalTimeAndSanitisedThemeName()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");
        doc.Model.Name = "Žluťoučký kůň: 100 %";

        autosave.Tick(Key, doc, dirty: true, force: true);

        IReadOnlyList<string> files = autosave.RecoveryFiles(Key);
        string file = System.IO.Path.GetFileName(files[^1]);
        // FakeClock is UTC 10:00:00.000.
        Assert.Contains("Zlutoucky-kun-100_", file, StringComparison.Ordinal);
        Assert.EndsWith("_key-A.otheme", file, StringComparison.Ordinal);
    }

    [Fact]
    public void T1002_Name_ChineseTheme_FallsBackToTheme()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");
        doc.Model.Name = "中文主题";

        autosave.Tick(Key, doc, dirty: true, force: true);

        IReadOnlyList<string> files = autosave.RecoveryFiles(Key);
        string file = System.IO.Path.GetFileName(files[^1]);
        Assert.StartsWith("theme_", file, StringComparison.Ordinal);
    }

    // T1002 (3): old-format copies are still recognised.
    [Fact]
    public void T1002_OldFormat_IsListedRestoredAndDiscarded()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var doc = EditorTestKit.NewDoc(clock, "a");
        string oldPath = System.IO.Path.Combine(RecoveryFolder, "old-key~" + DateTimeOffset.UtcNow.Ticks.ToString("D19") + ".otheme");
        fs.Files[oldPath] = EditorTestKit.SaveBytes(doc);
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);

        RecoveryEntry entry = Assert.Single(autosave.ListRecovery());
        Assert.Equal("old-key", entry.RecoveryKey);
        Assert.Equal(oldPath, entry.Path);
        Assert.NotNull(autosave.Restore(entry));

        autosave.Discard("old-key");
        Assert.Empty(autosave.ListRecovery());
    }

    // T1002 (2): fourth copy of a theme with two copies evicts its own oldest, never the other theme.
    [Fact]
    public void T1002_FourthCopyOfBusyTheme_EvictsOldestOwnCopyKeepsOtherTheme()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var docA = EditorTestKit.NewDoc(clock, "a");
        var docB = EditorTestKit.NewDoc(clock, "b");

        autosave.Tick("A", docA, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("B", docB, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("B", docB, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("B", docB, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("B", docB, dirty: true, force: true);

        IReadOnlyList<RecoveryEntry> entries = autosave.ListRecovery();
        Assert.Equal(3, entries.Count);
        Assert.Contains(entries, e => e.RecoveryKey == "A");
        Assert.Equal(2, autosave.RecoveryFiles("B").Count);
        // T1002: A is kept because B has multiple copies and evicts its own oldest.
        Assert.Single(autosave.RecoveryFiles("A"));
    }

    // T1002 (2): four different themes evict the oldest overall.
    [Fact]
    public void T1002_FourDifferentThemes_EvictsOldestOverall()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");

        autosave.Tick("A", doc, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("B", doc, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("C", doc, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("D", doc, dirty: true, force: true);

        IReadOnlyList<RecoveryEntry> entries = autosave.ListRecovery();
        Assert.Equal(3, entries.Count);
        Assert.DoesNotContain(entries, e => e.RecoveryKey == "A");
        Assert.Contains(entries, e => e.RecoveryKey == "D");
    }

    // T1002 (3): list order follows time, not file name.
    [Fact]
    public void T1002_ListRecovery_OrderedByTimeNotName()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var docA = EditorTestKit.NewDoc(clock, "a");
        var docB = EditorTestKit.NewDoc(clock, "b");

        autosave.Tick("B", docB, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("A", docA, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick("C", docA, dirty: true, force: true);

        IReadOnlyList<RecoveryEntry> entries = autosave.ListRecovery();
        Assert.Equal(3, entries.Count);
        Assert.Equal("B", entries[0].RecoveryKey);
        Assert.Equal("A", entries[1].RecoveryKey);
        Assert.Equal("C", entries[2].RecoveryKey);
        Assert.True(entries[0].SavedAt <= entries[1].SavedAt);
        Assert.True(entries[1].SavedAt <= entries[2].SavedAt);
    }

    // T1002 (3): unreadable copies are skipped, not deleted.
    [Fact]
    public void T1002_UnreadableCopy_IsSkippedNotDeleted()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var doc = EditorTestKit.NewDoc(clock, "a");
        string goodPath = System.IO.Path.Combine(RecoveryFolder, "good_2026-11-15_10-00-00-000_key.otheme");
        string badPath = System.IO.Path.Combine(RecoveryFolder, "bad_2026-11-15_09-00-00-000_key.otheme");
        fs.Files[goodPath] = EditorTestKit.SaveBytes(doc);
        fs.Files[badPath] = new byte[] { 1, 2, 3, 4 };
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);

        RecoveryEntry entry = Assert.Single(autosave.ListRecovery());
        Assert.Equal("key", entry.RecoveryKey);
        Assert.True(fs.Files.ContainsKey(badPath));
    }

    // T1002 (4): DiscardEntry deletes exactly one copy.
    [Fact]
    public void T1002_DiscardEntry_DeletesOnlyThatCopy()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");

        autosave.Tick(Key, doc, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick(Key, doc, dirty: true, force: true);
        clock.Advance(AutosaveService.Interval);
        autosave.Tick(Key, doc, dirty: true, force: true);

        IReadOnlyList<RecoveryEntry> entries = autosave.ListRecovery();
        Assert.Equal(3, entries.Count);
        var first = entries[0];

        autosave.DiscardEntry(first);
        IReadOnlyList<RecoveryEntry> remaining = autosave.ListRecovery();
        Assert.Equal(2, remaining.Count);
        Assert.DoesNotContain(remaining, e => e.Path == first.Path);
    }

    // The file name carries local time; SavedAt must be the instant the copy was written.
    [Fact]
    public void Recovery_SavedAt_EqualsClockInstant()
    {
        var clock = new FakeClock { UtcNow = new DateTimeOffset(2026, 11, 15, 10, 0, 0, 123, TimeSpan.Zero) };
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");

        autosave.Tick(Key, doc, dirty: true, force: true);

        RecoveryEntry entry = Assert.Single(autosave.ListRecovery());
        Assert.Equal(clock.UtcNow, entry.SavedAt);
        string localStamp = clock.UtcNow.ToLocalTime().ToString("yyyy-MM-dd_HH-mm-ss-fff", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("_" + localStamp + "_", System.IO.Path.GetFileName(entry.Path), StringComparison.Ordinal);
    }

    // A key may contain '_' (theme key 2Future_HUD).
    [Fact]
    public void Recovery_KeyWithUnderscore_IsListedFoundAndDiscarded()
    {
        const string key = "2Future_HUD";
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");
        doc.Model.Name = key;

        autosave.Tick(key, doc, dirty: true, force: true);

        RecoveryEntry entry = Assert.Single(autosave.ListRecovery());
        Assert.Equal(key, entry.RecoveryKey);
        Assert.Equal(entry.Path, Assert.Single(autosave.RecoveryFiles(key)));

        autosave.Discard(key);
        Assert.Empty(fs.Files);
    }

    [Fact]
    public void Recovery_KeyWithUnderscore_KeepTotalIsEnforced()
    {
        const string key = "2Future_HUD";
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        var doc = EditorTestKit.NewDoc(clock, "a");
        doc.Model.Name = key;

        for (int i = 0; i < 5; i++)
        {
            autosave.Tick(key, doc, dirty: true, force: true);
            clock.Advance(AutosaveService.Interval);
        }

        Assert.Equal(AutosaveService.KeepTotal, fs.Files.Count);
        Assert.Equal(AutosaveService.KeepTotal, autosave.RecoveryFiles(key).Count);
    }

    [Theory]
    [InlineData("theme_2026-11-15_10-00-00-000_.otheme")]
    [InlineData("theme_2026-11-15_10-00-00-000.otheme")]
    [InlineData("theme_2026-13-45_10-00-00-000_key.otheme")]
    [InlineData("theme_2026-11-15_10-00-00_2Future_HUD.otheme")]
    [InlineData("theme.otheme")]
    public void Recovery_MalformedName_IsIgnored(string fileName)
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        fs.Files[System.IO.Path.Combine(RecoveryFolder, fileName)] = EditorTestKit.SaveBytes(EditorTestKit.NewDoc(clock, "a"));
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);

        Assert.Empty(autosave.ListRecovery());
    }

    [Fact]
    public void T1255_WriteError_SetOnFailure_ClearedOnSuccessAndClean()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem { FailWritesContaining = "recovery" };
        var autosave = new AutosaveService(fs, clock, RecoveryFolder);
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a");

        Assert.False(autosave.Tick(Key, doc, dirty: true)); // arming is not a failure
        Assert.Null(autosave.WriteError);
        clock.Advance(AutosaveService.Interval);
        Assert.False(autosave.Tick(Key, doc, dirty: true));
        Assert.NotNull(autosave.WriteError);

        fs.FailWritesContaining = null;
        clock.Advance(AutosaveService.Interval);
        Assert.True(autosave.Tick(Key, doc, dirty: true));
        Assert.Null(autosave.WriteError);

        fs.FailWritesContaining = "recovery";
        Assert.False(autosave.Tick(Key, doc, dirty: true, force: true));
        Assert.NotNull(autosave.WriteError);
        autosave.Tick(Key, doc, dirty: false);
        Assert.Null(autosave.WriteError);
    }
}
