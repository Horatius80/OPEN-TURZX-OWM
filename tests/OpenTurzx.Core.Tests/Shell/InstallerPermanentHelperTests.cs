// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S34 item 6 + Nemesis 4 (INS1 --uninstall removes the permanent helper). Fakes only; no UAC, Task Scheduler or
// Program Files. RED: seam OpenTurzx.Core.Shell.IPermanentHelperElevation and the extended Installer ctor do not
// exist yet; each test fails at a named existence assert.
// Seam contract for the implementer (all in OpenTurzx.Core.Shell, Core assembly):
//   interface IPermanentHelperElevation { bool RunElevatedRemove(); void Inform(string message); }
//     RunElevatedRemove: ONE UAC; runs PermanentHelperInstaller.Remove elevated; false = declined/failed.
//   Installer ctor (15 params) = existing 10 + (IPermanentHelperTasks, IPermanentHelperFileSystem,
//     IPermanentHelperIdentity, IPermanentHelperElevation, string helperDir). Uninstall() calls it before
//     removing the install dir; exit code stays 0 when UAC is declined (message lists leftovers instead).
public sealed class InstallerPermanentHelperTests
{
    private const string Sid = "S-1-5-21-111-222-333-1001";
    private const string OtherSid = "S-1-5-21-111-222-333-1002";
    private const string HelperDir = @"C:\Program Files\OpenTURZX\Helper";
    private const string Root = @"C:\FakeUser";
    private static readonly string InstallDir = Root + @"\AppData\Local\Programs\OpenTURZX";

    public class ElevProxy : DispatchProxy
    {
        public int RemoveCalls;
        public bool Succeed = true;
        public Func<bool>? Action;
        public readonly List<string> Messages = new();
        protected override object? Invoke(MethodInfo? m, object?[]? args)
        {
            if (m!.Name == "RunElevatedRemove") { RemoveCalls++; var ok = Succeed; if (ok) Action?.Invoke(); return ok; }
            if (m.Name == "Inform") Messages.Add((string)args![0]!);
            return null;
        }
    }

    private static Type Seam(string name)
    {
        var t = typeof(Installer).Assembly.GetType("OpenTurzx.Core.Shell." + name);
        Assert.True(t is not null, "seam missing: OpenTurzx.Core.Shell." + name);
        return t!;
    }

