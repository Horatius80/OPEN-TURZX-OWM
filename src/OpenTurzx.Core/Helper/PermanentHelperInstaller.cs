// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Security.Cryptography;

namespace OpenTurzx.Core.Helper;

// S34 Design 2 and 6, Nemesis answers 2 and 4: install/remove verbs and state probe for the permanent
// (Program Files + elevated scheduled task) helper. All OS access goes through the seams below. Never throws.
// Security review: canonical target only, built-in file allowlist, atomic per-file update, strict probe.

public enum PermanentHelperResultCode { Ok, AclRejected, TaskFailed, CopyFailed, RemoveFailed, TargetRefused }

public sealed record PermanentHelperResult(PermanentHelperResultCode Code, string Message = "");

public sealed record PermanentHelperProbe(bool IsPermanent, string Reason = "");

public sealed record PermanentTaskInfo(string RunLevel, int Triggers, string ActionPath, string Arguments, string PrincipalSid);

public interface IPermanentHelperFileSystem
{
    bool FileExists(string path);
    bool DirExists(string path);
    // File names (not paths) directly inside dir.
    IReadOnlyList<string> ListFiles(string dir);
    // Reads the whole file while holding it with no write share (FileShare.Read).
    byte[] OpenSourceExclusive(string path);
    byte[] ReadDestinationForHash(string path);
    void Write(string path, byte[] data);
    void DeleteDir(string path);
    // True when path is a junction/symlink. Missing path: false.
    bool IsReparsePoint(string path);
    // Atomic replace: dest becomes the content of tmp in one step and tmp is gone afterwards. The default is a
    // non-atomic fallback for simple seams; the Windows adapter overrides it with File.Move(overwrite).
    void Move(string tmp, string dest)
    {
        Write(dest, ReadDestinationForHash(tmp));
        DeleteFile(tmp);
    }
    // Best effort, never throws; a missing file is fine.
    void DeleteFile(string path) { }
}

public interface IPermanentHelperTasks
{
    void Register(string name, string runLevel, int triggers, string actionPath, string args, string principalSid);
    // Missing task: must not throw.
    void Delete(string name);
    PermanentTaskInfo? Get(string name);
    // Must throw on enumeration failure (never return a silently empty list): Remove fails closed on it.
    IReadOnlyList<string> ListNames(string namePrefix);
}

public interface IPermanentHelperAcl
{
    // True when any ACE grants write/modify to a principal other than SYSTEM/Administrators/TrustedInstaller.
    bool IsUserWritable(string dir);
}

public interface IPermanentHelperIdentity
{
    string UserSid();
}

public sealed class PermanentHelperInstaller
{
    public const string TaskFolder = @"\OpenTURZX";
    public const string TaskPrefix = TaskFolder + @"\Helper-";
    public const string HelperExeName = "OpenTURZX.Helper.exe";

    // Built-in allowlist: the helper ships as ONE framework-dependent single-file exe (all managed and native
    // dependencies are bundled inside). Anything else in the source folder is ignored.
    private static readonly HashSet<string> Allowlist = new(StringComparer.OrdinalIgnoreCase)
    {
        HelperExeName,
    };

    private readonly IPermanentHelperFileSystem _fs;
    private readonly IPermanentHelperTasks _tasks;
    private readonly IPermanentHelperAcl _acl;
    private readonly IPermanentHelperIdentity _id;
    private readonly string _canonicalTarget;

