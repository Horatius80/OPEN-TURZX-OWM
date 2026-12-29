// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T6 fix round 1 RED (S34 item 6): the uninstall UAC must relaunch the app's own exe with "--remove-permanent"
// (no cmd.exe one-liner) through an injected IElevatedLauncher; the elevated verb calls PermanentHelperInstaller.Remove.
// Seams are looked up at runtime so the file compiles before the product change; missing seam = named assertion failure.
// Expected seams (implementer):
//   LaunchArgs.RemovePermanent (bool, parsed from "--remove-permanent")
//   public static int InstallerCommand.RunRemovePermanent(PermanentHelperInstaller installer, string helperDir)
//   PermanentHelperUacRemoval ctor (IPermanentHelperTasks tasks, IPermanentHelperFileSystem fs, IPermanentHelperIdentity id,
//       string dir, bool testMode, bool quiet, IElevatedLauncher launcher, string appExePath)  (strings matched by param name)
public sealed class PermanentHelperRemoveVerbRedTests
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Dir = @"C:\Fake\ProgramFiles\OpenTURZX\Helper";
    private const string AppExe = @"C:\Fake\App\OpenTURZX.exe";
    private const string Own = PermanentHelperInstaller.TaskPrefix + Sid;
    private const string Other = PermanentHelperInstaller.TaskPrefix + "S-1-5-21-9-9-9-1002";

    private sealed class Id : IPermanentHelperIdentity { public string UserSid() => Sid; }
    private sealed class Acl : IPermanentHelperAcl { public bool IsUserWritable(string dir) => false; }

    private sealed class Tasks : IPermanentHelperTasks
    {
        public HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
        public bool ThrowOnList, ThrowOnDelete;
        // Optional hook run when the launched process "exits" (simulates what the elevated verb did).
        public void Register(string name, string runLevel, int triggers, string actionPath, string args, string principalSid) => Names.Add(name);
        public void Delete(string name) { if (ThrowOnDelete) throw new InvalidOperationException("delete boom"); Names.Remove(name); }
        public PermanentTaskInfo? Get(string name) => Names.Contains(name) ? new PermanentTaskInfo("HIGHEST", 1, "x", "y", Sid) : null;
        public IReadOnlyList<string> ListNames(string prefix)
        {
            if (ThrowOnList) throw new InvalidOperationException("enumeration boom");
            return Names.Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    private sealed class Fs : IPermanentHelperFileSystem
    {
        public bool DirPresent = true;
        public bool FileExists(string path) => false;
        public bool DirExists(string path) => DirPresent;
        public IReadOnlyList<string> ListFiles(string dir) => Array.Empty<string>();
        public byte[] OpenSourceExclusive(string path) => Array.Empty<byte>();
        public byte[] ReadDestinationForHash(string path) => Array.Empty<byte>();
        public void Write(string path, byte[] data) { }
        public void DeleteDir(string path) => DirPresent = false;
        public bool IsReparsePoint(string path) => false;
    }

    private sealed class Proc : IElevatedProcess, IElevatedProcessExit
    {
        public Action? OnExit;
        public int ProcessId => 1;
        public void Kill() { }
        public bool WaitForExit(TimeSpan timeout) { OnExit?.Invoke(); return true; }
    }

    private sealed class Launcher : IElevatedLauncher
    {
        public List<ElevatedLaunchRequest> Requests = new();
        public Proc? Process = new();
        public ElevatedLaunchResult Launch(ElevatedLaunchRequest request)
        {
            Requests.Add(request);
            return new ElevatedLaunchResult(Process, Process is null ? 1223 : 0);
        }
    }

    private static T Seam<T>(T? value, string what) where T : class
    {
        Assert.True(value is not null, "missing seam: " + what);
        return value!;
    }

    private static PermanentHelperUacRemoval MakeRemoval(Tasks t, Fs fs, Launcher l)
    {
        var ctor = typeof(PermanentHelperUacRemoval).GetConstructors()
            .FirstOrDefault(c => c.GetParameters().Any(p => p.ParameterType == typeof(IElevatedLauncher)));
        Seam(ctor, "PermanentHelperUacRemoval ctor taking IElevatedLauncher");
        var args = ctor!.GetParameters().Select(p =>
        {
            if (p.ParameterType == typeof(IPermanentHelperTasks)) return (object)t;
            if (p.ParameterType == typeof(IPermanentHelperFileSystem)) return fs;
            if (p.ParameterType == typeof(IPermanentHelperIdentity)) return new Id();
            if (p.ParameterType == typeof(IElevatedLauncher)) return l;
            if (p.ParameterType == typeof(bool)) return false; // testMode=false, quiet=false (Inform is not called)
            if (p.ParameterType == typeof(string)) return p.Name == "appExePath" ? AppExe : Dir;
            throw new Xunit.Sdk.XunitException("unexpected ctor param " + p.Name);
        }).ToArray();
        Assert.Contains(ctor.GetParameters(), p => p.ParameterType == typeof(IPermanentHelperFileSystem));
        Assert.Contains(ctor.GetParameters(), p => p.Name == "appExePath");
        return (PermanentHelperUacRemoval)ctor.Invoke(args);
    }

    private static PermanentHelperInstaller MakeInstaller(Tasks t, Fs fs) => new(fs, t, new Acl(), new Id(), Dir);

    private static int RunVerb(PermanentHelperInstaller inst)
    {
        var m = typeof(InstallerCommand).GetMethod("RunRemovePermanent", BindingFlags.Public | BindingFlags.Static,
            new[] { typeof(PermanentHelperInstaller), typeof(string) });
        Seam(m, "InstallerCommand.RunRemovePermanent(PermanentHelperInstaller, string helperDir) : int");
        Assert.Equal(typeof(int), m!.ReturnType);
        return (int)m.Invoke(null, new object[] { inst, Dir })!;
    }

    [Fact]
    public void LaunchArgs_ParsesRemovePermanentVerb()
    {
        var la = LaunchArgs.Parse(new[] { "--remove-permanent" });
        var p = typeof(LaunchArgs).GetProperty("RemovePermanent");
        Seam(p, "LaunchArgs.RemovePermanent");
        Assert.True((bool)p!.GetValue(la)!);
        Assert.False(la.HasError);
        Assert.Empty(la.Unknown);
    }

    [Fact]
    public void RemoveVerb_Success_CallsRemove_ExitZero()
    {
        var t = new Tasks(); t.Names.Add(Own); var fs = new Fs();
        Assert.Equal(0, RunVerb(MakeInstaller(t, fs)));
        Assert.DoesNotContain(Own, t.Names);
        Assert.False(fs.DirPresent);
    }

    [Fact]
    public void RemoveVerb_RemoveThrows_ExitNonZero()
    {
        var t = new Tasks { ThrowOnDelete = true }; t.Names.Add(Own); var fs = new Fs();
        Assert.NotEqual(0, RunVerb(MakeInstaller(t, fs)));
        Assert.Contains(Own, t.Names);
    }

    [Fact]
    public void Uac_LaunchesOwnExe_WithRemovePermanent_NoCmd()
    {
        var t = new Tasks(); t.Names.Add(Own); var fs = new Fs(); var l = new Launcher();
        l.Process!.OnExit = () => { t.Names.Remove(Own); fs.DirPresent = false; };
        MakeRemoval(t, fs, l).RunElevatedRemove();
        var req = Assert.Single(l.Requests);
        Assert.Equal(AppExe, req.FilePath);
        Assert.Equal("--remove-permanent", req.Arguments);
        Assert.DoesNotContain("cmd.exe", req.FilePath + " " + req.Arguments, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Uac_OwnTaskGone_DirGone_ReturnsTrue()
    {
        var t = new Tasks(); t.Names.Add(Own); var fs = new Fs(); var l = new Launcher();
        l.Process!.OnExit = () => { t.Names.Remove(Own); fs.DirPresent = false; };
        Assert.True(MakeRemoval(t, fs, l).RunElevatedRemove());
    }

    [Fact]
    public void Uac_OwnTaskGone_FolderKept_OtherTaskRemains_ReturnsTrue()
    {
        var t = new Tasks(); t.Names.Add(Own); t.Names.Add(Other); var fs = new Fs(); var l = new Launcher();
        l.Process!.OnExit = () => t.Names.Remove(Own);
        Assert.True(MakeRemoval(t, fs, l).RunElevatedRemove());
    }

    [Fact]
    public void Uac_OwnTaskGone_FolderStillPresent_NoOtherTask_ReturnsFalse()
    {
        var t = new Tasks(); t.Names.Add(Own); var fs = new Fs(); var l = new Launcher();
        l.Process!.OnExit = () => t.Names.Remove(Own);
        Assert.False(MakeRemoval(t, fs, l).RunElevatedRemove());
    }

    [Fact]
    public void Uac_OwnTaskStillThere_ReturnsFalse()
    {
        var t = new Tasks(); t.Names.Add(Own); var fs = new Fs(); var l = new Launcher();
        Assert.False(MakeRemoval(t, fs, l).RunElevatedRemove());
    }

    [Fact]
    public void Uac_Declined_NullProcess_ReturnsFalse()
    {
        var t = new Tasks(); t.Names.Add(Own); var fs = new Fs(); var l = new Launcher { Process = null };
        Assert.False(MakeRemoval(t, fs, l).RunElevatedRemove());
        Assert.Single(l.Requests);
    }

    [Fact]
    public void Uac_EnumerationThrows_ReturnsFalse_FailClosed()
    {
        var t = new Tasks(); t.Names.Add(Other); var fs = new Fs(); var l = new Launcher();
        l.Process!.OnExit = () => { t.ThrowOnList = true; fs.DirPresent = true; };
        Assert.False(MakeRemoval(t, fs, l).RunElevatedRemove());
        Assert.Single(l.Requests);
    }
}
