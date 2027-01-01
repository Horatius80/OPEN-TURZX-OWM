// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;
using Svc = OpenTurzx.BootService.Program;
using ScResult = OpenTurzx.BootService.ScResult;

namespace OpenTurzx.Core.Tests.Service;

// Fake sc and temp folder only: never touches the real service or ProgramData.
public sealed class BootServiceInstallTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-svcinst-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _calls = new();
    private readonly List<string> _log = new();
    private readonly Dictionary<string, ScResult> _results = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private ScResult Sc(string args)
    {
        string verb = args.Split(' ')[0];
        _calls.Add(verb);
        return _results.TryGetValue(verb, out var r) ? r : new ScResult(0, "");
    }

    private void Set(string verb, int code, string output = "reason") => _results[verb] = new ScResult(code, output);

    private int Register() => Svc.RegisterService(@"C:\temp\x\svc.exe", Sc, _log.Add);

    private int Remove() => Svc.RemoveService(_dir, Sc, _log.Add);

    [Fact]
    public void CreateFails_ReturnsCode_Logs_AndStops()
    {
        Set("query", 1060);
        Set("create", 5, "Access is denied.");
        Assert.Equal(5, Register());
        Assert.Equal(new[] { "query", "create" }, _calls);
        Assert.Equal("sc create failed (exit 5): Access is denied.", Assert.Single(_log));
    }

    [Fact]
    public void AlreadyExistsAndRunning_Succeeds()
    {
        Set("query", 1060);
        Set("create", 1073);
        Set("start", 1056);
        Assert.Equal(0, Register());
        Assert.Equal(new[] { "query", "create", "description", "failure", "start" }, _calls);
        Assert.Empty(_log);
    }

    [Fact]
    public void ConfigFails_StillStarts_ReturnsConfigCode()
    {
        Set("config", 5);
        Assert.Equal(5, Register());
        Assert.Equal(new[] { "query", "config", "description", "failure", "start" }, _calls);
        Assert.Equal("sc config failed (exit 5): reason", Assert.Single(_log));
    }

    [Theory]
    [InlineData(1053, "")]
    [InlineData(-1, "timeout")]
    public void StartFails_ReturnsCode_AndLogs(int code, string output)
    {
        Set("start", code, output);
        Assert.Equal(code, Register());
        Assert.Equal($"sc start failed (exit {code}): {output}", Assert.Single(_log));
    }

    [Fact]
    public void DescriptionAndFailureErrors_AreLoggedOnly()
    {
        Set("description", 1);
        Set("failure", 1);
        Assert.Equal(0, Register());
        Assert.Equal(2, _log.Count);
    }

    [Theory]
    [InlineData(1060)]
    [InlineData(1072)]
    public void Remove_GoneService_Succeeds(int deleteCode)
    {
        Set("stop", 1062);
        Set("delete", deleteCode);
        Assert.Equal(0, Remove());
        Assert.Equal(new[] { "stop", "delete" }, _calls);
        Assert.Empty(_log);
    }

    [Fact]
    public void Remove_DeleteFails_ReturnsCode_AndStillCleansFolder()
    {
        Directory.CreateDirectory(_dir);
        Set("delete", 5);
        Assert.Equal(5, Remove());
        Assert.False(Directory.Exists(_dir));
        Assert.Equal("sc delete failed (exit 5): reason", Assert.Single(_log));
    }

    private static ScResult State(int code, string name) => new(0,
        $"SERVICE_NAME: x \r\n        TYPE               : 10  WIN32_OWN_PROCESS  \r\n        STATE              : {code}  {name} \r\n        WIN32_EXIT_CODE    : 0  (0x0)");

    [Fact]
    public void Remove_StopPending_WaitsForStopped_BeforeDelete()
    {
        var states = new Queue<ScResult>(new[] { State(3, "STOP_PENDING"), State(3, "STOP_PENDING"), State(1, "STOPPED") });
        ScResult Run(string args) => args.StartsWith("query ") ? Dequeue(args) : Sc(args);
        ScResult Dequeue(string args) { Sc(args); return states.Dequeue(); }

        Assert.Equal(0, Svc.RemoveService(_dir, Run, _log.Add, _ => { }));

        Assert.Equal(new[] { "stop", "query", "query", "query", "delete" }, _calls);
    }

    [Fact]
    public void Remove_NeverStops_WaitIsLimited_ThenDeletes()
    {
        _results["query"] = State(3, "STOP_PENDING");
        int slept = 0;

        Assert.Equal(0, Svc.RemoveService(_dir, Sc, _log.Add, ms => slept += ms));

        Assert.InRange(slept, 8_000, 15_000);
        Assert.Equal("delete", _calls[^1]);
    }

    [Fact]
    public void Remove_LockedFile_IsLogged_ReturnsZero()
    {
        Directory.CreateDirectory(_dir);
        string held = Path.Combine(_dir, "held.bin");
        using (new FileStream(held, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Equal(0, Remove());
        }
        Assert.Contains(_log, l => l.Contains(held));
        Assert.True(_log.Count >= 2);
    }

    private string LogPath => Path.Combine(_dir, "install.log");

    [Fact]
    public void Log_MissingFolder_DoesNotThrow_OrCreateIt()
    {
        Svc.AppendInstallLog(_dir, "x");
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public void Log_HeldFile_DoesNotThrow()
    {
        Directory.CreateDirectory(_dir);
        using (new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            Assert.Null(Record.Exception(() => Svc.AppendInstallLog(_dir, "x")));
        }
        Assert.Equal(0, new FileInfo(LogPath).Length);
    }

    [Fact]
    public void Log_TwoCalls_TwoLines_WithUtcTime_AndNoBreaks()
    {
        Directory.CreateDirectory(_dir);
        Svc.AppendInstallLog(_dir, "first");
        Svc.AppendInstallLog(_dir, "a\r\nb");
        string[] lines = File.ReadAllLines(LogPath);
        Assert.Equal(2, lines.Length);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ first$", lines[0]);
        Assert.Matches(@"Z a +b$", lines[1]);
    }

    [Theory]
    [InlineData("Access is denied.")]
    [InlineData("")]
    public void Log_FailedScStep_HasVerbCodeAndMessage(string output)
    {
        Directory.CreateDirectory(_dir);
        Set("query", 1060);
        Set("create", 5, output);
        Assert.Equal(5, Svc.RegisterService(@"C:\temp\x\svc.exe", Sc, l => Svc.AppendInstallLog(_dir, l)));
        Assert.EndsWith($"sc create failed (exit 5): {output}", Assert.Single(File.ReadAllLines(LogPath)));
    }

    [Fact]
    public void Log_WriteFails_ExitCodeUnchanged()
    {
        Set("query", 1060);
        Set("create", 5);
        Assert.Equal(5, Svc.RegisterService(@"C:\temp\x\svc.exe", Sc, l => Svc.AppendInstallLog(_dir, l)));
    }

    [Fact]
    public void SecuredFolder_MissingOrPlain_IsFalse()
    {
        Assert.False(Svc.IsSecuredFolder(_dir));
        Directory.CreateDirectory(_dir);
        Assert.False(Svc.IsSecuredFolder(_dir));
    }
}
