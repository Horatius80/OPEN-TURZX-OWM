// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class ServiceFolderSecurityTests : IDisposable
{
    private static readonly SecurityIdentifier System_ = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier Me = WindowsIdentity.GetCurrent().User!;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-bootsvc-" + Guid.NewGuid().ToString("N"));
    private string Parent => Path.Combine(_dir, "OpenTURZX");
    private string Folder => Path.Combine(Parent, "BootService");

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    // Replaces the elevated owner step; keeps the unelevated test user able to work in the locked folder.
    private static void KeepTestAccess(DirectorySecurity security) =>
        security.AddAccessRule(new FileSystemAccessRule(Me, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));

    private static FileSystemAccessRule[] Rules(FileSystemSecurity security, bool inherited = true) =>
        security.GetAccessRules(true, inherited, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();

    private static void AssertProtectedRules(FileSystemSecurity security)
    {
        Assert.True(security.AreAccessRulesProtected);
        var rules = Rules(security);
        Assert.Equal(3, rules.Length);
        Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
        Assert.Equal(FileSystemRights.FullControl, rules.Single(r => r.IdentityReference.Equals(System_)).FileSystemRights);
        Assert.Equal(FileSystemRights.FullControl, rules.Single(r => r.IdentityReference.Equals(Admins)).FileSystemRights);
        Assert.Equal(FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize,
            rules.Single(r => r.IdentityReference.Equals(Users)).FileSystemRights);
    }

    private static void Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void BuiltAcls_AreProtected_OnlySystemAndAdminsWrite()
    {
        AssertProtectedRules(ServiceFolderSecurity.BuildProtectedAcl());

        var folder = ServiceFolderSecurity.BuildFolderAcl();
        AssertProtectedRules(folder);
        Assert.All(Rules(folder), r => Assert.Equal(InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, r.InheritanceFlags));
    }

    [Fact]
    public void Prepare_MissingFolder_CreatedWithProtectedAcl()
    {
        bool ownerStep = false;

        Assert.True(new ServiceFolderSecurity().Prepare(Folder, s => { ownerStep = true; KeepTestAccess(s); }));

        Assert.True(ownerStep);
        var acl = new DirectoryInfo(Folder).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        Assert.Equal(new[] { System_, Admins, Users, Me }.Select(s => s.Value).Distinct().Order(),
            Rules(acl).Select(r => r.IdentityReference.Value).Distinct().Order());
    }

    // The settings live in the parent, so other users must not write, rename or plant files there.
    [Fact]
    public void Prepare_ParentFolder_LockedToo_SettingsAclReset()
    {
        Directory.CreateDirectory(Parent);
        string settings = Path.Combine(Parent, "boot-display.json");
        File.WriteAllText(settings, "x");
        var planted = new FileInfo(settings).GetAccessControl();
        planted.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(settings).SetAccessControl(planted);

        Assert.True(new ServiceFolderSecurity().Prepare(Folder, KeepTestAccess));

        var acl = new DirectoryInfo(Parent).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        Assert.Equal(new[] { System_, Admins, Users, Me }.Select(s => s.Value).Distinct().Order(),
            Rules(acl).Select(r => r.IdentityReference.Value).Distinct().Order());
        Assert.Empty(Rules(new FileInfo(settings).GetAccessControl(), inherited: false));
        Assert.Equal("x", File.ReadAllText(settings));
    }

    [Fact]
    public void Prepare_RemovesBinaries_KeepsOtherFilesAndSettings_ResetsContentAcl()
    {
        string sub = Path.Combine(Folder, "sub");
        Directory.CreateDirectory(sub);
        string settings = Path.Combine(Parent, "boot-display.json");
        string keep = Path.Combine(sub, "keep.txt");
        string[] binaries = { Path.Combine(Folder, "evil.exe"), Path.Combine(Folder, "EVIL.DLL"), Path.Combine(sub, "deep.dll") };
        foreach (var f in binaries.Append(settings).Append(keep)) File.WriteAllText(f, "x");
        File.SetAttributes(binaries[0], FileAttributes.ReadOnly);
        var planted = new FileInfo(keep).GetAccessControl();
        planted.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(keep).SetAccessControl(planted);

        Assert.True(new ServiceFolderSecurity().Prepare(Folder, KeepTestAccess));

        Assert.All(binaries, f => Assert.False(File.Exists(f)));
        Assert.Equal("x", File.ReadAllText(settings));
        Assert.Equal("x", File.ReadAllText(keep));
        var acl = new FileInfo(keep).GetAccessControl();
        Assert.False(acl.AreAccessRulesProtected);
        Assert.Empty(Rules(acl, inherited: false));
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("parent")]
    [InlineData("content")]
    public void Prepare_ReparsePoint_Refused(string where)
    {
        string target = Path.Combine(_dir, "target");
        Directory.CreateDirectory(Path.Combine(target, "BootService"));
        string victim = Path.Combine(target, "victim.dll");
        string nested = Path.Combine(target, "BootService", "victim.dll");
        File.WriteAllText(victim, "x");
        File.WriteAllText(nested, "x");
        string link = where switch { "parent" => Parent, "folder" => Folder, _ => Path.Combine(Folder, "link") };
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        Junction(link, target);

        try
        {
            Assert.False(new ServiceFolderSecurity().Prepare(Folder, KeepTestAccess));
            Assert.True(File.Exists(victim));
            Assert.True(File.Exists(nested));
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public void Prepare_OwnerStepFails_ReturnsFalse() =>
        Assert.False(new ServiceFolderSecurity().Prepare(Folder, _ => throw new UnauthorizedAccessException()));
}
