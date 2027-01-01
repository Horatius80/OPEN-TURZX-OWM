// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Shell.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// INS1 real adapters, isolated: temp directory and HKCU\Software\OpenTurzxTest\unit-<guid> only.
public sealed class InstallerAdaptersTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "OpenTurzxIns-" + Guid.NewGuid().ToString("N"));
    private readonly string _regRoot = @"Software\OpenTurzxTest\unit-" + Guid.NewGuid().ToString("N");

    public InstallerAdaptersTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        try { Registry.CurrentUser.DeleteSubKeyTree(_regRoot, false); } catch (Exception) { }
    }

    private sealed class FakeProbe : IInstanceProbe
    {
        public int RunningFor;
        public int Calls;
        public bool IsRunning() { Calls++; return Calls <= RunningFor; }
    }

    private sealed class FakeClock : IInstallClock
    {
        public TimeSpan Total;
        public int Count;
        public void Sleep(TimeSpan d) { Total += d; Count++; }
    }

    // ---- InstanceWait (S08 3.4: poll up to 5 s) ----
    [Fact]
    public void Wait_ReturnsImmediately_WhenGone()
    {
        var clock = new FakeClock();
        Assert.True(InstanceWait.WaitForExit(new FakeProbe { RunningFor = 0 }, clock));
        Assert.Equal(0, clock.Count);
    }

    [Fact]
    public void Wait_PollsUntilGone()
    {
        var clock = new FakeClock();
        var probe = new FakeProbe { RunningFor = 3 };
        Assert.True(InstanceWait.WaitForExit(probe, clock));
        Assert.Equal(3, clock.Count);
        Assert.True(clock.Total < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Wait_GivesUpAfterFiveSeconds()
    {
        var clock = new FakeClock();
        Assert.False(InstanceWait.WaitForExit(new FakeProbe { RunningFor = int.MaxValue }, clock));
        Assert.Equal(TimeSpan.FromSeconds(5), clock.Total);
    }

    // ---- Environment resolver ----
    private static Func<string, string?> Env(params (string, string)[] kv)
    {
        var d = kv.ToDictionary(x => x.Item1, x => x.Item2);
        return k => d.TryGetValue(k, out var v) ? v : null;
    }

    private static InstallerEnvironment Resolve(Func<string, string?> env) =>
        InstallerEnvironmentResolver.Resolve(env, @"X:\Pkg", @"C:\U\Local", @"C:\U\Roaming", @"C:\U\Roaming\SM\Programs");

    [Fact]
    public void Resolver_Defaults()
    {
        var e = Resolve(Env());
        Assert.False(e.TestMode);
        Assert.Equal(@"C:\U\Local\Programs\OpenTURZX", e.Paths.InstallDir);
        Assert.Equal(@"C:\U\Roaming\OpenTURZX", e.Paths.SettingsDir);
        Assert.Equal(@"C:\U\Roaming\SM\Programs", e.Paths.StartMenuDir);
        Assert.Equal(@"X:\Pkg", e.Paths.SourceDir);
        Assert.Equal("OpenTURZX.exe", e.Paths.ExeName);
        Assert.Equal("OpenTURZX.lnk", e.Paths.ShortcutName);
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenTURZX", e.Paths.UninstallKeyName);
        Assert.Equal(@"Software\Microsoft\Windows\CurrentVersion\Run", e.RunKeyPath);
        Assert.Equal("OpenTURZX", e.Paths.RunValueName);
    }

    [Fact]
    public void Resolver_OverridesIgnored_WithoutSuffix()
    {
        var e = Resolve(Env((InstallerEnvironmentResolver.InstallRootVar, @"D:\T"),
            (InstallerEnvironmentResolver.RegistryRootVar, @"Software\OpenTurzxTest\x")));
        Assert.False(e.TestMode);
        Assert.Equal(@"C:\U\Local\Programs\OpenTURZX", e.Paths.InstallDir);
        Assert.StartsWith(@"Software\Microsoft\", e.Paths.UninstallKeyName);
    }

    [Fact]
    public void Resolver_OverridesHonoured_WithSuffix()
    {
        var e = Resolve(Env((InstallerEnvironmentResolver.SuffixVar, "s1"),
            (InstallerEnvironmentResolver.InstallRootVar, @"D:\T"),
            (InstallerEnvironmentResolver.RegistryRootVar, @"Software\OpenTurzxTest\x")));
        Assert.True(e.TestMode);
        Assert.Equal(@"D:\T\Programs\OpenTURZX", e.Paths.InstallDir);
        Assert.Equal(@"D:\T\Settings", e.Paths.SettingsDir);
        Assert.Equal(@"D:\T\StartMenu", e.Paths.StartMenuDir);
        Assert.Equal(@"Software\OpenTurzxTest\x\Uninstall\OpenTURZX", e.Paths.UninstallKeyName);
        Assert.Equal(@"Software\OpenTurzxTest\x\Run", e.RunKeyPath);
    }

    [Theory]
    [InlineData(@"Software\Microsoft\Windows", @"D:\T")]
    [InlineData(@"Software\OpenTurzxTest\..\Microsoft", @"D:\T")]
    [InlineData(@"Software\OpenTurzxTest\", @"D:\T")]
    [InlineData(@"Software\OpenTurzxTest\x", @"relative\path")]
    [InlineData(@"Software\OpenTurzxTest\x", @"D:\")]
    public void Resolver_Throws_OnUnsafeOverrides(string reg, string root)
    {
        Assert.ThrowsAny<Exception>(() => Resolve(Env((InstallerEnvironmentResolver.SuffixVar, "s1"),
            (InstallerEnvironmentResolver.InstallRootVar, root),
            (InstallerEnvironmentResolver.RegistryRootVar, reg))));
    }

    [Fact]
    public void Resolver_Throws_WhenSuffixSetButOverrideMissing()
    {
        Assert.ThrowsAny<Exception>(() => Resolve(Env((InstallerEnvironmentResolver.SuffixVar, "s1"))));
        Assert.ThrowsAny<Exception>(() => Resolve(Env((InstallerEnvironmentResolver.SuffixVar, "s1"),
            (InstallerEnvironmentResolver.InstallRootVar, @"D:\T"))));
    }

    // ---- DeferredDelete ----
    [Fact]
    public void DeferredDelete_BuildsHiddenPingRmdir()
    {
        var a = DeferredDelete.BuildCmdArguments(@"C:\U\Local\Programs\OpenTURZX");
        Assert.Equal("/d /s /c \"ping -n 3 127.0.0.1 >nul & rmdir /s /q \"C:\\U\\Local\\Programs\\OpenTURZX\"\"", a);
    }

    [Theory]
    [InlineData(@"C:\a&b")]
    [InlineData("C:\\a\"b")]
    [InlineData(@"C:\%TEMP%")]
    [InlineData(@"C:\a^b")]
    [InlineData(@"C:\")]
    [InlineData(@"relative")]
    [InlineData("")]
    public void DeferredDelete_Refuses_UnsafeDirectories(string dir) =>
        Assert.Null(DeferredDelete.BuildCmdArguments(dir));

    // ---- WindowsInstallFileSystem ----
    [Fact]
    public void FileSystem_CopyListLengthDelete()
    {
        var fs = new WindowsInstallFileSystem();
        var src = Path.Combine(_dir, "a", "f.bin");
        fs.CreateDirectory(Path.GetDirectoryName(src)!);
        File.WriteAllBytes(src, new byte[] { 1, 2, 3 });
        var dst = Path.Combine(_dir, "b", "sub", "f.bin");
        fs.CreateDirectory(Path.GetDirectoryName(dst)!);
        fs.CopyFile(src, dst);
        Assert.True(fs.FileExists(dst));
        Assert.Equal(3, fs.FileLength(dst));
        Assert.Contains(dst, fs.ListFiles(Path.Combine(_dir, "b")));
        fs.DeleteFile(dst);
        fs.DeleteDirectory(Path.Combine(_dir, "b"));
        Assert.False(fs.DirectoryExists(Path.Combine(_dir, "b")));
        Assert.Empty(fs.DeferredDirectories);
    }

    [Fact]
    public void FileSystem_CopyOverwrites()
    {
        var fs = new WindowsInstallFileSystem();
        var a = Path.Combine(_dir, "a.txt");
        var b = Path.Combine(_dir, "b.txt");
        File.WriteAllText(a, "new");
        File.WriteAllText(b, "old-longer");
        fs.CopyFile(a, b);
        Assert.Equal("new", File.ReadAllText(b));
    }

    [Fact]
    public void FileSystem_LockedFile_IsDeferred_NotThrown()
    {
        var fs = new WindowsInstallFileSystem();
        var root = Path.Combine(_dir, "inst");
        Directory.CreateDirectory(root);
        var locked = Path.Combine(root, "locked.dll");
        File.WriteAllText(locked, "x");
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            fs.DeleteFile(locked);
            fs.DeleteDirectory(root);
        }
        Assert.Contains(root, fs.DeferredDirectories, StringComparer.OrdinalIgnoreCase);
        Assert.True(File.Exists(locked));
    }

    private static void MakeJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint));
    }

    [Fact]
    public void FileSystem_Junction_IsNotEntered_AndTargetSurvivesRemoval()
    {
        var fs = new WindowsInstallFileSystem();
        var root = Path.Combine(_dir, "install");
        var target = Path.Combine(_dir, "target");
        var normal = Path.Combine(root, "normal.txt");
        var secret = Path.Combine(target, "secret.txt");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(target);
        File.WriteAllText(normal, "data");
        File.WriteAllText(secret, "data");
        MakeJunction(Path.Combine(root, "link"), target);

        var files = fs.ListFiles(root);
        Assert.Equal(new[] { normal }, files);
        foreach (var f in files) fs.DeleteFile(f);
        fs.DeleteDirectory(root);

        Assert.True(File.Exists(secret));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void FileSystem_ListFiles_KeepsNestedHiddenAndSystemFiles()
    {
        var fs = new WindowsInstallFileSystem();
        var root = Path.Combine(_dir, "plain");
        var hiddenDir = Path.Combine(root, "a", "hidden");
        Directory.CreateDirectory(hiddenDir);
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        File.SetAttributes(hiddenDir, FileAttributes.Directory | FileAttributes.Hidden);
        var top = Path.Combine(root, "top.txt");
        var deep = Path.Combine(hiddenDir, "deep.txt");
        var sys = Path.Combine(root, "a", "sys.txt");
        foreach (var f in new[] { top, deep, sys }) File.WriteAllText(f, "data");
        File.SetAttributes(deep, FileAttributes.Hidden);
        File.SetAttributes(sys, FileAttributes.System | FileAttributes.Hidden);

        Assert.Equal(new[] { sys, deep, top }.OrderBy(f => f), fs.ListFiles(root).OrderBy(f => f));
    }

    [Fact]
    public void FileSystem_ListFiles_RootJunction_IsStillListed()
    {
        var fs = new WindowsInstallFileSystem();
        var target = Path.Combine(_dir, "real");
        var root = Path.Combine(_dir, "rootlink");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "a.txt"), "data");
        MakeJunction(root, target);

        Assert.Equal(new[] { Path.Combine(root, "a.txt") }, fs.ListFiles(root));
    }

    // ---- HkcuUninstallRegistry ----
    [Fact]
    public void Registry_WriteReadDelete_RoundTrips()
    {
        var reg = new HkcuUninstallRegistry(_regRoot + @"\Run");
        var key = _regRoot + @"\Uninstall\OpenTURZX";
        Assert.Null(reg.ReadUninstallEntry(key));
        reg.WriteUninstallEntry(key, new Dictionary<string, object> { ["DisplayName"] = "OpenTURZX", ["NoModify"] = 1, ["EstimatedSize"] = 42 });
        var r = reg.ReadUninstallEntry(key)!;
        Assert.Equal("OpenTURZX", (string)r["DisplayName"]);
        Assert.Equal(1, (int)r["NoModify"]);
        Assert.Equal(42, (int)r["EstimatedSize"]);
        using (var k = Registry.CurrentUser.OpenSubKey(key)!)
            Assert.Equal(RegistryValueKind.DWord, k.GetValueKind("NoModify"));
        Assert.True(reg.DeleteUninstallEntry(key));
        Assert.Null(reg.ReadUninstallEntry(key));
        Assert.False(reg.DeleteUninstallEntry(key));
    }

    [Fact]
    public void Registry_RunValue_ReadAndDelete()
    {
        var runPath = _regRoot + @"\Run";
        using (var k = Registry.CurrentUser.CreateSubKey(runPath)) k.SetValue("OpenTURZX", "\"C:\\x\\OpenTURZX.exe\"");
        var reg = new HkcuUninstallRegistry(runPath);
        Assert.Equal("\"C:\\x\\OpenTURZX.exe\"", reg.GetRunValue("OpenTURZX"));
        Assert.True(reg.DeleteRunValue("OpenTURZX"));
        Assert.Null(reg.GetRunValue("OpenTURZX"));
        Assert.False(reg.DeleteRunValue("OpenTURZX"));
    }

    [Fact]
    public void Registry_RunValue_MissingKey_IsNull()
    {
        var reg = new HkcuUninstallRegistry(_regRoot + @"\NoSuchRun");
        Assert.Null(reg.GetRunValue("OpenTURZX"));
        Assert.False(reg.DeleteRunValue("OpenTURZX"));
    }

    // ---- ShellLinkCreator (IShellLinkW + IPersistFile) ----
    [Fact]
    public void Shortcut_CreateReadDelete()
    {
        var sc = new ShellLinkCreator();
        var lnk = Path.Combine(_dir, "OpenTURZX.lnk");
        var exe = Path.Combine(_dir, "OpenTURZX.exe");
        File.WriteAllText(exe, "x");
        Assert.False(sc.Exists(lnk));
        sc.Create(lnk, exe, "--autostart", _dir);
        Assert.True(sc.Exists(lnk));
        var info = sc.Read(lnk)!;
        Assert.Equal(exe, info.TargetPath, ignoreCase: true);
        Assert.Equal("--autostart", info.Arguments);
        Assert.Equal(_dir, info.WorkingDirectory, ignoreCase: true);
        sc.Create(lnk, exe, "", _dir); // idempotent overwrite
        Assert.Equal("", sc.Read(lnk)!.Arguments);
        sc.Delete(lnk);
        Assert.False(sc.Exists(lnk));
        Assert.Null(sc.Read(lnk));
        sc.Delete(lnk); // no throw when missing
    }

    // ---- MutexInstanceProbe ----
    [Fact]
    public void MutexProbe_ReflectsOwnership()
    {
        var name = @"Local\OpenTurzxTest.Probe." + Guid.NewGuid().ToString("N");
        var probe = new MutexInstanceProbe(name);
        Assert.False(probe.IsRunning());
        using (new System.Threading.Mutex(false, name))
            Assert.True(probe.IsRunning());
        Assert.False(probe.IsRunning());
    }

    // ---- Installer integration with the probe ----
    [Fact]
    public void Installer_UsesProbeInsteadOfFixedSleep()
    {
        var gate = new Gate();
        var clock = new FakeClock();
        var probe = new FakeProbe { RunningFor = 4 };
        var fs = new WindowsInstallFileSystem();
        var p = new InstallerPaths(Path.Combine(_dir, "src"), Path.Combine(_dir, "dst"), Path.Combine(_dir, "set"),
            Path.Combine(_dir, "sm"), "OpenTURZX.exe", "OpenTURZX.lnk", _regRoot + @"\Uninstall\OpenTURZX", "OpenTURZX");
        Directory.CreateDirectory(p.SourceDir);
        File.WriteAllText(Path.Combine(p.SourceDir, "OpenTURZX.exe"), "x");
        var sut = new Installer(p, fs, new HkcuUninstallRegistry(_regRoot + @"\Run"), new ShellLinkCreator(),
            new NoSched(), new NoFolders(), gate, new NoPrompt(), clock, probe);
        Assert.Equal(0, sut.Install(quiet: true));
        Assert.Equal(4, clock.Count);
        Assert.True(clock.Total < TimeSpan.FromSeconds(5));
    }

    private sealed class Gate : IInstanceGate
    {
        public bool TryAcquire() => true;
        public SendResult Send(string command) => new(0, "OK");
        public void RunServer(Func<string, string> handler) { }
        public void Release() { }
    }

    private sealed class NoSched : ITaskSchedulerService
    {
        public void Create(string xml) { }
        public void Delete() { }
        public string? QueryXml() => null;
    }

    private sealed class NoFolders : ITaskFolderCleaner { public void DeleteFolder(string folderPath) { } }

    private sealed class NoPrompt : IUserPrompt { public bool Confirm(string question) => false; }
}
