// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// Every test works below its own temp folder with its own prepare step. The real staging folder is never touched.
public sealed class UpdateStagingTests : IDisposable
{
    private const string Program = "OpenTURZX.exe";
    private const string GoodOutput = "OpenTURZX 0.2.0.0\r\n";
    private static readonly TimeSpan TestLimit = TimeSpan.FromSeconds(30);

    private readonly string _dir;
    private readonly string _root;
    private readonly List<(ProcessStartInfo Start, TimeSpan Limit)> _runs = new();

    public UpdateStagingTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-update-staging-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _root = Path.Combine(_dir, "Update");
        File.WriteAllText(Path.Combine(_dir, "outside.txt"), "outside");
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Limits_AndDefaultRoot()
    {
        Assert.Equal(5000, UpdateStaging.MaxEntries);
        Assert.Equal(2147483648L, UpdateStaging.MaxUnpackedBytes);
        Assert.Equal(TimeSpan.FromSeconds(30), UpdateStaging.VersionTimeout);
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OpenTURZX", "Update"),
            UpdateStaging.DefaultRoot);
    }

    [Fact]
    public void CreateFolder_PreparesTheRootFirst()
    {
        var prepared = new List<string>();
        var staging = new UpdateStaging(_root, f =>
        {
            Assert.False(Directory.Exists(f));
            prepared.Add(f);
            return Prepare(f);
        });
        Assert.False(Directory.Exists(_root));

        string? folder = staging.CreateFolder();

        Assert.Equal(_root, Assert.Single(prepared));
        Assert.NotNull(folder);
        Assert.Equal(_root, Path.GetDirectoryName(folder));
        Assert.True(Directory.Exists(folder));
        Assert.Empty(Directory.GetFileSystemEntries(folder));
    }

    [Fact]
    public void CreateFolder_FailedPrepare_CreatesNothing()
    {
        string leftover = Path.Combine(_root, "leftover");
        Directory.CreateDirectory(leftover);

        Assert.Null(new UpdateStaging(_root, _ => false).CreateFolder());

        Assert.Equal(leftover, Assert.Single(Directory.GetFileSystemEntries(_root)));
    }

    [Fact]
    public void CreateFolder_RootIsAFile_ReturnsNull()
    {
        File.WriteAllText(_root, "x");
        Assert.Null(new UpdateStaging(_root, _ => true).CreateFolder());
    }

    [Fact]
    public void CreateFolder_Twice_GivesNewNameAndRemovesLeftovers()
    {
        var staging = Staging();
        string first = staging.CreateFolder()!;
        Directory.CreateDirectory(Path.Combine(first, "sub"));
        File.WriteAllText(Path.Combine(first, "sub", "old.txt"), "old");

        string second = staging.CreateFolder()!;

        Assert.NotEqual(first, second);
        Assert.Equal(second, Assert.Single(Directory.GetFileSystemEntries(_root)));
        Assert.Empty(Directory.GetFileSystemEntries(second));
    }

    [Fact]
    public void RemoveFolder_RemovesContentAndAcceptsMissingFolder()
    {
        var staging = Staging();
        string folder = staging.CreateFolder()!;
        Directory.CreateDirectory(Path.Combine(folder, "sub"));
        File.WriteAllText(Path.Combine(folder, "sub", "a.txt"), "a");

        staging.RemoveFolder(folder);
        Assert.False(Directory.Exists(folder));
        staging.RemoveFolder(folder);
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void RemoveFolder_RefusesEverythingButADirectChild()
    {
        var staging = Staging();
        string folder = staging.CreateFolder()!;
        string grandchild = Path.Combine(folder, "sub");
        Directory.CreateDirectory(grandchild);
        File.WriteAllText(Path.Combine(grandchild, "a.txt"), "a");
        string outside = Path.Combine(_dir, "other");
        Directory.CreateDirectory(outside);
        string[] before = Snapshot();

        foreach (string bad in new[] { _root, _root + "\\", outside, grandchild, Path.Combine(folder, ".."), Path.Combine(_root, "..", "other") })
            Assert.Throws<ArgumentException>("folder", () => staging.RemoveFolder(bad));
        Assert.Throws<ArgumentNullException>("folder", () => staging.RemoveFolder(null!));

        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public void RemoveFolder_FileInUse_DoesNotThrow()
    {
        var staging = Staging();
        string folder = staging.CreateFolder()!;
        string path = Path.Combine(folder, "held.txt");
        using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            staging.RemoveFolder(folder);
            Assert.True(File.Exists(path));
        }
    }

    [Fact]
    public async Task Unpack_WrongArguments_ThrowAndDeleteNothing()
    {
        var (staging, folder, package) = Start(Zip((Program, "exe")));
        string elsewhere = Path.Combine(_dir, "package.zip");
        File.Copy(package, elsewhere);
        string nested = Path.Combine(folder, "sub", "package.zip");
        string[] before = Snapshot();

        await Assert.ThrowsAsync<ArgumentNullException>("folder", () => staging.UnpackAsync(null!, package, "0.2.0"));
        await Assert.ThrowsAsync<ArgumentNullException>("packagePath", () => staging.UnpackAsync(folder, null!, "0.2.0"));
        await Assert.ThrowsAsync<ArgumentNullException>("version", () => staging.UnpackAsync(folder, package, null!));
        await Assert.ThrowsAsync<ArgumentException>("folder", () => staging.UnpackAsync(_root, package, "0.2.0"));
        await Assert.ThrowsAsync<ArgumentException>("folder", () => staging.UnpackAsync(_dir, elsewhere, "0.2.0"));
        await Assert.ThrowsAsync<ArgumentException>("packagePath", () => staging.UnpackAsync(folder, elsewhere, "0.2.0"));
        await Assert.ThrowsAsync<ArgumentException>("packagePath", () => staging.UnpackAsync(folder, nested, "0.2.0"));

        Assert.Equal(before, Snapshot());
        Assert.Empty(_runs);
    }

    [Fact]
    public async Task Unpack_GoodPackage_WritesAllFilesAndRunsTheProgramOnce()
    {
        string big = new('b', 200_000);
        var (staging, folder, package) = Start(Zip(
            (Program, "exe"), ("a/b/one.txt", big), (@"c\d\two.txt", "two"), ("empty/", ""), ("zero.bin", "")));

        Assert.Equal(UpdateUnpackResult.Ok, await Unpack(staging, folder, package));

        string files = UpdateStaging.ProgramFolder(folder);
        Assert.Equal(Path.Combine(folder, "files"), files);
        Assert.Equal(
            new[] { @"a\b\one.txt", @"c\d\two.txt", Program, "zero.bin" }.Order(StringComparer.Ordinal),
            Directory.GetFiles(files, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(files, f)).Order(StringComparer.Ordinal));
        Assert.Equal(Encoding.UTF8.GetBytes(big), File.ReadAllBytes(Path.Combine(files, "a", "b", "one.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(files, "c", "d", "two.txt")));
        Assert.Equal("exe", File.ReadAllText(Path.Combine(files, Program)));
        Assert.Empty(File.ReadAllBytes(Path.Combine(files, "zero.bin")));
        Assert.True(Directory.Exists(Path.Combine(files, "empty")));
        Assert.True(File.Exists(package));

        var (start, limit) = Assert.Single(_runs);
        Assert.Equal(Path.Combine(files, Program), start.FileName);
        Assert.Equal("--version", Assert.Single(start.ArgumentList));
        Assert.Equal(files, start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.True(start.CreateNoWindow);
        Assert.True(start.RedirectStandardOutput);
        Assert.Equal("1", start.Environment["DOTNET_DISABLE_GUI_ERRORS"]);
        Assert.Equal(UpdateStaging.VersionTimeout, limit);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData(@"..\x")]
    [InlineData("a/../../x")]
    [InlineData("/x")]
    [InlineData(@"\x")]
    [InlineData(@"C:\x")]
    [InlineData("C:x")]
    [InlineData(@"\\srv\s\x")]
    [InlineData("a:b")]
    [InlineData("a//b")]
    [InlineData("./x")]
    [InlineData("a./b")]
    [InlineData("a /b")]
    [InlineData("NUL")]
    [InlineData("/")]
    [InlineData("../")]
    [InlineData("a.txt")]
    public async Task Unpack_BadName_IsRefusedAndWritesNothingOutside(string name)
    {
        var (staging, folder, package) = Start(Zip((Program, "exe"), ("A.txt", "good"), (name, "bad")));
        string[] before = Snapshot(except: folder);

        Assert.Equal(UpdateUnpackResult.BadPackage, await Unpack(staging, folder, package));

        AssertRemoved(folder);
        Assert.Equal(before, Snapshot());
    }

    [Theory]
    [InlineData(5000, UpdateUnpackResult.Ok)]
    [InlineData(5001, UpdateUnpackResult.TooLarge)]
    public async Task Unpack_EntryCount_IsLimited(int count, UpdateUnpackResult expected)
    {
        var entries = Enumerable.Range(1, count - 1).Select(i => ("f" + i, "")).Prepend((Program, "exe"));
        var (staging, folder, package) = Start(Zip(entries.ToArray()));

        Assert.Equal(expected, await Unpack(staging, folder, package));

        Assert.Equal(expected == UpdateUnpackResult.Ok, Directory.Exists(folder));
        Assert.Equal(expected == UpdateUnpackResult.Ok ? 1 : 0, _runs.Count);
    }

    [Theory]
    [InlineData(100_000, UpdateUnpackResult.Ok)]
    [InlineData(100_001, UpdateUnpackResult.TooLarge)]
    public async Task Unpack_Size_IsCountedOverAllFiles(int total, UpdateUnpackResult expected)
    {
        var (staging, folder, package) = Start(
            Zip((Program, new string('p', 50_000)), ("b.txt", new string('b', total - 50_000))), maxBytes: 100_000);

        Assert.Equal(expected, await Unpack(staging, folder, package));

        Assert.Equal(expected == UpdateUnpackResult.Ok, Directory.Exists(folder));
        Assert.Equal(expected == UpdateUnpackResult.Ok ? 1 : 0, _runs.Count);
    }

    [Fact]
    public async Task Unpack_FileShorterThanItsHeader_IsBadPackage()
    {
        byte[] zip = Zip((Program, "exe"), ("last.txt", "12345"));
        int header = zip.AsSpan().LastIndexOf(new byte[] { 0x50, 0x4B, 0x01, 0x02 });
        Assert.Equal(5, BitConverter.ToInt32(zip, header + 24));
        BitConverter.GetBytes(500).CopyTo(zip, header + 24);
        var (staging, folder, package) = Start(zip);

        Assert.Equal(UpdateUnpackResult.BadPackage, await Unpack(staging, folder, package));
        AssertRemoved(folder);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5000)]
    public async Task Unpack_NotAZip_IsBadPackage(int length)
    {
        var bytes = new byte[length];
        new Random(1).NextBytes(bytes);
        var (staging, folder, package) = Start(bytes);

        Assert.Equal(UpdateUnpackResult.BadPackage, await Unpack(staging, folder, package));
        AssertRemoved(folder);
    }

    [Fact]
    public async Task Unpack_MissingPackage_Fails()
    {
        var (staging, folder, package) = Start(Array.Empty<byte>());
        File.Delete(package);

        Assert.Equal(UpdateUnpackResult.Failed, await Unpack(staging, folder, package));
        AssertRemoved(folder);
    }

    [Fact]
    public async Task Unpack_ProgramOnlyInSubfolder_IsMissingProgram()
    {
        var (staging, folder, package) = Start(Zip(("app/" + Program, "exe")));

        Assert.Equal(UpdateUnpackResult.MissingProgram, await Unpack(staging, folder, package));
        AssertRemoved(folder);
    }

    [Theory]
    [InlineData("0.2.0", GoodOutput, UpdateUnpackResult.Ok)]
    [InlineData("v0.2.0", GoodOutput, UpdateUnpackResult.Ok)]
    [InlineData("0.2.0.0", GoodOutput, UpdateUnpackResult.Ok)]
    [InlineData("V0.2.0-rc1+5", GoodOutput, UpdateUnpackResult.Ok)]
    [InlineData("0.2.0", "OpenTURZX 0.2.0", UpdateUnpackResult.Ok)]
    [InlineData("0.2.0.1", "OpenTURZX 0.2.0.1", UpdateUnpackResult.Ok)]
    [InlineData("0.2.0.2", "OpenTURZX 0.2.0.2", UpdateUnpackResult.Ok)]
    [InlineData("0.2.0", "OpenTURZX 0.2.0.1", UpdateUnpackResult.WrongVersion)]
    [InlineData("0.2.0", "0.2.0.0", UpdateUnpackResult.WrongVersion)]
    [InlineData("0.2.0", "OpenTURZX abc", UpdateUnpackResult.WrongVersion)]
    [InlineData("0.2.0", "", UpdateUnpackResult.WrongVersion)]
    [InlineData("0.2.0", null, UpdateUnpackResult.WrongVersion)]
    public async Task Unpack_ComparesTheVersion(string version, string? output, UpdateUnpackResult expected)
    {
        var (staging, folder, package) = Start(Zip((Program, "exe")), (_, _) => output);

        Assert.Equal(expected, await Unpack(staging, folder, package, version));

        Assert.Equal(expected == UpdateUnpackResult.Ok, Directory.Exists(folder));
        Assert.Single(_runs);
    }

    [Fact]
    public async Task Unpack_UnreadableExpectedVersion_IsWrongVersionWithoutARun()
    {
        var (staging, folder, package) = Start(Zip((Program, "exe")));

        Assert.Equal(UpdateUnpackResult.WrongVersion, await Unpack(staging, folder, package, "abc"));
        AssertRemoved(folder);
    }

    [Fact]
    public async Task Unpack_DefaultRunner_ProgramThatCannotStart_IsWrongVersion()
    {
        var staging = new UpdateStaging(_root, Prepare);
        string folder = staging.CreateFolder()!;
        string package = Path.Combine(folder, "package.zip");
        File.WriteAllBytes(package, Zip((Program, "this is not a program")));

        uint errorMode = SetErrorMode(0);
        try
        {
            Assert.Equal(UpdateUnpackResult.WrongVersion, await Unpack(staging, folder, package));
        }
        finally
        {
            SetErrorMode(errorMode);
        }
        Assert.False(Directory.Exists(folder));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("empty")]
    [InlineData("mz only")]
    [InlineData("x86")]
    public async Task Run_InvalidProgram_ReturnsNull(string kind)
    {
        string program = Path.Combine(_dir, "invalid.exe");
        File.WriteAllBytes(program, kind switch
        {
            "text" => Encoding.ASCII.GetBytes("this is not a program"),
            "empty" => Array.Empty<byte>(),
            "mz only" => Encoding.ASCII.GetBytes("MZ"),
            _ => X86Header(),
        });
        var start = new ProcessStartInfo(program)
        {
            Arguments = "/d /c echo hello",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };

        uint errorMode = SetErrorMode(0);
        try
        {
            Assert.Null(await UpdateStaging.RunAsync(start, TestLimit, CancellationToken.None).WaitAsync(TestLimit));
        }
        finally
        {
            SetErrorMode(errorMode);
        }
    }

    [Fact]
    public async Task Unpack_CancelledBeforeTheCall_IsCancelled()
    {
        var (staging, folder, package) = Start(Zip((Program, "exe")));

        Assert.Equal(UpdateUnpackResult.Cancelled,
            await staging.UnpackAsync(folder, package, "0.2.0", new CancellationToken(true)).WaitAsync(TestLimit));
        AssertRemoved(folder);
    }

    [Fact]
    public async Task Unpack_CancelledInsideTheRunner_IsCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var (staging, folder, package) = Start(Zip((Program, "exe")), (_, token) =>
        {
            cancel.Cancel();
            token.ThrowIfCancellationRequested();
            return GoodOutput;
        });

        Assert.Equal(UpdateUnpackResult.Cancelled,
            await staging.UnpackAsync(folder, package, "0.2.0", cancel.Token).WaitAsync(TestLimit));
        Assert.Single(_runs);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Unpack_UnexpectedError_IsThrownAndRemovesTheFolder()
    {
        var (staging, folder, package) = Start(Zip((Program, "exe")), (_, _) => throw new InvalidOperationException("boom"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Unpack(staging, folder, package));
        Assert.Equal("boom", ex.Message);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Run_ReturnsTheOutputOnlyForExitCode0()
    {
        Assert.Equal("hello", (await Run("echo hello", TestLimit))?.Trim());
        Assert.Null(await Run("echo hello& exit 3", TestLimit));
    }

    [Fact]
    public async Task Run_TimeLimit_ReturnsNull()
    {
        var watch = Stopwatch.StartNew();
        Assert.Null(await Run("ping -n 30 127.0.0.1", TimeSpan.FromMilliseconds(500)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the program is stopped at the time limit");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public async Task Run_Cancelled_Throws(int afterMs)
    {
        using var cancel = new CancellationTokenSource();
        if (afterMs == 0) cancel.Cancel();
        else cancel.CancelAfter(afterMs);
        var watch = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("ping -n 30 127.0.0.1", TestLimit, cancel.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "the program is stopped on cancel");
    }

    [Fact]
    public async Task Run_MissingProgram_ReturnsNull()
    {
        var start = new ProcessStartInfo(Path.Combine(_dir, "missing.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        Assert.Null(await UpdateStaging.RunAsync(start, TestLimit, CancellationToken.None).WaitAsync(TestLimit));
    }

    private static Task<string?> Run(string command, TimeSpan limit, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
        {
            Arguments = "/d /c " + command,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        return UpdateStaging.RunAsync(start, limit, cancellationToken).WaitAsync(TestLimit);
    }

    // An x64 command processor whose header names the x86 machine instead.
    private static byte[] X86Header()
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        int machine = BitConverter.ToInt32(bytes, 0x3C) + 4;
        Assert.Equal(0x8664, BitConverter.ToUInt16(bytes, machine));
        BitConverter.GetBytes((ushort)0x014C).CopyTo(bytes, machine);
        return bytes;
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);

    private static bool Prepare(string folder)
    {
        Directory.CreateDirectory(folder);
        return true;
    }

    private UpdateStaging Staging(Func<ProcessStartInfo, CancellationToken, string?>? run = null,
        long maxBytes = UpdateStaging.MaxUnpackedBytes) =>
        new(_root, Prepare, (start, limit, token) =>
        {
            _runs.Add((start, limit));
            return Task.FromResult(run is null ? GoodOutput : run(start, token));
        }, maxBytes);

    // Creates the staging folder with the package in it, as it looks after a download.
    private (UpdateStaging Staging, string Folder, string Package) Start(byte[] zip,
        Func<ProcessStartInfo, CancellationToken, string?>? run = null, long maxBytes = UpdateStaging.MaxUnpackedBytes)
    {
        var staging = Staging(run, maxBytes);
        string folder = staging.CreateFolder()!;
        string package = Path.Combine(folder, "package.zip");
        File.WriteAllBytes(package, zip);
        return (staging, folder, package);
    }

    private static Task<UpdateUnpackResult> Unpack(UpdateStaging staging, string folder, string package, string version = "0.2.0") =>
        staging.UnpackAsync(folder, package, version).WaitAsync(TestLimit);

    private void AssertRemoved(string folder)
    {
        Assert.False(Directory.Exists(folder));
        Assert.Empty(_runs);
    }

    private string[] Snapshot(string? except = null) =>
        Directory.GetFileSystemEntries(_dir, "*", SearchOption.AllDirectories)
            .Where(p => except is null || (p != except && !p.StartsWith(except + "\\", StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal).ToArray();

    private static byte[] Zip(params (string Name, string Text)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                using Stream body = zip.CreateEntry(name).Open();
                body.Write(Encoding.UTF8.GetBytes(text));
            }
        }
        return memory.ToArray();
    }
}
