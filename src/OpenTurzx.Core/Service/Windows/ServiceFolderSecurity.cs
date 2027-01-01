// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace OpenTurzx.Core.Service;

// Locks the standby service folder: LocalSystem runs what is in it, so only SYSTEM and Administrators may write.
public sealed class ServiceFolderSecurity
{
    public static FileSecurity BuildProtectedAcl()
    {
        var security = new FileSecurity();
        AddRules(security, InheritanceFlags.None);
        return security;
    }

    public static DirectorySecurity BuildFolderAcl()
    {
        var security = new DirectorySecurity();
        AddRules(security, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
        return security;
    }

    // setOwner replaces the owner step (it needs elevation). False = folder is not safe to use.
    public bool Prepare(string folder, Action<DirectorySecurity>? setOwner = null)
    {
        setOwner ??= s => s.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        try
        {
            var root = new DirectoryInfo(Path.GetFullPath(folder));
            var parent = root.Parent!;
            if (IsReparsePoint(parent) || IsReparsePoint(root))
                return false;

            // The parent holds the service settings; only the service and administrators write there.
            parent.Create();
            var parentSecurity = BuildFolderAcl();
            setOwner(parentSecurity);
            parent.SetAccessControl(parentSecurity);
            if (IsReparsePoint(parent) || IsReparsePoint(root))
                return false;
            var parentOwner = (SecurityIdentifier?)parentSecurity.GetOwner(typeof(SecurityIdentifier));
            foreach (var file in parent.GetFiles())
            {
                if (IsReparsePoint(file))
                    return false;
                var fileSecurity = file.GetAccessControl(AccessControlSections.Access);
                ResetToInherited(fileSecurity, parentOwner);
                file.SetAccessControl(fileSecurity);
            }

            root.Create();
            var security = BuildFolderAcl();
            setOwner(security);
            root.SetAccessControl(security);
            if (IsReparsePoint(root))
                return false;

            var owner = (SecurityIdentifier?)security.GetOwner(typeof(SecurityIdentifier));
            return CleanContent(root, owner);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(ex.Message);
            return false;
        }
    }

    // The folder is locked before its content is listed, so entries cannot be swapped by other users.
    private static bool CleanContent(DirectoryInfo folder, SecurityIdentifier? owner)
    {
        foreach (var entry in folder.GetFileSystemInfos())
        {
            if (IsReparsePoint(entry))
                return false;

            if (entry is DirectoryInfo dir)
            {
                var security = dir.GetAccessControl(AccessControlSections.Access);
                ResetToInherited(security, owner);
                dir.SetAccessControl(security);
                if (IsReparsePoint(dir) || !CleanContent(dir, owner))
                    return false;
            }
            else if (entry is FileInfo file)
            {
                if (file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                    || file.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase))
                {
                    file.Attributes = FileAttributes.Normal;
                    file.Delete();
                }
                else
                {
                    var security = file.GetAccessControl(AccessControlSections.Access);
                    ResetToInherited(security, owner);
                    file.SetAccessControl(security);
                }
            }
        }
        return true;
    }

    private static bool IsReparsePoint(FileSystemInfo info)
    {
        info.Refresh();
        return info.Exists && (info.Attributes & FileAttributes.ReparsePoint) != 0
            || info.LinkTarget is not null;
    }

    private static void ResetToInherited(FileSystemSecurity security, SecurityIdentifier? owner)
    {
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, false, typeof(SecurityIdentifier)))
            security.RemoveAccessRuleSpecific(rule);
        if (owner is not null)
            security.SetOwner(owner);
    }

    private static void AddRules(FileSystemSecurity security, InheritanceFlags inheritance)
    {
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        Add(WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
        Add(WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
        Add(WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);

        void Add(WellKnownSidType sid, FileSystemRights rights) =>
            security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), rights,
                inheritance, PropagationFlags.None, AccessControlType.Allow));
    }
}
