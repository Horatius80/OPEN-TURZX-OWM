// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Linq;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T346 (A-141, A-053 logic): every successful Save leaves a restore copy; Restore puts it back.
public class ThemeRestoreTests
{
    private const string ThemePath = @"C:\themes\a.otheme";
    private const string CopyPath = @"C:\themes\restore\a.otheme";

    private static (SaveService Saver, FakeEditorFileSystem Fs, EditorDocument Doc) Create()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var saver = new SaveService(fs, new AutosaveService(fs, clock, @"C:\recovery"));
        return (saver, fs, EditorTestKit.NewDoc(clock, "a", "b"));
    }

    [Fact]
    public void Save_WritesByteIdenticalRestoreCopy()
    {
        var (saver, fs, doc) = Create();

        SaveResult r = saver.Save(doc, ThemePath, "key");

        Assert.True(r.Success, r.Error);
        Assert.Null(r.Error);
        Assert.True(fs.Files.ContainsKey(CopyPath));
        Assert.Equal(fs.Files[ThemePath], fs.Files[CopyPath]);
        Assert.Equal(2, fs.Files.Count);
    }

    [Fact]
    public void FailedSave_WritesNoRestoreCopy()
    {
        var (saver, fs, doc) = Create();
        fs.FailWritesContaining = "a.otheme.tmp";

        SaveResult r = saver.Save(doc, ThemePath, "key");

        Assert.False(r.Success);
        Assert.Single(fs.AttemptedWrites);
        Assert.Empty(fs.Files);
    }

    [Fact]
    public void FailingRestoreCopyWrite_DoesNotFailSave()
    {
        var (saver, fs, doc) = Create();
        fs.FailWritesContaining = @"\restore\";

        SaveResult r = saver.Save(doc, ThemePath, "key");

        Assert.True(r.Success);
        Assert.Equal("injected write failure", r.Error);
        Assert.Equal(ThemePath, Assert.Single(fs.Files.Keys.ToList()));
    }

    [Fact]
    public void RestorePath_IsRestoreSubfolderWithSameFileName() =>
        Assert.Equal(CopyPath, SaveService.RestorePath(ThemePath));

    [Fact]
    public void Restore_CopiesRestoreCopyBackOverTheme()
    {
        var (saver, fs, doc) = Create();
        saver.Save(doc, ThemePath, "key");
        byte[] saved = fs.Files[CopyPath];
        fs.Files[ThemePath] = new byte[] { 1, 2, 3 };

        SaveResult r = saver.Restore(ThemePath);

        Assert.True(r.Success, r.Error);
        Assert.Null(r.Error);
        Assert.Equal(saved, fs.Files[ThemePath]);
        Assert.Equal(2, fs.Files.Count);
    }

    [Fact]
    public void Restore_WithoutCopy_LeavesThemeUntouched()
    {
        var (saver, fs, _) = Create();
        byte[] original = { 1, 2, 3 };
        fs.Files[ThemePath] = original;

        SaveResult r = saver.Restore(ThemePath);

        Assert.False(r.Success);
        Assert.Null(r.Error);
        Assert.Same(original, fs.Files[ThemePath]);
        Assert.Empty(fs.AttemptedWrites);
    }

    [Fact]
    public void Restore_WriteFailure_ReportsErrorAndLeavesThemeUntouched()
    {
        var (saver, fs, _) = Create();
        byte[] original = { 1, 2, 3 };
        fs.Files[ThemePath] = original;
        fs.Files[CopyPath] = new byte[] { 4, 5, 6 };
        fs.FailWritesContaining = ".tmp";

        SaveResult r = saver.Restore(ThemePath);

        Assert.False(r.Success);
        Assert.Equal("injected write failure", r.Error);
        Assert.Same(original, fs.Files[ThemePath]);
    }

    [Fact]
    public void Save_RestoreCopyFails_WithReadOnlyTempDelete_DoesNotThrowAndReturnsSuccessWithWarning()
    {
        var (saver, fs, doc) = Create();
        fs.FailWritesContaining = @"\restore\";
        fs.ReadOnlyDeletes.Add(ThemePath + ".tmp");

        SaveResult r = saver.Save(doc, ThemePath, "key");

        Assert.True(r.Success);
        Assert.NotNull(r.Error);
        Assert.Equal("injected write failure", r.Error);
        Assert.True(fs.Files.ContainsKey(ThemePath));
        Assert.False(fs.Files.ContainsKey(ThemePath + ".tmp"));
    }

    [Fact]
    public void Restore_TryDeleteReadOnlyTemp_DoesNotThrowAndReturnsFailureWithError()
    {
        var (saver, fs, doc) = Create();
        saver.Save(doc, ThemePath, "key");
        byte[] savedBytes = fs.Files[ThemePath];
        fs.Files[ThemePath] = new byte[] { 9, 9, 9 };
        // Force the write to fail so TryDelete is reached; the read-only delete must not escape.
        fs.FailWritesContaining = ".tmp";
        fs.ReadOnlyDeletes.Add(ThemePath + ".tmp");

        SaveResult r = saver.Restore(ThemePath);

        Assert.False(r.Success);
        Assert.NotNull(r.Error);
        Assert.Equal("injected write failure", r.Error);
        // ThemePath is unchanged (write to .tmp failed, no Replace happened).
        Assert.Equal(new byte[] { 9, 9, 9 }, fs.Files[ThemePath]);
    }
}
