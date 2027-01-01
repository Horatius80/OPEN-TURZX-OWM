// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace OpenTurzx.Core.Shell;

public enum UpdateSwapResult { Ok, NotEnoughSpace, Blocked, Failed, RollbackFailed }

// Replaces program files with the files of an unpacked package and can bring every old file back.
public sealed class UpdateSwap
{
    private const string NewSuffix = ".update-new";
    private const string OldSuffix = ".update-old";
    private const int MoveTries = 5;
    private static readonly TimeSpan MovePause = TimeSpan.FromMilliseconds(200);

    private readonly string _source;
    private readonly string _target;
    private readonly Action<string> _step;
    private readonly Func<string, long> _freeBytes;
    private readonly List<PackageFile> _files = new();
    private readonly List<string> _createdFolders = new();
    private bool _applied;
    private bool _canCommit;
    private bool _committed;

    public UpdateSwap(string source, string target, Action<string>? step = null, Func<string, long>? freeBytes = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        _source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        _target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        string sourcePrefix = _source.TrimEnd('\\') + "\\";
        string targetPrefix = _target.TrimEnd('\\') + "\\";
        if (sourcePrefix.StartsWith(targetPrefix, StringComparison.OrdinalIgnoreCase)
            || targetPrefix.StartsWith(sourcePrefix, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The package folder and the program folder must be separate.", nameof(target));
        _step = step ?? (_ => { });
        _freeBytes = freeBytes ?? DefaultFreeBytes;
    }

    // Returns Ok with the new files in place and the old ones kept beside them. Any other result leaves
    // the old files in place, except RollbackFailed: then the folder can hold a mix of both.
    public UpdateSwapResult Apply()
    {
        if (_applied) throw new InvalidOperationException("The update was already applied.");
        _applied = true;

        UpdateSwapResult result;
        try
        {
            result = Swap();
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Trace.TraceWarning("Update files could not be replaced: " + ex.GetType().Name);
            result = UpdateSwapResult.Failed;
        }
        catch
        {
            Undo();
            throw;
        }

        if (result == UpdateSwapResult.Ok)
        {
            _canCommit = true;
            return result;
        }
        return Undo() ? result : UpdateSwapResult.RollbackFailed;
    }

    // Returns false when a file could not be restored. Calling it again retries what is left.
    public bool Rollback()
    {
        if (_committed) throw new InvalidOperationException("The old files were already deleted.");
        _canCommit = false;
        return Undo();
    }

    // Deletes the old files. A file that is still in use stays until the next update.
    public void Commit()
    {
        if (!_canCommit) throw new InvalidOperationException("There is no applied update to keep.");
        _committed = true;
        foreach (PackageFile file in _files)
            TryDelete(file.Old);
    }

    private UpdateSwapResult Swap()
    {
        long size = 0;
        foreach (string path in Directory.EnumerateFiles(_source, "*", SearchOption.AllDirectories))
        {
            if (path.EndsWith(NewSuffix, StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(OldSuffix, StringComparison.OrdinalIgnoreCase))
                return UpdateSwapResult.Failed;
            string name = Path.GetRelativePath(_source, path);
            _files.Add(new PackageFile(name, path, Path.Combine(_target, name)));
            size += new FileInfo(path).Length;
        }
        if (_files.Count == 0) return UpdateSwapResult.Failed;
        if (size > _freeBytes(_target)) return UpdateSwapResult.NotEnoughSpace;

        foreach (PackageFile file in _files)
        {
            if (!PrepareFolders(file.Name) || !WriteNew(file)) return UpdateSwapResult.Blocked;
        }

        // Without a target file the left-over can be the only copy of the old file, so it is kept.
        foreach (PackageFile file in _files.Where(f => File.Exists(f.Target) && File.Exists(f.Old)))
        {
            _step("Delete " + file.Name + OldSuffix);
            Delete(file.Old);
        }

        foreach (PackageFile file in _files)
        {
            if (File.Exists(file.Target))
            {
                _step("Rename " + file.Name);
                Move(file.Target, file.Old);
                file.OldMoved = true;
            }
            _step("Place " + file.Name);
            Move(file.New, file.Target);
            file.Placed = true;
        }
        return UpdateSwapResult.Ok;
    }

    // Returns false when a folder on the way to the file leads somewhere else.
    private bool PrepareFolders(string name)
    {
        for (int i = name.IndexOf('\\'); i >= 0; i = name.IndexOf('\\', i + 1))
        {
            string folder = Path.Combine(_target, name[..i]);
            if (IsReparsePoint(folder)) return false;
            if (Directory.Exists(folder)) continue;
            _step("Create folder " + name[..i]);
            Directory.CreateDirectory(folder);
            _createdFolders.Add(folder);
        }
        return true;
    }

    // The content is copied, because a moved file would keep the access rights of the package folder.
    private bool WriteNew(PackageFile file)
    {
        bool exists = File.Exists(file.New);
        if (exists) _step("Delete " + file.Name + NewSuffix);
        if (IsReparsePoint(file.New)) return false;
        if (exists) Delete(file.New);

        using var output = new FileStream(file.New, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.NewCreated = true;
        _step("Write " + file.Name);
        using var input = new FileStream(file.Source, FileMode.Open, FileAccess.Read, FileShare.Read);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
        return true;
    }

    private bool Undo()
    {
        foreach (PackageFile file in Enumerable.Reverse(_files))
        {
            try
            {
                if (file.Placed)
                {
                    // A program in use can be renamed but not deleted.
                    Move(file.Target, file.New);
                    file.Placed = false;
                }
                if (file.OldMoved)
                {
                    Move(file.Old, file.Target);
                    file.OldMoved = false;
                }
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                Trace.TraceWarning("Old file could not be restored: " + file.Name + ": " + ex.GetType().Name);
            }
        }

        foreach (PackageFile file in _files.Where(f => f.NewCreated && !f.Placed))
        {
            if (TryDelete(file.New)) file.NewCreated = false;
        }
        for (int i = _createdFolders.Count - 1; i >= 0; i--)
        {
            try
            {
                Directory.Delete(_createdFolders[i], recursive: false);
                _createdFolders.RemoveAt(i);
            }
            catch (Exception ex) when (IsFileError(ex))
            {
                Trace.TraceWarning("Update folder was not removed: " + ex.GetType().Name);
            }
        }
        return !_files.Any(f => f.Placed || f.OldMoved);
    }

    // A virus scanner can hold a new file for a moment.
    private static void Move(string from, string to)
    {
        for (int i = 1; ; i++)
        {
            try
            {
                File.Move(from, to);
                return;
            }
            catch (Exception ex) when (i < MoveTries && IsFileError(ex))
            {
                Thread.Sleep(MovePause);
            }
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) Delete(path);
            return true;
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            Trace.TraceWarning("Update file could not be deleted: " + ex.GetType().Name);
            return false;
        }
    }

    private static void Delete(string path)
    {
        // Windows refuses to delete a read-only file.
        FileAttributes attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    // The free space of a network folder is unknown here; a full disk is then found while writing.
    private static long DefaultFreeBytes(string folder) =>
        folder.StartsWith(@"\\", StringComparison.Ordinal) ? long.MaxValue : new DriveInfo(folder).AvailableFreeSpace;

    private static bool IsFileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

    // Each flag is set only after its action succeeded, so a rollback never guesses from the disk.
    private sealed class PackageFile(string name, string source, string target)
    {
        public string Name { get; } = name;
        public string Source { get; } = source;
        public string Target { get; } = target;
        public string New { get; } = target + NewSuffix;
        public string Old { get; } = target + OldSuffix;
        public bool NewCreated { get; set; }
        public bool OldMoved { get; set; }
        public bool Placed { get; set; }
    }
}
