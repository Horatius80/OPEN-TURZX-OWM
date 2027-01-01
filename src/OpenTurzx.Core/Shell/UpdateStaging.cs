// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Service;

namespace OpenTurzx.Core.Shell;

public enum UpdateUnpackResult { Ok, BadPackage, TooLarge, MissingProgram, WrongVersion, Cancelled, Failed }

// Unpacks an update package in a random folder that only the system and administrators may write to.
public sealed class UpdateStaging
{
    public const int MaxEntries = 5000;
    public const long MaxUnpackedBytes = 2L * 1024 * 1024 * 1024;
    public static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(30);
    private const string ProgramName = "OpenTURZX.exe";
    private const string VersionPrefix = "OpenTURZX ";
    private const int BufferSize = 81920;
    private const int DeleteTries = 5;
    private static readonly TimeSpan DeletePause = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(5);

    private readonly string _root;
    private readonly Func<string, bool> _prepare;
    private readonly Func<ProcessStartInfo, TimeSpan, CancellationToken, Task<string?>> _run;
    private readonly long _maxBytes;

    public static string DefaultRoot => Path.Combine(BootDisplayConfigStore.DefaultDir(), "Update");

    public UpdateStaging(string? root = null, Func<string, bool>? prepare = null,
        Func<ProcessStartInfo, TimeSpan, CancellationToken, Task<string?>>? run = null, long maxBytes = MaxUnpackedBytes)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root ?? DefaultRoot));
        _prepare = prepare ?? (folder => new ServiceFolderSecurity().Prepare(folder));
        _run = run ?? RunAsync;
        _maxBytes = maxBytes;
    }

    // Returns null when the root cannot be made safe or the folder cannot be created. The update must stop then.
    public string? CreateFolder()
    {
        if (!_prepare(_root)) return null;
        try
        {
            foreach (string leftover in Directory.GetDirectories(_root)) Delete(leftover, tries: 1);
            string folder = Path.Combine(_root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            return folder;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Update folder could not be created: " + ex.GetType().Name);
            return null;
        }
    }

    // Waits up to one second for files that are still in use. A folder that cannot be removed is only logged.
    public void RemoveFolder(string folder) => Delete(CheckFolder(folder), DeleteTries);

    // The program files have their own subfolder, so the package next to it never becomes part of them.
    public static string ProgramFolder(string folder) => Path.Combine(folder, "files");

    // Expected failures are returned as a result. The folder stays on disk only when the result is Ok.
    public async Task<UpdateUnpackResult> UnpackAsync(string folder, string packagePath, string version,
        CancellationToken cancellationToken = default)
    {
        string target = CheckFolder(folder);
        ArgumentNullException.ThrowIfNull(packagePath);
        ArgumentNullException.ThrowIfNull(version);
        string package = Path.GetFullPath(packagePath);
        if (!IsDirectChild(target, package))
            throw new ArgumentException("The package must be directly in the update folder.", nameof(packagePath));

        // Callers are on the UI thread, so the file work and the cleanup run on another one.
        return await Task.Run(async () =>
        {
            bool keep = false;
            try
            {
                UpdateUnpackResult result = await UnpackAndCheckAsync(ProgramFolder(target), package, version, cancellationToken)
                    .ConfigureAwait(false);
                keep = result == UpdateUnpackResult.Ok;
                return result;
            }
            finally
            {
                if (!keep) Delete(target, DeleteTries);
            }
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // Returns the standard output, or null when the program does not start, fails or runs over the time limit.
    public static async Task<string?> RunAsync(ProcessStartInfo start, TimeSpan limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        cancellationToken.ThrowIfCancellationRequested();
        // For a file that is not a program, Windows may show a dialog and block the start, before any time limit runs.
        if (!IsX64Program(start.FileName)) return null;
        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return null;
        }

        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(limit);
        try
        {
            // A blocked pipe read may ignore the token, so the wait for it is cancelled separately.
            string output = await process.StandardOutput.ReadToEndAsync(wait.Token).WaitAsync(wait.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? output : null;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    // The file is closed again before the program is started.
    private static bool IsX64Program(string path)
    {
        try
        {
            using var reader = new PEReader(File.OpenRead(path));
            PEHeaders headers = reader.PEHeaders;
            return headers.PEHeader is not null && headers.CoffHeader.Machine == Machine.Amd64
                && headers.IsExe && !headers.IsDll;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private async Task<UpdateUnpackResult> UnpackAndCheckAsync(string target, string package, string version,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ParseVersion(version) is not { } expected) return UpdateUnpackResult.WrongVersion;
            UpdateUnpackResult unpacked = Unpack(target, package, cancellationToken);
            if (unpacked != UpdateUnpackResult.Ok) return unpacked;

            string program = Path.Combine(target, ProgramName);
            if (!File.Exists(program)) return UpdateUnpackResult.MissingProgram;
            string? output = await _run(VersionStart(program, target), VersionTimeout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return ReportedVersion(output) == expected ? UpdateUnpackResult.Ok : UpdateUnpackResult.WrongVersion;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return UpdateUnpackResult.Cancelled;
        }
        catch (InvalidDataException)
        {
            return UpdateUnpackResult.BadPackage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Update package could not be unpacked: " + ex.GetType().Name);
            return UpdateUnpackResult.Failed;
        }
    }

    // All names are checked before the first file is written.
    private UpdateUnpackResult Unpack(string target, string package, CancellationToken cancellationToken)
    {
        using var file = new FileStream(package, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxEntries) return UpdateUnpackResult.TooLarge;

        var folders = new List<string>();
        var files = new List<(ZipArchiveEntry Entry, string Path)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string name = entry.FullName.Replace('/', '\\');
            bool isFolder = name.EndsWith('\\');
            if (TargetPath(target, isFolder ? name[..^1] : name) is not { } path) return UpdateUnpackResult.BadPackage;
            if (isFolder) folders.Add(path);
            else if (seen.Add(path)) files.Add((entry, path));
            else return UpdateUnpackResult.BadPackage;
        }

        Directory.CreateDirectory(target);
        foreach (string folder in folders) Directory.CreateDirectory(folder);
        return WriteFiles(files, cancellationToken);
    }

    // Counts the bytes really written, because the sizes in the zip header may be wrong.
    private UpdateUnpackResult WriteFiles(List<(ZipArchiveEntry Entry, string Path)> files, CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        long total = 0;
        foreach (var (entry, path) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using Stream source = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long written = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (total + read > _maxBytes) return UpdateUnpackResult.TooLarge;
                output.Write(buffer, 0, read);
                total += read;
                written += read;
            }
            // A damaged file can end early without a read error.
            if (written != entry.Length) return UpdateUnpackResult.BadPackage;
        }
        return UpdateUnpackResult.Ok;
    }

    // Returns null for a name that is not a plain relative path below the target folder.
    private static string? TargetPath(string target, string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        foreach (string part in name.Split('\\'))
        {
            // Names ending in a dot include "." and "..". Windows drops a dot or space at the end of a name.
            if (part.Length == 0 || part[^1] is '.' or ' ' || part.IndexOfAny(invalid) >= 0) return null;
        }
        // Device names such as NUL resolve to a path outside the folder.
        string path = Path.GetFullPath(Path.Combine(target, name));
        return path.StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    private static ProcessStartInfo VersionStart(string program, string folder)
    {
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        };
        start.ArgumentList.Add("--version");
        // A missing runtime must not open an error dialog.
        start.Environment["DOTNET_DISABLE_GUI_ERRORS"] = "1";
        return start;
    }

    private static Version? ReportedVersion(string? output)
    {
        string text = output?.Trim() ?? "";
        return text.StartsWith(VersionPrefix, StringComparison.Ordinal) && Version.TryParse(text[VersionPrefix.Length..], out Version? v)
            ? Normalize(v)
            : null;
    }

    // A leading "v" and a "-" or "+" suffix are ignored.
    private static Version? ParseVersion(string text)
    {
        string t = text.Trim().TrimStart('v', 'V');
        int cut = t.IndexOfAny(new[] { '-', '+' });
        return Version.TryParse(cut >= 0 ? t[..cut] : t, out Version? v) ? Normalize(v) : null;
    }

    // Missing parts count as 0.
    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private string CheckFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return IsDirectChild(_root, path)
            ? path
            : throw new ArgumentException("The folder must be directly in the update root.", nameof(folder));
    }

    private static bool IsDirectChild(string parent, string path) =>
        string.Equals(Path.GetDirectoryName(path), parent, StringComparison.OrdinalIgnoreCase);

    private static async Task StopAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // The program has already ended, or a part of it cannot be stopped.
            Trace.TraceWarning("Update program could not be stopped: " + ex.GetType().Name);
        }

        using var limit = new CancellationTokenSource(KillTimeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            Trace.TraceWarning("Update program is still running.");
        }
    }

    private static void Delete(string folder, int tries)
    {
        for (int i = 1; Directory.Exists(folder); i++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (i >= tries)
                {
                    Trace.TraceWarning("Update folder could not be deleted: " + ex.GetType().Name);
                    return;
                }
                Thread.Sleep(DeletePause);
            }
        }
    }
}
