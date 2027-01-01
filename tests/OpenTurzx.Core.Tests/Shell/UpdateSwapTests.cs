// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// Every test works below its own temp folder. A snapshot holds every path, the bytes and the read-only flag.
public sealed class UpdateSwapTests : IDisposable
{
    private const string Program = "OpenTURZX.exe";
    private const string Language = @"lang\en.json";
    private const string ReadOnlyFile = "readme.txt";
    private const long PlentyOfSpace = 1L << 40;

    private readonly string _dir;
    private readonly List<string> _steps = new();
    private string _source = "";
    private string _target = "";

    public UpdateSwapTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-update-swap-tests", Guid.NewGuid().ToString("N"));
        NewFixture("main");
    }

    public void Dispose()
    {
        Unlock(_dir);
        for (int i = 1; ; i++)
        {
            try
            {
                Directory.Delete(_dir, recursive: true);
                return;
            }
            catch (Exception ex) when (i < 20 && (ex is IOException or UnauthorizedAccessException))
            {
                // A program that has just ended can hold its file for a moment.
                Thread.Sleep(200);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Apply_ErrorAtEveryStep_RestoresEveryByte(bool otherException)
    {
        Assert.Equal(UpdateSwapResult.Ok, Swap().Apply());
        int count = _steps.Count;
        Assert.True(count > 0);

        for (int n = 1; n <= count; n++)
        {
            NewFixture((otherException ? "other" : "io") + n);
            List<string> before = Snapshot(_target);
            int call = 0;
            var swap = new UpdateSwap(_source, _target, _ =>
            {
                if (++call != n) return;
                if (otherException) throw new InvalidOperationException("injected");
                throw new IOException("injected");
            }, _ => PlentyOfSpace);

            if (otherException)
                Assert.Equal("injected", Assert.Throws<InvalidOperationException>(() => swap.Apply()).Message);
            else
                Assert.Equal(UpdateSwapResult.Failed, swap.Apply());

            Assert.Equal(n, call);
            Assert.Equal(before, Snapshot(_target));
        }
    }

    [Fact]
    public void Rollback_AfterFullApply_RestoresEveryByte()
    {
        List<string> before = Snapshot(_target);
        UpdateSwap swap = Swap();
        Assert.Equal(UpdateSwapResult.Ok, swap.Apply());
        Assert.NotEqual(before, Snapshot(_target));
        int steps = _steps.Count;

        Assert.True(swap.Rollback());

        Assert.Equal(before, Snapshot(_target));
        Assert.Equal(steps, _steps.Count);
        Assert.True(swap.Rollback());
        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Apply_ThenCommit_PlacesThePackageAndKeepsForeignFiles()
    {
        List<string> package = Snapshot(_source);
        UpdateSwap swap = Swap();

        Assert.Equal(UpdateSwapResult.Ok, swap.Apply());

        AssertPackageInPlace();
        AssertForeignFiles();
        Assert.Empty(FilesEndingWith(".update-new"));
        Assert.Equal(3, FilesEndingWith(".update-old").Length);
        Assert.Equal("old program", Read(Program + ".update-old"));
        Assert.Equal("old language", Read(Language + ".update-old"));
        Assert.Equal("old readme", Read(ReadOnlyFile + ".update-old"));

        int steps = _steps.Count;
        swap.Commit();

        Assert.Equal(steps, _steps.Count);
        Assert.Empty(FilesEndingWith(".update-old"));
        AssertPackageInPlace();
        AssertForeignFiles();
        Assert.Equal(package, Snapshot(_source));
    }

    [Fact]
    public void Apply_WritesEverythingBeforeTheFirstRename()
    {
        Assert.Equal(UpdateSwapResult.Ok, Swap().Apply());

        Assert.Contains(@"Write lang\en.json", _steps);
        Assert.Equal(6, _steps.Count(s => s.StartsWith("Write ", StringComparison.Ordinal)));
        int lastWrite = _steps.FindLastIndex(s => s.StartsWith("Write ", StringComparison.Ordinal));
        int firstRename = _steps.FindIndex(IsRename);
        Assert.True(firstRename > lastWrite);
        Assert.Equal(9, _steps.Count(IsRename));
    }

    [Fact]
    public void Apply_JunctionAtTheNewName_IsBlocked()
    {
        string outside = Path.Combine(_dir, "outside");
        Put(outside, "keep.txt", "keep");
        string link = Path.Combine(_target, Language + ".update-new");
        MakeJunction(link, outside);
        List<string> before = Snapshot(_target);

        Assert.Equal(UpdateSwapResult.Blocked, Swap().Apply());

        Assert.Contains("Write " + Program, _steps);
        Assert.Equal(before, Snapshot(_target));
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outside, "keep.txt")));
        Assert.Single(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public void Apply_JunctionAsSubfolder_IsBlocked()
    {
        string outside = Path.Combine(_dir, "outside");
        string link = Path.Combine(_target, "lang");
        Directory.Move(link, outside);
        MakeJunction(link, outside);
        List<string> before = Snapshot(_target);
        List<string> outsideBefore = Snapshot(outside);

        Assert.Equal(UpdateSwapResult.Blocked, Swap().Apply());

        Assert.Contains("Write " + Program, _steps);
        Assert.Equal(before, Snapshot(_target));
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal(outsideBefore, Snapshot(outside));
    }

    [Fact]
    public void Apply_TargetFolderItselfIsAJunction_IsOk()
    {
        string link = Path.Combine(_dir, "link");
        MakeJunction(link, _target);

        Assert.Equal(UpdateSwapResult.Ok, Swap(target: link).Apply());

        AssertPackageInPlace();
    }

    [Fact]
    public void Apply_ReplacesLeftOvers()
    {
        Put(_target, Program + ".update-new", "left-over new, longer than the package file");
        Put(_target, Program + ".update-old", "left-over old");
        File.SetAttributes(Path.Combine(_target, Program + ".update-old"), FileAttributes.ReadOnly);

        Assert.Equal(UpdateSwapResult.Ok, Swap().Apply());

        AssertPackageInPlace();
        Assert.Equal("old program", Read(Program + ".update-old"));
        Assert.Empty(FilesEndingWith(".update-new"));
    }

    [Fact]
    public void Apply_LockedOldLeftOver_FailsBeforeAnyRename()
    {
        Put(_target, Language + ".update-old", "left-over old");
        List<string> before = Snapshot(_target);

        using (Hold(Path.Combine(_target, Language + ".update-old")))
            Assert.Equal(UpdateSwapResult.Failed, Swap().Apply());

        Assert.DoesNotContain(_steps, IsRename);
        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Apply_OldLeftOverWithoutTargetFile_IsKeptUntilCommit()
    {
        File.Move(Path.Combine(_target, Program), Path.Combine(_target, Program + ".update-old"));
        List<string> before = Snapshot(_target);
        int call = 0;
        var failing = new UpdateSwap(_source, _target, s =>
        {
            if (IsRename(s) && ++call == 8) throw new IOException("injected");
        }, _ => PlentyOfSpace);

        Assert.Equal(UpdateSwapResult.Failed, failing.Apply());
        Assert.Equal(8, call);
        Assert.Equal(before, Snapshot(_target));

        UpdateSwap swap = Swap();
        Assert.Equal(UpdateSwapResult.Ok, swap.Apply());
        Assert.Equal("old program", Read(Program + ".update-old"));
        swap.Commit();
        Assert.Empty(FilesEndingWith(".update-old"));
        AssertPackageInPlace();
    }

    [Fact]
    public void Apply_LockedSourceFile_Fails()
    {
        List<string> before = Snapshot(_target);

        using (new FileStream(Path.Combine(_source, Language), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(UpdateSwapResult.Failed, Swap().Apply());

        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Apply_TargetFileThatCannotBeRenamed_Fails()
    {
        List<string> before = Snapshot(_target);

        using (Hold(Path.Combine(_target, Language)))
            Assert.Equal(UpdateSwapResult.Failed, Swap().Apply());

        Assert.Contains(_steps, IsRename);
        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Apply_FolderInPlaceOfAPackageFile_Fails()
    {
        Put(_target, @"new.dll\mine.txt", "mine");
        List<string> before = Snapshot(_target);

        Assert.Equal(UpdateSwapResult.Failed, Swap().Apply());

        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Apply_RollbackCannotFinish_ReportsItAndCanBeRetried()
    {
        List<string> before = Snapshot(_target);
        FileStream? held = null;
        bool placing = false;
        try
        {
            var swap = new UpdateSwap(_source, _target, s =>
            {
                // The step after the last one of the program runs when the program is already in place.
                if (s == "Place " + Program) placing = true;
                else if (placing) Fail();
            }, _ => PlentyOfSpace);

            void Fail()
            {
                held = Hold(Path.Combine(_target, Program));
                throw new IOException("injected");
            }

            Assert.Equal(UpdateSwapResult.RollbackFailed, swap.Apply());
            Assert.NotNull(held);
            Assert.Equal("new program", Read(Program));
            Assert.Equal("old program", Read(Program + ".update-old"));
            Assert.Throws<InvalidOperationException>(() => swap.Commit());

            held.Dispose();
            Assert.True(swap.Rollback());
            Assert.Equal(before, Snapshot(_target));
        }
        finally
        {
            held?.Dispose();
        }
    }

    [Fact]
    public void Commit_OldProgramStillRunning_LeavesItsFile()
    {
        CopyCmd(_target);
        UpdateSwap swap = null!;
        WhileProgramRuns(() =>
        {
            swap = Swap();
            Assert.Equal(UpdateSwapResult.Ok, swap.Apply());
            swap.Commit();
            Assert.Equal(new[] { Path.Combine(_target, Program + ".update-old") }, FilesEndingWith(".update-old"));
            AssertPackageInPlace();
        });
    }

    [Fact]
    public void Rollback_NewProgramStillRunning_BringsTheOldOneBack()
    {
        CopyCmd(_source);
        UpdateSwap swap = Swap();
        Assert.Equal(UpdateSwapResult.Ok, swap.Apply());

        WhileProgramRuns(() =>
        {
            Assert.True(swap.Rollback());
            Assert.Equal("old program", Read(Program));
            Assert.Equal("old language", Read(Language));
            Assert.Empty(FilesEndingWith(".update-old"));
        });
    }

    [Fact]
    public void Rollback_OneFileHeld_RestoresTheOthersAndCanBeRetried()
    {
        List<string> before = Snapshot(_target);
        UpdateSwap swap = Swap();
        Assert.Equal(UpdateSwapResult.Ok, swap.Apply());

        using (Hold(Path.Combine(_target, Language)))
        {
            Assert.False(swap.Rollback());
            Assert.Equal("new language", Read(Language));
            Assert.Equal("old language", Read(Language + ".update-old"));
            Assert.Equal("old program", Read(Program));
            Assert.Equal("old readme", Read(ReadOnlyFile));
            Assert.False(File.Exists(Path.Combine(_target, "new.dll")));
            Assert.False(Directory.Exists(Path.Combine(_target, "new")));
            Assert.Throws<InvalidOperationException>(() => swap.Commit());
        }

        Assert.True(swap.Rollback());
        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Rollback_CreatedFolderWithAForeignFile_Survives()
    {
        UpdateSwap swap = Swap();
        Assert.Equal(UpdateSwapResult.Ok, swap.Apply());
        Put(_target, @"new\later.txt", "later");

        Assert.True(swap.Rollback());

        Assert.Equal("later", Read(@"new\later.txt"));
        Assert.False(Directory.Exists(Path.Combine(_target, @"new\deep")));
        AssertForeignFiles();
    }

    [Fact]
    public void Apply_ChecksFreeSpaceBeforeTheFirstWrite()
    {
        long sum = Directory.GetFiles(_source, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        List<string> before = Snapshot(_target);
        var asked = new List<string>();

        var tooSmall = new UpdateSwap(_source, _target + @"\", _steps.Add, f =>
        {
            asked.Add(f);
            return sum - 1;
        });
        Assert.Equal(UpdateSwapResult.NotEnoughSpace, tooSmall.Apply());
        Assert.Empty(_steps);
        Assert.Equal(new[] { _target }, asked);
        Assert.Equal(before, Snapshot(_target));

        Assert.Equal(UpdateSwapResult.Ok, new UpdateSwap(_source, _target, freeBytes: _ => sum).Apply());
        AssertPackageInPlace();
    }

    [Fact]
    public void Apply_DefaultFreeSpaceCheck_IsOk()
    {
        Assert.Equal(UpdateSwapResult.Ok, new UpdateSwap(_source, _target).Apply());
        AssertPackageInPlace();
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("missing")]
    [InlineData("a.update-old")]
    [InlineData("a.UPDATE-NEW")]
    public void Apply_UnusablePackage_Fails(string kind)
    {
        List<string> before = Snapshot(_target);
        string source = _source;
        if (kind is "empty" or "missing") source = Path.Combine(_dir, kind);
        if (kind == "empty") Directory.CreateDirectory(source);
        if (kind.StartsWith("a.", StringComparison.Ordinal)) Put(_source, kind, "x");

        Assert.Equal(UpdateSwapResult.Failed, Swap(source).Apply());

        Assert.Empty(_steps);
        Assert.Equal(before, Snapshot(_target));
    }

    [Fact]
    public void Constructor_ChecksTheFolders()
    {
        Assert.Throws<ArgumentNullException>(() => new UpdateSwap(null!, @"C:\app"));
        Assert.Throws<ArgumentNullException>(() => new UpdateSwap(@"C:\app", null!));
        Assert.Throws<ArgumentException>(() => new UpdateSwap(@"C:\app", @"c:\APP\"));
        Assert.Throws<ArgumentException>(() => new UpdateSwap(@"C:\app\new", @"C:\App"));
        Assert.Throws<ArgumentException>(() => new UpdateSwap(@"C:\app", @"C:\App\new"));
        Assert.Throws<ArgumentException>(() => new UpdateSwap(@"C:\app", @"C:\"));
        Assert.NotNull(new UpdateSwap(@"C:\app", @"C:\app2"));
        Assert.NotNull(new UpdateSwap(@"C:\app2", @"C:\app"));
    }

    [Fact]
    public void WrongOrder_Throws()
    {
        UpdateSwap swap = Swap();
        Assert.Throws<InvalidOperationException>(() => swap.Commit());
        Assert.True(swap.Rollback());

        UpdateSwap applied = Swap();
        Assert.Equal(UpdateSwapResult.Ok, applied.Apply());
        Assert.Throws<InvalidOperationException>(() => applied.Apply());
        applied.Commit();
        Assert.Throws<InvalidOperationException>(() => applied.Rollback());
        AssertPackageInPlace();

        UpdateSwap undone = Swap();
        Assert.Equal(UpdateSwapResult.Ok, undone.Apply());
        Assert.True(undone.Rollback());
        Assert.Throws<InvalidOperationException>(() => undone.Commit());
        Assert.Throws<InvalidOperationException>(() => undone.Apply());

        UpdateSwap failed = Swap(Path.Combine(_dir, "missing"));
        Assert.Equal(UpdateSwapResult.Failed, failed.Apply());
        Assert.Throws<InvalidOperationException>(() => failed.Commit());
    }

    private UpdateSwap Swap(string? source = null, string? target = null) =>
        new(source ?? _source, target ?? _target, _steps.Add, _ => PlentyOfSpace);

    private static bool IsRename(string step) =>
        step.StartsWith("Rename ", StringComparison.Ordinal) || step.StartsWith("Place ", StringComparison.Ordinal);

    private void NewFixture(string name)
    {
        _target = Path.Combine(_dir, name, "app");
        _source = Path.Combine(_dir, name, "package");
        Put(_target, Program, "old program");
        Put(_target, Language, "old language");
        Put(_target, ReadOnlyFile, "old readme");
        File.SetAttributes(Path.Combine(_target, ReadOnlyFile), FileAttributes.ReadOnly);
        Put(_target, "mine.txt", "my file");
        Put(_target, @"lang\mine.json", "my language");

        Put(_source, Program, "new program");
        Put(_source, Language, "new language");
        Put(_source, ReadOnlyFile, "new readme");
        Put(_source, "new.dll", "new library");
        Put(_source, @"new\deep\a.bin", "new data");
        Put(_source, "zero.dat", "");
    }

    private static void Put(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string name) => File.ReadAllText(Path.Combine(_target, name));

    private string[] FilesEndingWith(string suffix) =>
        Directory.GetFiles(_target, "*" + suffix, SearchOption.AllDirectories);

    private static FileStream Hold(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    private void AssertPackageInPlace()
    {
        string[] files = Directory.GetFiles(_source, "*", SearchOption.AllDirectories);
        Assert.Equal(6, files.Length);
        foreach (string file in files)
            Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(_target, Path.GetRelativePath(_source, file))));
    }

    private void AssertForeignFiles()
    {
        Assert.Equal("my file", Read("mine.txt"));
        Assert.Equal("my language", Read(@"lang\mine.json"));
    }

    // Junctions are listed but not entered.
    private static List<string> Snapshot(string folder)
    {
        var result = new List<string>();
        foreach (string entry in Directory.GetFileSystemEntries(folder).Order(StringComparer.Ordinal))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                result.Add(entry + " link");
            }
            else if (attributes.HasFlag(FileAttributes.Directory))
            {
                result.Add(entry + " folder");
                result.AddRange(Snapshot(entry));
            }
            else
            {
                result.Add(entry + " " + attributes.HasFlag(FileAttributes.ReadOnly) + " "
                    + System.Convert.ToHexString(File.ReadAllBytes(entry)));
            }
        }
        return result;
    }

    private static void Unlock(string folder)
    {
        foreach (string entry in Directory.GetFileSystemEntries(folder))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(entry);
            else if (attributes.HasFlag(FileAttributes.Directory)) Unlock(entry);
            else if (attributes.HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(entry, FileAttributes.Normal);
        }
    }

    private static void CopyCmd(string folder) =>
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Path.Combine(folder, Program), overwrite: true);

    private void WhileProgramRuns(Action action)
    {
        var start = new ProcessStartInfo(Path.Combine(_target, Program), "/c ping -n 30 127.0.0.1")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory
        };
        using Process process = Process.Start(start)!;
        try
        {
            action();
            Assert.False(process.HasExited);
        }
        finally
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
    }

    private static void MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi)!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
    }
}
