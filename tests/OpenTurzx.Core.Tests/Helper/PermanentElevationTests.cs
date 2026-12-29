// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenTurzx.Core.Helper;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S34 Design 2 and 6, Nemesis answers 2 and 4, USER checkbox: install/remove verbs and state probe.
// RED: every OS access goes through fakes below. Seam type OpenTurzx.Core.Helper.PermanentHelperInstaller
// does not exist yet, so each test fails at Seam() with "seam missing". No real task, file or ACL is touched.
public sealed class PermanentElevationTests
{
    private const string Source = @"C:\Users\test\AppData\Local\OpenTURZX\Helper";
    private const string Target = @"C:\Program Files\OpenTURZX\Helper";
    private const string Exe = "OpenTURZX.Helper.exe";
    private const string Dll = "OpenTURZX.Helper.Lib.dll";
    private const string UserSid = "S-1-5-21-111-222-333-1001";
    private const string OtherSid = "S-1-5-21-111-222-333-1002";
    private const string TaskName = @"\OpenTURZX\Helper-" + UserSid;
    private const string OtherTaskName = @"\OpenTURZX\Helper-" + OtherSid;
    private const string TargetExe = Target + @"\" + Exe;
    private const string TargetDll = Target + @"\" + Dll;
    private static readonly byte[] ExeBytes = Encoding.UTF8.GetBytes("helper-exe-v1");
    private static readonly byte[] DllBytes = Encoding.UTF8.GetBytes("helper-dll-v1");

    private static Type Seam(string name)
    {
        var t = typeof(HelperServer).Assembly.GetType("OpenTurzx.Core.Helper." + name);
        Assert.True(t is not null, "seam missing: OpenTurzx.Core.Helper." + name);
        return t!;
    }

    private static object NewInstaller(Type t, FakeFs fs, FakeTasks tasks, FakeAcl acl, FakeIdentity id) =>
        Activator.CreateInstance(t, fs, tasks, acl, id)!;

    private static (FakeFs fs, FakeTasks tasks, FakeAcl acl, FakeIdentity id) Seed()
    {
        var fs = new FakeFs();
        fs.AddSource(Source, Exe, ExeBytes);
        fs.AddSource(Source, Dll, DllBytes);
        return (fs, new FakeTasks(), new FakeAcl(), new FakeIdentity());
    }

