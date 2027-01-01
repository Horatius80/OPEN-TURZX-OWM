// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Shell;

// Connects the update to the real app, the network and the system.
internal static class UpdateStepsFactory
{
    private const string ProgramName = "OpenTURZX.exe";
    private const string ReleasesUrl = ShellActions.ProjectUrl + "/releases";

    public static UpdateSteps Create(Func<UpdateCheckSeam> check, IExternalLauncher launcher, string settingsDir,
        Func<UpdateWindow> createWindow, Action<UpdateWindow> show, Action<UpdateWindow> bringForward,
        Func<bool> hasOpenEditors, Func<Task<bool>> confirmExit, Func<Task> exit)
    {
        string appFolder = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        var staging = new UpdateStaging();
        return new UpdateSteps
        {
            Check = check,
            CreateWindow = createWindow,
            Show = show,
            BringForward = bringForward,
            Text = key => new InfoLoc()[key],
            Language = () => InfoLoc.Shared?.ResolvedTag ?? "en",
            InstalledVersion = AboutView.AppVersion,
            Skip = version => check().Skip(version),
            OpenPage = page => OpenPage(launcher, page),
            IsEditorOpen = () => hasOpenEditors() || new WindowsUpdateSystem("").IsEditorOpen(appFolder),
            CreateFolder = staging.CreateFolder,
            RemoveFolder = staging.RemoveFolder,
            HasStagingSpace = (folder, bytes) => FreeBytes(RootOf(folder)) >= bytes,
            HasUnpackedSpace = package => HasUnpackedSpace(package, appFolder, FreeBytes),
            Download = DownloadAsync,
            Unpack = staging.UnpackAsync,
            ConfirmExit = confirmExit,
            CreateReadyEvent = () => CreateReadyEvent(Environment.ProcessId),
            StartApplier = folder => StartApplier(
                ApplierStart(folder, Environment.ProcessId, settingsDir, ShellPaths.DefaultSettingsDir())),
            Exit = exit,
        };
    }

    // The address comes from the network, so only release pages of this project are opened.
    public static void OpenPage(IExternalLauncher launcher, Uri? page) =>
        launcher.OpenUrl(page is not null && IsReleasePage(page) ? page.AbsoluteUri : ReleasesUrl + "/latest");

    private static bool IsReleasePage(Uri page)
    {
        var releases = new Uri(ReleasesUrl);
        return page.IsAbsoluteUri
            && Uri.Compare(page, releases, UriComponents.SchemeAndServer | UriComponents.UserInfo,
                UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0
            && (page.AbsolutePath + "/").StartsWith(releases.AbsolutePath + "/", StringComparison.OrdinalIgnoreCase);
    }

    // The files are unpacked next to the package first and then copied to the app.
    public static bool HasUnpackedSpace(string package, string appFolder, Func<string, long> freeBytes)
    {
        long bytes = 0;
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(package);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (entry.Length > long.MaxValue / 2 - bytes) return false;
                bytes += entry.Length;
            }
        }
        catch (InvalidDataException ex)
        {
            // The unpack step reports the damaged file.
            Trace.TraceWarning("The size of the update could not be read: " + ex.Message);
            return true;
        }

        string staging = RootOf(package);
        string app = RootOf(appFolder);
        return string.Equals(staging, app, StringComparison.OrdinalIgnoreCase)
            ? freeBytes(staging) >= 2 * bytes
            : freeBytes(staging) >= bytes && freeBytes(app) >= bytes;
    }

    private static string RootOf(string path) => Path.GetPathRoot(Path.GetFullPath(path)) ?? string.Empty;

    private static long FreeBytes(string root) => new DriveInfo(root).AvailableFreeSpace;

    private static async Task<UpdateDownloadResult> DownloadAsync(UpdateAsset asset, string path, long maxBytes,
        IProgress<UpdateDownloadProgress>? progress, CancellationToken cancellationToken)
    {
        using var http = NetworkPolicy.CreateUpdateDownloadClient(
            NetworkPolicy.CreateDefaultTransport(), NetworkPolicy.CurrentVersion());
        return await new UpdateDownloader(http, maxBytes: maxBytes)
            .DownloadAsync(asset, path, progress, cancellationToken).ConfigureAwait(false);
    }

    // The new version waits for this process to end and then replaces the app.
    public static ProcessStartInfo ApplierStart(string folder, int parentPid, string settingsDir, string defaultSettingsDir)
    {
        string program = UpdateStaging.ProgramFolder(folder);
        var start = new ProcessStartInfo(Path.Combine(program, ProgramName))
        {
            UseShellExecute = false,
            WorkingDirectory = program,
        };
        start.ArgumentList.Add("--apply-update");
        start.ArgumentList.Add("--parent");
        start.ArgumentList.Add(parentPid.ToString(CultureInfo.InvariantCulture));
        if (!string.Equals(FullPath(settingsDir), FullPath(defaultSettingsDir), StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("--settings-dir");
            start.ArgumentList.Add(settingsDir);
        }
        return start;
    }

    private static string FullPath(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    private static IUpdateProcess? StartApplier(ProcessStartInfo start)
    {
        try
        {
            // While this object is open, the process number cannot be used again.
            using Process? process = Process.Start(start);
            return process is null ? null : new WindowsUpdateSystem("").OpenParent(process.Id);
        }
        catch (Win32Exception ex)
        {
            Trace.TraceWarning("The new version could not be started: " + ex.NativeErrorCode);
            return null;
        }
    }

    // Returns null when the event already exists, because then another program could set it.
    public static IUpdateSignal? CreateReadyEvent(int parentPid)
    {
        var ready = new EventWaitHandle(false, EventResetMode.ManualReset,
            ApplyUpdateCommand.ReadyEventName(parentPid), out bool createdNew);
        if (createdNew) return new ReadySignal(ready);
        ready.Dispose();
        return null;
    }

    private sealed class ReadySignal(EventWaitHandle ready) : IUpdateSignal
    {
        public bool Wait(TimeSpan time) => ready.WaitOne(time);
        public void Dispose() => ready.Dispose();
    }
}