    public PermanentHelperInstaller(IPermanentHelperFileSystem fs, IPermanentHelperTasks tasks,
        IPermanentHelperAcl acl, IPermanentHelperIdentity identity)
        : this(fs, tasks, acl, identity,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "OpenTURZX", "Helper"))
    {
    }

    public PermanentHelperInstaller(IPermanentHelperFileSystem fs, IPermanentHelperTasks tasks,
        IPermanentHelperAcl acl, IPermanentHelperIdentity identity, string canonicalTarget)
    {
        _fs = fs;
        _tasks = tasks;
        _acl = acl;
        _id = identity;
        _canonicalTarget = canonicalTarget;
    }

    private static string Join(string dir, string name) => dir.TrimEnd('\\') + "\\" + name;

    private static string Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

    // Null when targetDir is exactly the canonical Program Files target (no dot segments) and neither it nor its
    // parent is a reparse point; otherwise the refusal reason.
    private string? CheckTarget(string targetDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(targetDir)) return "empty target";
            var canon = Path.GetFullPath(_canonicalTarget).TrimEnd('\\');
            var full = Path.GetFullPath(targetDir).TrimEnd('\\');
            if (!string.Equals(targetDir.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(full, canon, StringComparison.OrdinalIgnoreCase))
                return "target is not the canonical Program Files folder";
            var parent = Path.GetDirectoryName(canon);
            if (_fs.IsReparsePoint(canon) || (parent is not null && _fs.IsReparsePoint(parent)))
                return "target is a reparse point";
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public PermanentHelperResult Install(string sourceDir, string targetDir, string exeName)
    {
        var refused = CheckTarget(targetDir);
        if (refused is not null) return new(PermanentHelperResultCode.TargetRefused, refused);
        if (!string.Equals(exeName, HelperExeName, StringComparison.OrdinalIgnoreCase))
            return new(PermanentHelperResultCode.TargetRefused, "unexpected exe name");
        var createdDir = false;
        var registered = false;
        string? taskName = null;
        try
        {
            var files = _fs.ListFiles(sourceDir).Where(Allowlist.Contains).ToList();
            if (!files.Contains(exeName, StringComparer.OrdinalIgnoreCase))
                return new(PermanentHelperResultCode.CopyFailed, "helper exe missing in source");
            createdDir = !_fs.DirExists(targetDir);
            foreach (var name in files)
            {
                var src = _fs.OpenSourceExclusive(Join(sourceDir, name));
                var want = Hex(src);
                var dest = Join(targetDir, name);
                var tmp = dest + ".new";
                try
                {
                    _fs.Write(tmp, src);
                    if (Hex(_fs.ReadDestinationForHash(tmp)) != want)
                    {
                        _fs.DeleteFile(tmp);
                        return Rollback(createdDir, targetDir, taskName, registered, PermanentHelperResultCode.CopyFailed, "hash mismatch");
                    }
                    _fs.Move(tmp, dest);
                }
                catch
                {
                    _fs.DeleteFile(tmp);
                    throw;
                }
                if (Hex(_fs.ReadDestinationForHash(dest)) != want)
                    return Rollback(createdDir, targetDir, taskName, registered, PermanentHelperResultCode.CopyFailed, "hash mismatch");
            }
            if (_acl.IsUserWritable(targetDir))
                return Rollback(createdDir, targetDir, taskName, registered, PermanentHelperResultCode.AclRejected, "target is user-writable");

            var sid = _id.UserSid();
            taskName = TaskPrefix + sid;
            try
            {
                _tasks.Register(taskName, "Highest", 0, Join(targetDir, exeName), "$(Arg0)", sid);
                registered = true;
            }
            catch (Exception ex)
            {
                return Rollback(createdDir, targetDir, taskName, registered, PermanentHelperResultCode.TaskFailed, ex.Message);
            }
            return new(PermanentHelperResultCode.Ok);
        }
        catch (Exception ex)
        {
            return Rollback(createdDir, targetDir, taskName, registered, PermanentHelperResultCode.CopyFailed, ex.Message);
        }
    }

    private PermanentHelperResult Rollback(bool createdDir, string targetDir, string? taskName, bool registered,
        PermanentHelperResultCode code, string message)
    {
        if (registered && taskName is not null) { try { _tasks.Delete(taskName); } catch { } }
        if (createdDir) { try { _fs.DeleteDir(targetDir); } catch { } }
        return new(code, message);
    }

    public PermanentHelperResult Remove(string targetDir, string exeName)
    {
        var refused = CheckTarget(targetDir);
        if (refused is not null) return new(PermanentHelperResultCode.TargetRefused, refused);
        try
        {
            var own = TaskPrefix + _id.UserSid();
            if (_tasks.Get(own) is not null) _tasks.Delete(own);
            if (_tasks.ListNames(TaskPrefix).Count == 0 && _fs.DirExists(targetDir)) _fs.DeleteDir(targetDir);
            return new(PermanentHelperResultCode.Ok);
        }
        catch (Exception ex)
        {
            return new(PermanentHelperResultCode.RemoveFailed, ex.Message);
        }
    }

    // Exe-only convenience overload.
    public PermanentHelperProbe Probe(string targetDir, string exeName, string expectedSha256) =>
        ProbeCore(targetDir, exeName, new Dictionary<string, string> { [exeName] = expectedSha256 }, false);

    // Checked state = real state: canonical target, task RunLevel Highest, no triggers, args "$(Arg0)", action path
    // equals the target exe, every expected file present with matching SHA-256, no allowlisted file without an
    // expected hash, ACL clean.
    public PermanentHelperProbe Probe(string targetDir, string exeName, IReadOnlyDictionary<string, string> expectedSha256) =>
        ProbeCore(targetDir, exeName, expectedSha256, true);

    private PermanentHelperProbe ProbeCore(string targetDir, string exeName, IReadOnlyDictionary<string, string> expectedSha256, bool requireAll)
    {
        try
        {
            var refused = CheckTarget(targetDir);
            if (refused is not null) return new(false, refused);
            var info = _tasks.Get(TaskPrefix + _id.UserSid());
            if (info is null) return new(false, "no task");
            var exe = Join(targetDir, exeName);
            if (!string.Equals(info.ActionPath, exe, StringComparison.OrdinalIgnoreCase)) return new(false, "action mismatch");
            if (!string.Equals(info.RunLevel, "Highest", StringComparison.OrdinalIgnoreCase)) return new(false, "run level");
            if (info.Triggers != 0) return new(false, "triggers");
            if (info.Arguments != "$(Arg0)") return new(false, "args");
            if (!expectedSha256.Keys.Contains(exeName, StringComparer.OrdinalIgnoreCase)) return new(false, "no exe hash");
            if (requireAll)
                foreach (var present in _fs.ListFiles(targetDir).Where(Allowlist.Contains))
                    if (!expectedSha256.Keys.Contains(present, StringComparer.OrdinalIgnoreCase)) return new(false, "unexpected file " + present);
            foreach (var (name, hash) in expectedSha256)
            {
                if (!Allowlist.Contains(name)) return new(false, "not allowlisted " + name);
                var path = Join(targetDir, name);
                if (!_fs.FileExists(path)) return new(false, "no file " + name);
                if (!string.Equals(Hex(_fs.ReadDestinationForHash(path)), hash, StringComparison.OrdinalIgnoreCase))
                    return new(false, "hash mismatch " + name);
            }
            if (_acl.IsUserWritable(targetDir)) return new(false, "acl");
            return new(true);
        }
        catch (Exception ex)
        {
            return new(false, ex.Message);
        }
    }
}