    private sealed class Tasks : IPermanentHelperTasks
    {
        public readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase);
        public void Register(string name, string runLevel, int triggers, string actionPath, string args, string principalSid) => Names.Add(name);
        public void Delete(string name) => Names.Remove(name);
        public PermanentTaskInfo? Get(string name) => Names.Contains(name) ? new("Highest", 0, HelperDir + @"\OpenTURZX.Helper.exe", "$(Arg0)", Sid) : null;
        public IReadOnlyList<string> ListNames(string prefix) => Names.Where(n => n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private sealed class PhFs : IPermanentHelperFileSystem
    {
        public bool HelperPresent;
        public bool FileExists(string p) => HelperPresent;
        public bool DirExists(string p) => HelperPresent && p == HelperDir;
        public IReadOnlyList<string> ListFiles(string d) => HelperPresent ? new[] { "OpenTURZX.Helper.exe" } : Array.Empty<string>();
        public byte[] OpenSourceExclusive(string p) => Array.Empty<byte>();
        public byte[] ReadDestinationForHash(string p) => Array.Empty<byte>();
        public void Write(string p, byte[] d) { }
        public void DeleteDir(string p) { if (p == HelperDir) HelperPresent = false; }
        public bool IsReparsePoint(string p) => false;
    }

    private sealed class Acl : IPermanentHelperAcl { public bool IsUserWritable(string d) => false; }
    private sealed class Ident : IPermanentHelperIdentity { public string UserSid() => Sid; }

    private sealed class InstFs : IInstallFileSystem
    {
        public IReadOnlyList<string> ListFiles(string r) => Array.Empty<string>();
        public bool FileExists(string p) => false;
        public bool DirectoryExists(string p) => false;
        public long FileLength(string p) => 0;
        public void CopyFile(string s, string d) { }
        public void CreateDirectory(string p) { }
        public void DeleteFile(string p) { }
        public void DeleteDirectory(string p) { }
    }

    private sealed class Reg : IUninstallRegistry
    {
        public void WriteUninstallEntry(string k, IReadOnlyDictionary<string, object> v) { }
        public IReadOnlyDictionary<string, object>? ReadUninstallEntry(string k) => null;
        public bool DeleteUninstallEntry(string k) => true;
        public string? GetRunValue(string n) => null;
        public bool DeleteRunValue(string n) => true;
    }

    private sealed class Links : IShortcutCreator
    {
        public void Create(string a, string b, string c, string d) { }
        public ShortcutInfo? Read(string p) => null;
        public bool Exists(string p) => false;
        public void Delete(string p) { }
    }

    private sealed class Sched : ITaskSchedulerService
    {
        public void Create(string xml) { }
        public void Delete() { }
        public string? QueryXml() => null;
    }

    private sealed class Folders : ITaskFolderCleaner { public void DeleteFolder(string f) { } }

    private sealed class Gate : IInstanceGate
    {
        public bool TryAcquire() => true;
        public SendResult Send(string c) => new(3, string.Empty);
        public void RunServer(Func<string, string> h) { }
        public void Release() { }
    }

    private sealed class Prompt : IUserPrompt { public bool Confirm(string q) => false; }
    private sealed class Clock : IInstallClock { public void Sleep(TimeSpan d) { } }
    private sealed class Probe : IInstanceProbe { public bool IsRunning() => false; }

    private sealed class Rig
    {
        public readonly Tasks T = new();
        public readonly PhFs Fs = new();
        public readonly ElevProxy Elev;
        public readonly int Code;

        public Rig(bool own, bool other, bool uacOk)
        {
            var iface = Seam("IPermanentHelperElevation");
            var create = typeof(DispatchProxy).GetMethods()
                .Single(m => m.Name == "Create" && m.GetGenericArguments().Length == 2)
                .MakeGenericMethod(iface, typeof(ElevProxy));
            Elev = (ElevProxy)create.Invoke(null, null)!;
            Elev.Succeed = uacOk;
            if (own) T.Names.Add(@"\OpenTURZX\Helper-" + Sid);
            if (other) T.Names.Add(@"\OpenTURZX\Helper-" + OtherSid);
            Fs.HelperPresent = own || other;
            // The elevated verb is the real PermanentHelperInstaller.Remove over the same fakes.
            Elev.Action = () => new PermanentHelperInstaller(Fs, T, new Acl(), new Ident(), HelperDir)
                .Remove(HelperDir, "OpenTURZX.Helper.exe").Code == PermanentHelperResultCode.Ok;

            var ctor = typeof(Installer).GetConstructors().SingleOrDefault(c => c.GetParameters().Length == 15);
            Assert.True(ctor is not null, "seam missing: Installer ctor with 15 params (10 existing + tasks, fs, identity, elevation, helperDir)");
            var paths = new InstallerPaths(@"X:\Pkg", InstallDir, Root + @"\AppData\Roaming\OpenTURZX",
                Root + @"\StartMenu", "OpenTURZX.exe", "OpenTURZX.lnk", @"Software\Uninstall\OpenTURZX", "OpenTURZX");
            var sut = (Installer)ctor!.Invoke(new object?[]
            {
                paths, new InstFs(), new Reg(), new Links(), new Sched(), new Folders(), new Gate(), new Prompt(),
                new Clock(), new Probe(), T, Fs, new Ident(), Elev, HelperDir,
            });
            Code = sut.Uninstall(quiet: true, SettingsChoice.Keep);
        }
    }

    [Fact]
    public void Uninstall_OwnTaskPresent_OneElevatedRemove_TaskAndFolderGone()
    {
        var r = new Rig(own: true, other: false, uacOk: true);

        Assert.Equal(1, r.Elev.RemoveCalls);
        Assert.Empty(r.T.Names);
        Assert.False(r.Fs.HelperPresent);
        Assert.Equal(0, r.Code);
    }

    [Fact]
    public void Uninstall_OtherUsersTaskRemains_OwnTaskRemoved_SharedFolderKept()
    {
        var r = new Rig(own: true, other: true, uacOk: true);

        Assert.Equal(1, r.Elev.RemoveCalls);
        Assert.Equal(new[] { @"\OpenTURZX\Helper-" + OtherSid }, r.T.Names.ToArray());
        Assert.True(r.Fs.HelperPresent);
    }

    [Fact]
    public void Uninstall_NothingInstalled_NoElevationRequested()
    {
        var r = new Rig(own: false, other: false, uacOk: true);

        Assert.Equal(0, r.Elev.RemoveCalls);
        Assert.Empty(r.Elev.Messages);
        Assert.Equal(0, r.Code);
    }

    [Fact]
    public void Uninstall_UacDeclined_MessageListsLeftoversAndManualRemoval()
    {
        var r = new Rig(own: true, other: false, uacOk: false);

        Assert.Equal(1, r.Elev.RemoveCalls);
        Assert.Single(r.Elev.Messages);
        var msg = r.Elev.Messages[0];
        Assert.Contains(@"\OpenTURZX\Helper-" + Sid, msg);
        Assert.Contains(HelperDir, msg);
        Assert.Contains("schtasks /delete", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rmdir", msg, StringComparison.OrdinalIgnoreCase);
        Assert.Single(r.T.Names);
    }
}
