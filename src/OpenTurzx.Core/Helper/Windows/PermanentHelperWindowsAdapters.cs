// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace OpenTurzx.Core.Helper.Windows;

// S34 real adapters (not exercised by tests: they change the system). Task Scheduler 2.0 via late-bound COM
// (Schedule.Service, no new NuGet, no interop assembly).

public sealed class WindowsPermanentFileSystem : IPermanentHelperFileSystem
{
    public bool FileExists(string path) => File.Exists(path);
    public bool DirExists(string path) => Directory.Exists(path);

    public IReadOnlyList<string> ListFiles(string dir) =>
        Directory.GetFiles(dir).Select(p => Path.GetFileName(p)).ToList();

    // FileShare.Read: nobody can open the source for write while we read it.
    public byte[] OpenSourceExclusive(string path) => ReadAll(path);

    public byte[] ReadDestinationForHash(string path) => ReadAll(path);

    private static byte[] ReadAll(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    public void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(data, 0, data.Length);
        fs.Flush(true);
    }

    public bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public void Move(string tmp, string dest) => File.Move(tmp, dest, true);

    public void DeleteFile(string path)
    {
        try { File.Delete(path); } catch { }
    }

    public void DeleteDir(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
}

public sealed class WindowsPermanentAcl : IPermanentHelperAcl
{
    private const FileSystemRights WriteMask = FileSystemRights.WriteData | FileSystemRights.AppendData |
        FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;

    // Fails closed: any error reading the ACL counts as user-writable.
    public bool IsUserWritable(string dir)
    {
        try
        {
            var sec = new DirectoryInfo(dir).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
            if (sec.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !IsTrusted(owner)) return true;
            foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                // CREATOR OWNER (S-1-3-0) is trusted only as an inherit-only template ACE, never as a live grant.
                if (r.IdentityReference is SecurityIdentifier co && co.Value == "S-1-3-0" &&
                    (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (r.AccessControlType != AccessControlType.Allow) continue;
                if ((r.FileSystemRights & WriteMask) == 0) continue;
                // InheritOnly ACEs do not apply to this folder itself.
                if ((r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (r.IdentityReference is not SecurityIdentifier sid || !IsTrusted(sid)) return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static bool IsTrusted(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) ||
        sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
        sid.Value.StartsWith("S-1-5-80-", StringComparison.Ordinal);   // NT SERVICE\* (TrustedInstaller)
}

public sealed class WindowsPermanentIdentity : IPermanentHelperIdentity
{
    public string UserSid() => WindowsIdentity.GetCurrent().User!.Value;
}

public sealed class WindowsPermanentTasks : IPermanentHelperTasks
{
    private const int CreateOrUpdate = 6;        // TASK_CREATE_OR_UPDATE
    private const int LogonInteractiveToken = 3; // TASK_LOGON_INTERACTIVE_TOKEN
    private const int RunLevelHighest = 1;       // TASK_RUNLEVEL_HIGHEST
    private const int ActionExec = 0;            // TASK_ACTION_EXEC

    private static dynamic Connect()
    {
        var t = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler COM unavailable");
        dynamic svc = Activator.CreateInstance(t)!;
        svc.Connect();
        return svc;
    }

    private static (string folder, string leaf) Split(string name)
    {
        var i = name.LastIndexOf('\\');
        return (i <= 0 ? "\\" : name.Substring(0, i), name.Substring(i + 1));
    }

    public void Register(string name, string runLevel, int triggers, string actionPath, string args, string principalSid)
    {
        if (triggers != 0 || runLevel != "Highest") throw new ArgumentException("only trigger-less Highest tasks are supported");
        var (folderPath, leaf) = Split(name);
        dynamic svc = Connect();
        dynamic folder;
        try { folder = svc.GetFolder(folderPath); }
        catch (COMException) { folder = svc.GetFolder("\\").CreateFolder(folderPath); }

        var user = new SecurityIdentifier(principalSid).Translate(typeof(NTAccount)).Value;
        dynamic def = svc.NewTask(0);
        def.RegistrationInfo.Description = "OpenTURZX on-demand elevated helper (S34)";
        def.Principal.UserId = user;
        def.Principal.LogonType = LogonInteractiveToken;
        def.Principal.RunLevel = RunLevelHighest;
        def.Settings.Enabled = true;
        def.Settings.DisallowStartIfOnBatteries = false;
        def.Settings.StopIfGoingOnBatteries = false;
        def.Settings.ExecutionTimeLimit = "PT0S";
        def.Settings.MultipleInstances = 2;      // TASK_INSTANCES_PARALLEL; each session has its own pipe
        // No triggers: the Triggers collection stays empty (on demand only).
        dynamic action = def.Actions.Create(ActionExec);
        action.Path = actionPath;
        action.Arguments = args;
        action.WorkingDirectory = Path.GetDirectoryName(actionPath);

        // Task SD: admins and SYSTEM full control, this user read + execute (run) only.
        var sddl = "D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;" + principalSid + ")";
        folder.RegisterTaskDefinition(leaf, def, CreateOrUpdate, null, null, LogonInteractiveToken, sddl);
    }

    public void Delete(string name)
    {
        var (folderPath, leaf) = Split(name);
        dynamic svc = Connect();
        dynamic folder;
        try { folder = svc.GetFolder(folderPath); }
        catch (COMException) { return; }
        try { folder.DeleteTask(leaf, 0); }
        catch (COMException ex) when ((uint)ex.HResult == 0x80070002) { }
        // Drop the empty \OpenTURZX folder (ignore failure).
        try
        {
            if (folder.GetTasks(1).Count == 0 && folder.GetFolders(0).Count == 0)
                svc.GetFolder("\\").DeleteFolder(folderPath, 0);
        }
        catch (COMException) { }
    }

    // PrincipalSid carries the principal UserId as stored by Task Scheduler (account name); the probe does not compare it.
    public PermanentTaskInfo? Get(string name)
    {
        var (folderPath, leaf) = Split(name);
        try
        {
            dynamic svc = Connect();
            dynamic def = svc.GetFolder(folderPath).GetTask(leaf).Definition;
            if (def.Actions.Count != 1) return null;
            dynamic a = def.Actions[1];
            int level = def.Principal.RunLevel;
            return new PermanentTaskInfo(level == RunLevelHighest ? "Highest" : "Limited", (int)def.Triggers.Count,
                (string)a.Path, (string)(a.Arguments ?? ""), (string)(def.Principal.UserId ?? ""));
        }
        catch (COMException)
        {
            return null;
        }
    }

    public IReadOnlyList<string> ListNames(string namePrefix)
    {
        var (folderPath, leafPrefix) = Split(namePrefix);
        var result = new List<string>();
        try
        {
            dynamic svc = Connect();
            dynamic folder;
            try { folder = svc.GetFolder(folderPath); }
            catch (COMException ex) when ((uint)ex.HResult == 0x80070002 || (uint)ex.HResult == 0x80070003)
            {
                return result; // folder genuinely absent: no tasks
            }
            foreach (dynamic t in folder.GetTasks(1)) // TASK_ENUM_HIDDEN
            {
                string n = t.Name;
                if (n.StartsWith(leafPrefix, StringComparison.OrdinalIgnoreCase)) result.Add(folderPath + "\\" + n);
            }
        }
        catch (COMException ex)
        {
            // Fail closed: Remove must not delete the shared folder on an unknown task list.
            throw new InvalidOperationException("task enumeration failed: 0x" + ex.HResult.ToString("X8"), ex);
        }
        return result;
    }
}