    private static string Sha256Hex(byte[] data) =>
        System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));

    [Fact]
    public void Install_CopiesHelperFiles_FromSourceToTarget()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.True(fs.FileExists(TargetExe));
        Assert.False(fs.FileExists(TargetDll)); // S34: allowlist = exe only, legacy dll in source is not copied
        Assert.Equal(ExeBytes, fs.Files[TargetExe]);
    }

    [Fact]
    public void Install_OpensSourceExclusive_AndHashesDestinationAgainstSourceHandle()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.Contains(Source + @"\" + Exe, fs.ExclusiveSourceOpens);
        Assert.Contains(TargetExe, fs.DestinationHashReads);
        Assert.Equal(fs.ExclusiveSourceOpens.OrderBy(x => x), fs.NoWriteShareOpens.OrderBy(x => x));
    }

    [Fact]
    public void Install_UserWritableTargetAcl_IsRejected_AndRollsBack()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        acl.UserWritableAce = true;
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("AclRejected", (string)r.Code.ToString());
        Assert.False(fs.DirExists(Target));
        Assert.False(fs.FileExists(TargetExe));
        Assert.Empty(tasks.Tasks);
    }

    [Fact]
    public void Install_RegistersTask_HighestRunLevel_NoTriggers_ActionTarget_ArgPlaceholder()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.True(tasks.Tasks.ContainsKey(TaskName));
        var d = tasks.Tasks[TaskName];
        Assert.Equal("Highest", d.RunLevel);
        Assert.Equal(0, d.Triggers);
        Assert.Equal(TargetExe, d.ActionPath);
        Assert.Equal("$(Arg0)", d.Arguments);
        Assert.Equal(UserSid, d.PrincipalSid);
    }

    [Fact]
    public void Install_TaskRegistrationFails_ReturnsTaskFailed_AndRollsBack()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        tasks.FailRegister = true;
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("TaskFailed", (string)r.Code.ToString());
        Assert.False(fs.DirExists(Target));
        Assert.Empty(tasks.Tasks);
    }

    [Fact]
    public void Install_CopyFails_ReturnsCopyFailed_RollsBack_AndNeverThrows()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        fs.FailNextWrite = true;
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("CopyFailed", (string)r.Code.ToString());
        Assert.False(fs.DirExists(Target));
        Assert.Empty(tasks.Tasks);
    }

    [Fact]
    public void Install_Twice_IsIdempotent()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r1 = inst.Install(Source, Target, Exe);
        dynamic r2 = inst.Install(Source, Target, Exe);

        Assert.Equal("Ok", (string)r1.Code.ToString());
        Assert.Equal("Ok", (string)r2.Code.ToString());
        Assert.Single(tasks.Tasks.Keys.Where(k => k.StartsWith(@"\OpenTURZX\Helper-", StringComparison.OrdinalIgnoreCase)).ToList());
        Assert.True(fs.FileExists(TargetExe));
    }

    [Fact]
    public void Remove_DeletesOwnUserTask_OnlyOwn()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);
        tasks.Register(OtherTaskName, "Highest", 0, TargetExe, "$(Arg0)", OtherSid);

        dynamic r = inst.Remove(Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.False(tasks.Tasks.ContainsKey(TaskName));
        Assert.True(tasks.Tasks.ContainsKey(OtherTaskName));
    }

    [Fact]
    public void Remove_KeepsSharedFolder_WhileAnotherUserTaskRemains()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);
        tasks.Register(OtherTaskName, "Highest", 0, TargetExe, "$(Arg0)", OtherSid);

        dynamic r = inst.Remove(Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.True(fs.DirExists(Target));
        Assert.True(fs.FileExists(TargetExe));
    }

    [Fact]
    public void Remove_DeletesSharedFolder_WhenNoHelperTaskRemains()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);

        dynamic r = inst.Remove(Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.False(fs.DirExists(Target));
        Assert.False(fs.FileExists(TargetExe));
        Assert.False(fs.FileExists(TargetDll));
    }

    [Fact]
    public void Remove_Twice_IsIdempotent()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);

        dynamic r1 = inst.Remove(Target, Exe);
        dynamic r2 = inst.Remove(Target, Exe);

        Assert.Equal("Ok", (string)r1.Code.ToString());
        Assert.Equal("Ok", (string)r2.Code.ToString());
        Assert.Empty(tasks.Tasks);
    }

    [Fact]
    public void Remove_TaskDeleteFails_ReturnsRemoveFailed_AndNeverThrows()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);
        tasks.FailDelete = true;

        dynamic r = inst.Remove(Target, Exe);

        Assert.Equal("RemoveFailed", (string)r.Code.ToString());
        Assert.True(tasks.Tasks.ContainsKey(TaskName));
    }

    [Theory]
    [InlineData("none", true)]
    [InlineData("no-task", false)]
    [InlineData("action-mismatch", false)]
    [InlineData("no-file", false)]
    [InlineData("hash-mismatch", false)]
    public void StateProbe_IsPermanent_RequiresTaskActionFileAndHash(string breakMode, bool expected)
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);

        switch (breakMode)
        {
            case "no-task":
                tasks.Tasks.Remove(TaskName);
                break;
            case "action-mismatch":
                tasks.Register(TaskName, "Highest", 0, Source + @"\" + Exe, "$(Arg0)", UserSid);
                break;
            case "no-file":
                fs.Files.Remove(TargetExe);
                break;
            case "hash-mismatch":
                fs.Files[TargetExe] = Encoding.UTF8.GetBytes("tampered");
                break;
        }

        dynamic probe = inst.Probe(Target, Exe, Sha256Hex(ExeBytes));

        Assert.Equal(expected, (bool)probe.IsPermanent);
    }

    // ---- S34 installer security review (CEO-accepted findings). RED pins. ----

    [Fact]
    public void Remove_TaskListFails_ReturnsRemoveFailed_AndKeepsSharedFolder()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);
        tasks.FailList = true;

        dynamic r = inst.Remove(Target, Exe);

        Assert.Equal("RemoveFailed", (string)r.Code.ToString());
        Assert.True(fs.DirExists(Target));
        Assert.True(fs.FileExists(TargetExe));
        Assert.False(fs.FileExists(TargetDll));
    }

    [Fact]
    public void Install_PlantedExtraDllInSource_IsNotCopied()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        fs.AddSource(Source, "evil.dll", Encoding.UTF8.GetBytes("planted-payload"));
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("Ok", (string)r.Code.ToString());
        Assert.True(fs.FileExists(TargetExe));
        Assert.False(fs.FileExists(TargetDll));
        Assert.False(fs.FileExists(Target + @"\evil.dll"));
    }

    [Theory]
    [InlineData(@"C:\Program Files\OpenTURZX\Helper\..\Evil")]
    [InlineData(@"C:\Users\test\AppData\Local\OpenTURZX\Helper2")]
    [InlineData(@"C:\Program Files\OpenTURZX\Helper2")]
    public void Install_NonCanonicalTargetDir_IsRefused_WritesNothing(string targetDir)
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, targetDir, Exe);

        Assert.Equal("TargetRefused", (string)r.Code.ToString());
        Assert.DoesNotContain(fs.Files.Keys, k => k.StartsWith(targetDir, StringComparison.OrdinalIgnoreCase));
        Assert.Empty(tasks.Tasks);
    }

    [Fact]
    public void Install_JunctionLikeTarget_IsRefused_WritesNothing()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        fs.ReparsePoints.Add(Target);
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("TargetRefused", (string)r.Code.ToString());
        Assert.False(fs.FileExists(TargetExe));
        Assert.Empty(tasks.Tasks);
    }

    [Theory]
    [InlineData(@"C:\Program Files\OpenTURZX\Helper\..\..\..\Windows")]
    [InlineData(@"C:\Windows")]
    public void Remove_NonCanonicalTargetDir_IsRefused_DeletesNothing(string targetDir)
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        fs.Dirs.Add(@"C:\Windows");
        fs.Files[@"C:\Windows\system.ini"] = Encoding.UTF8.GetBytes("keep-me");
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Remove(targetDir, Exe);

        Assert.Equal("TargetRefused", (string)r.Code.ToString());
        Assert.True(fs.DirExists(@"C:\Windows"));
        Assert.True(fs.FileExists(@"C:\Windows\system.ini"));
    }

    [Fact]
    public void Install_OverExistingExe_WriteFailsMidUpdate_PreviousExeIntact()
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        var oldBytes = Encoding.UTF8.GetBytes("helper-exe-v0-previous");
        fs.Dirs.Add(Target);
        fs.Files[TargetExe] = oldBytes;
        fs.PartialWriteThenFail = true;
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);

        dynamic r = inst.Install(Source, Target, Exe);

        Assert.Equal("CopyFailed", (string)r.Code.ToString());
        Assert.True(fs.FileExists(TargetExe));
        Assert.Equal(oldBytes, fs.Files[TargetExe]);
    }

    [Theory]
    [InlineData("run-level-user")]
    [InlineData("triggers")]
    [InlineData("args")]
    public void StateProbe_RejectsTaskDrift_RunLevelTriggersArgs(string drift)
    {
        var t = Seam("PermanentHelperInstaller");
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);

        switch (drift)
        {
            case "run-level-user":
                tasks.Register(TaskName, "LeastPrivilege", 0, TargetExe, "$(Arg0)", UserSid);
                break;
            case "triggers":
                tasks.Register(TaskName, "Highest", 1, TargetExe, "$(Arg0)", UserSid);
                break;
            case "args":
                tasks.Register(TaskName, "Highest", 0, TargetExe, "--evil", UserSid);
                break;
        }

        dynamic probe = inst.Probe(Target, Exe, Sha256Hex(ExeBytes));

        Assert.False((bool)probe.IsPermanent);
    }

    [Fact]
    public void StateProbe_ExpectedHashesExeOnly_ExeTamper_NotPermanent()
    {
        var t = Seam("PermanentHelperInstaller");
        RequireProbeWithExpectedHashMap(t);
        var (fs, tasks, acl, id) = Seed();
        dynamic inst = NewInstaller(t, fs, tasks, acl, id);
        inst.Install(Source, Target, Exe);
        var expected = new Dictionary<string, string>
        {
            [Exe] = Sha256Hex(ExeBytes),
        };

        dynamic clean = inst.Probe(Target, Exe, expected);
        Assert.True((bool)clean.IsPermanent);

        fs.Files[TargetExe] = Encoding.UTF8.GetBytes("tampered-exe");
        dynamic tampered = inst.Probe(Target, Exe, expected);

        Assert.False((bool)tampered.IsPermanent);
    }

    // Reflection seam check: Probe must accept the full expected-hash map (exe + every allowlisted file).
    private static void RequireProbeWithExpectedHashMap(Type t)
    {
        var ok = t.GetMethods().Any(m =>
        {
            if (m.Name != "Probe") return false;
            var ps = m.GetParameters();
            return ps.Length == 3 && ps[2].ParameterType.IsGenericType
                && ps[2].ParameterType.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>);
        });
        Assert.True(ok, "seam missing: PermanentHelperInstaller.Probe(string, string, IReadOnlyDictionary<string,string>)");
    }

    // ---- fakes: no OS access. Shapes mirror the seams the product must accept at GREEN. ----

    private sealed class FakeFs : IPermanentHelperFileSystem
    {
        public readonly Dictionary<string, byte[]> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> ExclusiveSourceOpens = new();
        public readonly List<string> NoWriteShareOpens = new();
        public readonly List<string> DestinationHashReads = new();
        public bool FailNextWrite;
        public bool PartialWriteThenFail;
        public readonly HashSet<string> ReparsePoints = new(StringComparer.OrdinalIgnoreCase);

        public bool IsReparsePoint(string path) => ReparsePoints.Contains(path);

        public void AddSource(string dir, string name, byte[] data)
        {
            Dirs.Add(dir);
            Files[dir + @"\" + name] = data;
        }

        public IReadOnlyList<string> ListFiles(string dir) =>
            Files.Keys.Where(k => k.StartsWith(dir + @"\", StringComparison.OrdinalIgnoreCase)).Select(k => k.Substring(dir.Length + 1)).ToList();

        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirExists(string path) => Dirs.Contains(path);

        public byte[] OpenSourceExclusive(string path)
        {
            ExclusiveSourceOpens.Add(path);
            NoWriteShareOpens.Add(path);
            return Files[path];
        }

        public byte[] ReadDestinationForHash(string path)
        {
            DestinationHashReads.Add(path);
            return Files[path];
        }

        public void Write(string path, byte[] data)
        {
            // Models a non-atomic overwrite that dies halfway: the destination is left truncated.
            if (PartialWriteThenFail)
            {
                Dirs.Add(path.Substring(0, path.LastIndexOf('\\')));
                Files[path] = data.Take(data.Length / 2).ToArray();
                throw new System.IO.IOException("fake partial write");
            }
            if (FailNextWrite)
            {
                FailNextWrite = false;
                throw new System.IO.IOException("fake write failure");
            }
            Dirs.Add(path.Substring(0, path.LastIndexOf('\\')));
            Files[path] = data;
        }

        public void DeleteDir(string path)
        {
            Dirs.Remove(path);
            foreach (var k in Files.Keys.Where(k => k.StartsWith(path + @"\", StringComparison.OrdinalIgnoreCase)).ToList())
                Files.Remove(k);
        }
    }

    private sealed class FakeAcl : IPermanentHelperAcl
    {
        public bool UserWritableAce;
        public bool IsUserWritable(string dir) => UserWritableAce;
    }

    private sealed class FakeIdentity : IPermanentHelperIdentity
    {
        // Stands in for the token seam: SID comes from the helper's own token, not from an argument.
        public string UserSid() => PermanentElevationTests.UserSid;
    }

    private sealed record FakeTaskDef(string RunLevel, int Triggers, string ActionPath, string Arguments, string PrincipalSid);

    private sealed class FakeTasks : IPermanentHelperTasks
    {
        public readonly Dictionary<string, FakeTaskDef> Tasks = new(StringComparer.OrdinalIgnoreCase);
        public bool FailRegister;
        public bool FailDelete;
        public bool FailList;

        public void Register(string name, string runLevel, int triggers, string actionPath, string args, string principalSid)
        {
            if (FailRegister) throw new InvalidOperationException("fake register failure");
            Tasks[name] = new FakeTaskDef(runLevel, triggers, actionPath, args, principalSid);
        }

        public PermanentTaskInfo? Get(string name) =>
            Tasks.TryGetValue(name, out var d) ? new PermanentTaskInfo(d.RunLevel, d.Triggers, d.ActionPath, d.Arguments, d.PrincipalSid) : null;

        public IReadOnlyList<string> ListNames(string namePrefix)
        {
            if (FailList) throw new InvalidOperationException("fake list failure");
            return Tasks.Keys.Where(k => k.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        public void Delete(string name)
        {
            if (FailDelete) throw new InvalidOperationException("fake delete failure");
            Tasks.Remove(name);
        }
    }
}
