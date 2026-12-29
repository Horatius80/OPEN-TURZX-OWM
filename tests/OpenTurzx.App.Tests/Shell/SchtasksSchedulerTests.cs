// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 AS1: schtasks.exe adapter over an injectable process runner. Never runs the real schtasks.exe.
public sealed class SchtasksSchedulerTests
{
    private const string TaskName = @"\OpenTURZX\OpenTURZX Autostart";
    private const string Xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?><Task version=\"1.2\"/>";

    private static string SystemSchtasks =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "schtasks.exe");

    [Fact]
    public void Create_RunsSchtasksWithExactArgumentList_WritesUtf16TempXml_AndDeletesItAfterwards()
    {
        var runner = new FakeRunner();
        string? tempPath = null;
        bool existedDuringRun = false;
        byte[] bytesDuringRun = Array.Empty<byte>();
        runner.OnRun = (file, args) =>
        {
            tempPath = args[4];
            existedDuringRun = File.Exists(args[4]);
            bytesDuringRun = File.ReadAllBytes(args[4]);
            return (0, "", "");
        };
        var sut = new SchtasksScheduler(runner);

        sut.Create(Xml);

        Assert.Equal(1, runner.Calls);
        Assert.Equal(SystemSchtasks, runner.File);
        Assert.Equal(6, runner.Args!.Length);
        Assert.Equal(new[] { "/Create", "/TN", TaskName, "/XML" }, runner.Args.Take(4));
        Assert.Equal("/F", runner.Args[5]);
        Assert.NotNull(tempPath);
        Assert.True(existedDuringRun, "temp XML file did not exist while schtasks ran");
        Assert.True(bytesDuringRun.Length >= 2 && bytesDuringRun[0] == 0xFF && bytesDuringRun[1] == 0xFE,
            "temp XML file is not UTF-16 LE with BOM");
        Assert.Equal(Xml, Encoding.Unicode.GetString(bytesDuringRun, 2, bytesDuringRun.Length - 2));
        Assert.False(File.Exists(tempPath!), "temp XML file was not deleted after success");
    }

    [Fact]
    public void Create_NonZeroExit_ThrowsWithStderrText_AndDeletesTempFile()
    {
        var runner = new FakeRunner { Result = (1, "", "ERROR: Access is denied.") };
        var sut = new SchtasksScheduler(runner);

        var ex = Assert.Throws<InvalidOperationException>(() => sut.Create(Xml));

        Assert.Contains("Access is denied", ex.Message);
        Assert.DoesNotContain(Path.GetTempPath(), ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, runner.Calls);
        Assert.False(File.Exists(runner.Args![4]), "temp XML file was not deleted after failure");
    }

    [Fact]
    public void Delete_RunsSchtasksDeleteWithTaskNameAndForce()
    {
        var runner = new FakeRunner();
        var sut = new SchtasksScheduler(runner);

        sut.Delete();

        Assert.Equal(1, runner.Calls);
        Assert.Equal(SystemSchtasks, runner.File);
        Assert.Equal(new[] { "/Delete", "/TN", TaskName, "/F" }, runner.Args);
    }

    [Fact]
    public void Delete_TaskMissing_NonZeroExit_IsNotAnError()
    {
        var runner = new FakeRunner { Result = (1, "", "ERROR: The system cannot find the file specified.") };
        var sut = new SchtasksScheduler(runner);

        var ex = Record.Exception(() => sut.Delete());

        Assert.Null(ex);
        Assert.Equal(1, runner.Calls);
    }

    [Fact]
    public void QueryXml_ZeroExit_ReturnsStdout()
    {
        const string stored = "<Task version=\"1.2\"/>";
        var runner = new FakeRunner { Result = (0, stored, "") };
        var sut = new SchtasksScheduler(runner);

        var result = sut.QueryXml();

        Assert.Equal(new[] { "/Query", "/TN", TaskName, "/XML" }, runner.Args);
        Assert.Equal(stored, result);
    }

    [Fact]
    public void QueryXml_NonZeroExit_ReturnsNull()
    {
        var runner = new FakeRunner { Result = (1, "", "ERROR: The system cannot find the file specified.") };
        var sut = new SchtasksScheduler(runner);

        var result = sut.QueryXml();

        Assert.Equal(1, runner.Calls);
        Assert.Null(result);
    }

    private sealed class FakeRunner : IProcessRunner
    {
        public int Calls;
        public string? File;
        public string[]? Args;
        public (int ExitCode, string StdOut, string StdErr) Result = (0, "", "");
        public Func<string, IReadOnlyList<string>, (int ExitCode, string StdOut, string StdErr)>? OnRun;

        public (int ExitCode, string StdOut, string StdErr) Run(string file, IReadOnlyList<string> args)
        {
            Calls++;
            File = file;
            Args = args.ToArray();
            return OnRun is null ? Result : OnRun(file, args);
        }
    }
}
