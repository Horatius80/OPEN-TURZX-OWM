// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// The file replacement is real and works in a temp folder. Processes, clock, mutex and events are faked.
[Collection("AppBootstrapStatics")]
public sealed class ApplyUpdateCommandTests : IDisposable
{
    private const int ParentPid = 42;
    private const string Program = "OpenTURZX.exe";
    private const string Language = @"lang\en.json";
    private const string StartNew = "start --updated 9.8.7.6";
    private const string StartOld = "start --update-failed";
    private const string MixedText = "may hold a mix of both versions";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-apply-update-tests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _target;
    private readonly string _log;
    private readonly string _program;
    private readonly FakeClock _clock = new();
    private readonly FakeSystem _system;
    private readonly Dictionary<string, string> _old;
    private readonly Dictionary<string, string> _new;

    public ApplyUpdateCommandTests()
    {
        _root = Path.Combine(_dir, "Update");
        _target = Path.Combine(_dir, "app");
        _log = Path.Combine(_dir, "settings", "logs", "update.log");
        _program = NewPackage(Path.Combine(_root, "a1", "files"));
        Write(_target, Program, "old program");
        Write(_target, Language, "old language");
        Write(_target, "user.txt", "not part of the package");
        _old = Snapshot();
        _new = new Dictionary<string, string>(_old)
        {
            [Program] = "new program",
            [Language] = "new language",
            ["added.dll"] = "new library",
        };
        _system = new FakeSystem(_clock) { Parent = { ProgramPath = Path.Combine(_target, Program) } };
    }

    public void Dispose()
    {
        _system.FileLock?.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Success_PutsTheFullNewVersionInPlace()
    {
        var heldAtLine = new List<bool>();
        _clock.Asked = () => heldAtLine.Add(_system.Held);
        _system.SignalWait = _ => true;

        Assert.Equal(ApplyUpdateCommand.Updated, Run());

        Assert.Equal(_new, Snapshot());
        Assert.Equal(new[]
        {
            "open 42", "ready 42", "wait for parent 60", "hold 10", "editor " + _target, "signal", "release", StartNew,
        }, _system.Calls);
        Assert.Equal(Path.Combine(_target, Program), _system.StartedPath);
        Assert.Equal(0, _system.App.Stops);
        AssertEverythingFree();

        string[] lines = File.ReadAllLines(_log);
        Assert.Equal(lines.Length, heldAtLine.Count);
        int[] swapLines = Enumerable.Range(0, lines.Length)
            .Where(i => lines[i].Contains(" Rename ") || lines[i].Contains(" Place ") || lines[i].Contains(" Write ")).ToArray();
        Assert.Equal(8, swapLines.Length);
        Assert.All(swapLines, i => Assert.True(heldAtLine[i], lines[i]));
        Assert.All(lines, line => Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z \S", line));
        Assert.NotEqual(0xEF, File.ReadAllBytes(_log)[0]);
    }

    [Fact]
    public void ParentNeverEnds_ChangesAndStartsNothing()
    {
        _system.Parent.Exited = false;

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        Assert.Equal(_old, Snapshot());
        Assert.Equal(new[] { "open 42", "ready 42", "wait for parent 60" }, _system.Calls);
        AssertEverythingFree();
    }

    [Theory]
    [InlineData("editor")]
    [InlineData("mutex")]
    [InlineData("signal")]
    [InlineData("editor exception")]
    public void NothingIsReplaced_WhenTheSwapCannotBegin(string problem)
    {
        if (problem == "editor") _system.EditorOpen = () => true;
        if (problem == "editor exception") _system.EditorOpen = () => throw new NotSupportedException();
        if (problem == "mutex") _system.Busy = true;
        if (problem == "signal") _system.HasSignal = false;

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        AssertOldVersionStartedOnce();
        Assert.DoesNotContain(StartNew, _system.Calls);
        Assert.DoesNotContain("Rename", File.ReadAllText(_log));
    }

    [Fact]
    public void SwapError_KeepsTheOldVersion()
    {
        using (Lock(Language))
        {
            Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());
        }

        AssertOldVersionStartedOnce();
        Assert.DoesNotContain(StartNew, _system.Calls);
    }

    [Fact]
    public void SwapErrorWithBlockedRollback_IsLoggedAndRestoredLater()
    {
        // The language file stops the swap, and the program placed before it cannot be moved back at first.
        using FileStream language = Lock(Language);
        _clock.Asked = () =>
        {
            if (_system.FileLock is null && _system.Pauses == 0 && Read(Program) == "new program")
                _system.FileLock = Lock(Program);
        };
        _system.Paused = () => _system.FileLock?.Dispose();

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        language.Dispose();
        AssertOldVersionStartedOnce();
        Assert.DoesNotContain(StartNew, _system.Calls);
        Assert.Contains("RollbackFailed", File.ReadAllText(_log));
        Assert.Contains(MixedText, File.ReadAllText(_log));
    }

    [Fact]
    public void NewAppDoesNotStart_RestoresTheOldVersion()
    {
        _system.NewAppStarts = false;

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        AssertOldVersionStartedOnce();
    }

    [Fact]
    public void NoSuccessEvent_StopsTheAppAfter90SecondsAndRestores()
    {
        TimeSpan stoppedAfter = default;
        long start = 0;
        _system.Started = () => start = _clock.GetTimestamp();
        _system.App.Stopped = () => stoppedAfter = _clock.GetElapsedTime(start);

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        AssertOldVersionStartedOnce();
        Assert.Equal(1, _system.App.Stops);
        Assert.InRange(stoppedAfter.TotalSeconds, 90, 91);
        Assert.Equal(new[] { "release", StartNew, "stop", "hold 10", "release", StartOld }, _system.Calls.TakeLast(6));
    }

    [Fact]
    public void EarlyExit_StopsItsChildrenAndRestores()
    {
        _system.App.Exited = true;

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        AssertOldVersionStartedOnce();
        Assert.Equal(1, _system.App.Stops);
    }

    [Fact]
    public void SuccessEventTogetherWithTheExit_IsASuccess()
    {
        _system.App.Exited = true;
        _system.SignalWait = time => time == TimeSpan.Zero;

        Assert.Equal(ApplyUpdateCommand.Updated, Run());

        Assert.Equal(_new, Snapshot());
        Assert.Equal(0, _system.App.Stops);
        AssertEverythingFree();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExceptionWhileWaiting_RestoresTheOldVersion(bool stopFailsToo)
    {
        _system.SignalWait = _ => throw new NotSupportedException();
        if (stopFailsToo) _system.App.Stopped = () => throw new NotSupportedException();

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        AssertOldVersionStartedOnce();
        Assert.Equal(1, _system.App.Stops);
        Assert.Contains(nameof(NotSupportedException), File.ReadAllText(_log));
    }

    [Fact]
    public void BlockedRollback_IsTriedAgainUntilTheOldVersionIsBack()
    {
        _system.App.Exited = true;
        _system.Started = () => _system.FileLock ??= Lock(Program);
        _system.Paused = () =>
        {
            if (_system.Pauses == 2) _system.FileLock!.Dispose();
        };

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        AssertOldVersionStartedOnce();
        Assert.Equal(2, _system.Pauses);
    }

    [Fact]
    public void RollbackThatStaysBlocked_StartsNothingAndReportsAMixedFolder()
    {
        _system.App.Exited = true;
        _system.Started = () => _system.FileLock ??= Lock(Program);

        Assert.Equal(ApplyUpdateCommand.MixedFolder, Run());

        Assert.Equal(4, _system.Pauses);
        Assert.DoesNotContain(StartOld, _system.Calls);
        Assert.Contains(MixedText, File.ReadAllText(_log));
        AssertEverythingFree();
    }

    [Theory]
    [InlineData("no pid")]
    [InlineData("parent not found")]
    [InlineData("younger parent")]
    [InlineData("parent path unknown")]
    [InlineData("other parent program")]
    [InlineData("parent program missing")]
    [InlineData("target is the root")]
    [InlineData("target below the root")]
    [InlineData("target above the program")]
    [InlineData("program outside the root")]
    [InlineData("program in the root")]
    [InlineData("program in a folder of the root")]
    [InlineData("program in a similar root")]
    public void Refusal_ChangesNothingAndGivesNoReadySignal(string reason)
    {
        int? pid = ParentPid;
        string program = _program;
        FakeProcess parent = _system.Parent;
        switch (reason)
        {
            case "no pid": pid = null; break;
            case "parent not found": _system.ParentFound = false; break;
            case "younger parent": parent.StartTime = _system.OwnStartTime.AddTicks(1); break;
            case "parent path unknown": parent.ProgramPath = null; break;
            case "other parent program": parent.ProgramPath = Write(_target, "other.exe", "other"); break;
            case "parent program missing": parent.ProgramPath = Path.Combine(_dir, "empty", Program); break;
            case "target is the root": parent.ProgramPath = Write(_root, Program, "old"); break;
            case "target below the root": parent.ProgramPath = Write(Path.Combine(_root, "b2"), Program, "old"); break;
            case "target above the program": parent.ProgramPath = Write(_dir, Program, "old"); break;
            case "program outside the root": program = NewPackage(Path.Combine(_dir, "x", "files")); break;
            case "program in the root": program = NewPackage(_root); break;
            case "program in a folder of the root": program = NewPackage(Path.Combine(_root, "x")); break;
            case "program in a similar root": program = NewPackage(Path.Combine(_root + "2", "x", "files")); break;
            default: throw new ArgumentOutOfRangeException(nameof(reason));
        }
        Dictionary<string, string> before = Snapshot(_dir);

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run(pid, program));

        Assert.True(File.Exists(_log));
        File.Delete(_log);
        Assert.Equal(before, Snapshot(_dir));
        Assert.DoesNotContain(_system.Calls, call => !call.StartsWith("open ", StringComparison.Ordinal));
        AssertEverythingFree();
    }

    [Fact]
    public void ParentWithTheSameStartTime_IsAccepted()
    {
        _system.Parent.StartTime = _system.OwnStartTime;
        _system.SignalWait = _ => true;

        Assert.Equal(ApplyUpdateCommand.Updated, Run());
        Assert.Equal(_new, Snapshot());
    }

    [Fact]
    public void FailedReadySignal_StopsBeforeWaiting()
    {
        _system.ReadyWorks = false;

        Assert.Equal(ApplyUpdateCommand.NotUpdated, Run());

        Assert.Equal(_old, Snapshot());
        Assert.Equal(new[] { "open 42", "ready 42" }, _system.Calls);
        AssertEverythingFree();
    }

    [Fact]
    public void LogThatCannotBeWritten_DoesNotStopTheUpdate()
    {
        Directory.CreateDirectory(_log);
        _system.SignalWait = _ => true;

        Assert.Equal(ApplyUpdateCommand.Updated, Run());
        Assert.Equal(_new, Snapshot());
    }

    [Fact]
    public void Arguments_AreParsed()
    {
        LaunchArgs args = LaunchArgs.Parse(new[] { "--apply-update", "--parent", "42" });
        Assert.True(args.ApplyUpdate);
        Assert.Equal(42, args.ParentPid);
        Assert.False(args.HasError);
        Assert.Empty(args.Unknown);

        LaunchArgs none = LaunchArgs.Parse(Array.Empty<string>());
        Assert.False(none.ApplyUpdate);
        Assert.Null(none.ParentPid);
        Assert.False(none.HasError);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 1")]
    [InlineData("99999999999")]
    public void InvalidParent_IsAnError(string? value)
    {
        string[] start = { "--apply-update", "--parent" };
        LaunchArgs args = LaunchArgs.Parse(value is null ? start : start.Append(value).ToArray());

        Assert.True(args.ApplyUpdate);
        Assert.True(args.HasError);
        Assert.Null(args.ParentPid);
    }

    [Fact]
    public void Bootstrap_RunsTheCommandWithoutTrayOrWindow()
    {
        int created = 0;
        string settings = Path.Combine(_dir, "bootstrap");

        int code = AppBootstrap.Run(new[] { "--apply-update", "--parent", "1", "--settings-dir", settings }, new BootstrapOverrides
        {
            InstanceSuffix = NewSuffix(),
            TrayFactory = _ => { created++; throw new InvalidOperationException(); },
            WindowHostFactory = _ => { created++; throw new InvalidOperationException(); },
        });

        Assert.Equal(ApplyUpdateCommand.NotUpdated, code);
        Assert.False(AppBootstrap.OwnerRunning);
        Assert.Equal(0, created);
        Assert.Equal(new[] { @"logs\update.log" }, Snapshot(settings).Keys);
    }

    [Fact]
    public void Windows_OpensARunningProcessOnly()
    {
        var system = new WindowsUpdateSystem(NewSuffix());
        using IUpdateProcess? own = system.OpenParent(Environment.ProcessId);

        Assert.NotNull(own);
        Assert.Equal(system.OwnStartTime, own!.StartTime);
        Assert.Equal(Environment.ProcessPath, own.ProgramPath, ignoreCase: true);
        Assert.False(own.WaitForExit(TimeSpan.Zero));
        Assert.Null(system.OpenParent(int.MaxValue));
        Assert.Null(system.StartProgram(Path.Combine(_dir, "missing.exe"), ""));
    }

    [Fact]
    public void Windows_SignalsOnlyAnExistingReadyEvent()
    {
        var system = new WindowsUpdateSystem(NewSuffix());
        int pid = -Random.Shared.Next(1, int.MaxValue);
        string name = ApplyUpdateCommand.ReadyEventName(pid);
        Assert.Equal(@"Local\OpenTURZX.UpdateReady." + pid, name);

        Assert.False(system.SignalReady(pid));
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name, out bool createdNew);
        Assert.True(createdNew);
        Assert.True(system.SignalReady(pid));
        Assert.True(ready.WaitOne(0));
    }

    [Fact]
    public void Windows_HoldsTheInstanceAndTheSuccessEventOnce()
    {
        string suffix = NewSuffix();
        var system = new WindowsUpdateSystem(suffix);

        using (IDisposable? first = system.HoldInstance(TimeSpan.Zero))
        {
            Assert.NotNull(first);
            Assert.Null(system.HoldInstance(TimeSpan.Zero));
        }
        using (IDisposable? again = system.HoldInstance(TimeSpan.Zero)) Assert.NotNull(again);

        using IUpdateSignal? signal = system.CreateSuccessSignal();
        Assert.NotNull(signal);
        Assert.Null(system.CreateSuccessSignal());
        Assert.False(signal!.Wait(TimeSpan.Zero));
        Assert.Equal(@"Local\OpenTURZX.Updated" + suffix, ApplyUpdateCommand.SuccessEventName(suffix));
        using var other = new EventWaitHandle(false, EventResetMode.ManualReset, ApplyUpdateCommand.SuccessEventName(suffix));
        other.Set();
        Assert.True(signal.Wait(TimeSpan.Zero));
    }

    private int Run() => Run(ParentPid, _program);

    private int Run(int? pid, string program) =>
        new ApplyUpdateCommand(_system, program, _root, "9.8.7.6", _log, _clock).Run(pid);

    private void AssertOldVersionStartedOnce()
    {
        Assert.Equal(_old, Snapshot());
        Assert.Equal(StartOld, _system.Calls[^1]);
        Assert.Single(_system.Calls, StartOld);
        AssertEverythingFree();
    }

    private void AssertEverythingFree()
    {
        Assert.False(_system.Held);
        Assert.DoesNotContain(true, _system.HeldAtStart);
        Assert.Equal(0, _system.OpenObjects);
    }

    private static string NewSuffix() => ".test." + Guid.NewGuid().ToString("N");

    private static string NewPackage(string folder)
    {
        Write(folder, Language, "new language");
        Write(folder, "added.dll", "new library");
        return Write(folder, Program, "new program");
    }

    private static string Write(string folder, string name, string text)
    {
        string path = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Read(string name)
    {
        string path = Path.Combine(_target, name);
        return File.Exists(path) ? File.ReadAllText(path) : "";
    }

    private FileStream Lock(string name) =>
        new(Path.Combine(_target, name), FileMode.Open, FileAccess.Read, FileShare.Read);

    private Dictionary<string, string> Snapshot() => Snapshot(_target);

    private static Dictionary<string, string> Snapshot(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(folder, path), File.ReadAllText);

    private sealed class FakeClock : TimeProvider
    {
        private long _ticks;
        public Action? Asked { get; set; }
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(TimeSpan time) => _ticks += time.Ticks;

        public override DateTimeOffset GetUtcNow()
        {
            Asked?.Invoke();
            return new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero).AddTicks(_ticks);
        }
    }

    private sealed class FakeSystem : IApplyUpdateSystem
    {
        private readonly FakeClock _clock;

        public FakeSystem(FakeClock clock)
        {
            _clock = clock;
            SignalWait = time => { clock.Advance(time); return false; };
            Parent = new FakeProcess(this) { Exited = true, StartTime = OwnStartTime.AddMinutes(-5) };
            App = new FakeProcess(this);
        }

        public List<string> Calls { get; } = new();
        public List<bool> HeldAtStart { get; } = new();
        public FakeProcess Parent { get; }
        public FakeProcess App { get; }
        public FileStream? FileLock { get; set; }
        public string? StartedPath { get; private set; }
        public int OpenObjects { get; set; }
        public int Pauses { get; private set; }
        public bool Held { get; private set; }
        public bool Busy { get; set; }
        public bool ParentFound { get; set; } = true;
        public bool ReadyWorks { get; set; } = true;
        public bool HasSignal { get; set; } = true;
        public bool NewAppStarts { get; set; } = true;
        public Func<bool> EditorOpen { get; set; } = () => false;
        public Func<TimeSpan, bool> SignalWait { get; set; }
        public Action? Started { get; set; }
        public Action? Paused { get; set; }
        public DateTime OwnStartTime { get; } = new(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        public IUpdateProcess? OpenParent(int pid)
        {
            Calls.Add("open " + pid);
            if (!ParentFound) return null;
            OpenObjects++;
            return Parent;
        }

        public bool IsEditorOpen(string folder)
        {
            Assert.True(Held);
            Calls.Add("editor " + folder);
            return EditorOpen();
        }

        public bool SignalReady(int parentPid)
        {
            Calls.Add("ready " + parentPid);
            return ReadyWorks;
        }

        public IDisposable? HoldInstance(TimeSpan wait)
        {
            Calls.Add("hold " + wait.TotalSeconds);
            if (Busy) return null;
            Assert.False(Held);
            Held = true;
            return new Releaser(() => { Held = false; Calls.Add("release"); });
        }

        public IUpdateSignal? CreateSuccessSignal()
        {
            Calls.Add("signal");
            if (!HasSignal) return null;
            OpenObjects++;
            return new FakeSignal(this);
        }

        public IUpdateProcess? StartProgram(string path, string arguments)
        {
            Calls.Add("start " + arguments);
            HeldAtStart.Add(Held);
            StartedPath = path;
            bool isNew = arguments.StartsWith("--updated", StringComparison.Ordinal);
            if (isNew && !NewAppStarts) return null;
            OpenObjects++;
            if (isNew) Started?.Invoke();
            return isNew ? App : new FakeProcess(this);
        }

        public void Pause(TimeSpan time)
        {
            Assert.Equal(TimeSpan.FromSeconds(1), time);
            Pauses++;
            _clock.Advance(time);
            Paused?.Invoke();
        }
    }

    private sealed class FakeProcess(FakeSystem system) : IUpdateProcess
    {
        public string? ProgramPath { get; set; }
        public DateTime StartTime { get; set; }
        public bool Exited { get; set; }
        public int Stops { get; private set; }
        public Action? Stopped { get; set; }

        public bool WaitForExit(TimeSpan time)
        {
            if (time > TimeSpan.Zero) system.Calls.Add("wait for parent " + time.TotalSeconds);
            return Exited;
        }

        public void Stop()
        {
            system.Calls.Add("stop");
            Stops++;
            Stopped?.Invoke();
        }

        public void Dispose() => system.OpenObjects--;
    }

    private sealed class FakeSignal(FakeSystem system) : IUpdateSignal
    {
        public bool Wait(TimeSpan time) => system.SignalWait(time);
        public void Dispose() => system.OpenObjects--;
    }

    private sealed class Releaser(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose()
        {
            _release?.Invoke();
            _release = null;
        }
    }
}
