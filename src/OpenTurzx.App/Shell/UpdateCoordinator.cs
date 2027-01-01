// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using OpenTurzx.App.Dialogs;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Shell;

// Everything the update needs from the app and the system.
// "Background" steps may block and never run on the UI thread; all others are called on the UI thread.
internal sealed class UpdateSteps
{
    // Read for every click, because the app replaces the object when its window is rebuilt.
    public required Func<UpdateCheckSeam> Check { get; init; }

    // Returns a window with owner and theme that is not shown yet.
    public required Func<UpdateWindow> CreateWindow { get; init; }
    public required Action<UpdateWindow> Show { get; init; }
    public required Action<UpdateWindow> BringForward { get; init; }

    // Returns the text of a key in the app's language.
    public required Func<string, string> Text { get; init; }

    // Returns the language code as used in the changelog file.
    public required Func<string> Language { get; init; }
    public required Func<string> InstalledVersion { get; init; }
    public required Action<string> Skip { get; init; }

    // Null when the release has no usable page address.
    public required Action<Uri?> OpenPage { get; init; }
    public required Func<bool> IsEditorOpen { get; init; }

    // Background. Returns null when no safe folder can be created.
    public required Func<string?> CreateFolder { get; init; }

    // Background. The folder may already be gone.
    public required Action<string> RemoveFolder { get; init; }

    // Background. Arguments: the update folder and the bytes needed on its drive.
    public required Func<string, long, bool> HasStagingSpace { get; init; }

    // Background. Argument: the package. True when its unpacked files fit on the staging drive and on the app's drive.
    public required Func<string, bool> HasUnpackedSpace { get; init; }

    // Arguments: file to download, target path, size limit in bytes, progress, cancellation.
    public required Func<UpdateAsset, string, long, IProgress<UpdateDownloadProgress>?, CancellationToken, Task<UpdateDownloadResult>> Download { get; init; }

    // Arguments: update folder, package, expected version, cancellation.
    public required Func<string, string, string, CancellationToken, Task<UpdateUnpackResult>> Unpack { get; init; }

    // Asks about unsaved settings. False keeps the app running.
    public required Func<Task<bool>> ConfirmExit { get; init; }

    // Background. Returns null when the event cannot be created.
    public required Func<IUpdateSignal?> CreateReadyEvent { get; init; }

    // Background. Argument: the update folder. Returns null when the new version does not start.
    public required Func<string, IUpdateProcess?> StartApplier { get; init; }

    // Background. The normal exit of the app, without asking again.
    public required Func<Task> Exit { get; init; }
}

// Runs the update from the click on the link to the exit of the app. Used on the UI thread only.
// Closing the window cancels; its Later, Skip and Cancel buttons all close it.
internal sealed class UpdateCoordinator(UpdateSteps steps, TimeSpan? checkLimit = null, TimeSpan? readyLimit = null)
{
    // The package, its unpacked files and a reserve for the files that are replaced.
    private const int SpaceFactor = 4;
    private const string PrepareError = "update.error.prepare";
    private const string DownloadError = "update.error.download";
    private const string DamagedError = "update.error.damaged";
    private const string SpaceError = "update.error.space";
    private const string RuntimeError = "update.error.runtime";
    private const string EditorError = "update.error.editor";
    private const string StartError = "update.error.start";
    private static readonly TimeSpan CancelPoll = TimeSpan.FromMilliseconds(200);

    private readonly TimeSpan _checkLimit = checkLimit ?? TimeSpan.FromSeconds(30);
    private readonly TimeSpan _readyLimit = readyLimit ?? TimeSpan.FromSeconds(15);
    private UpdateWindow? _window;

    // The last started update including its cleanup. It never fails.
    private Task _update = Task.CompletedTask;

    // Shows the offer, or brings the open window forward. Never throws.
    public async Task OpenAsync()
    {
        var closing = new CancellationTokenSource();
        try
        {
            if (_window is { } open) steps.BringForward(open);
            else await ShowOfferAsync(closing);
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested)
        {
            Trace.TraceInformation("The update window was closed before the offer was shown.");
        }
        catch (Exception ex)
        {
            Trace.TraceError("The update could not be offered: " + ex);
            _window?.ShowError(steps.Text(PrepareError));
        }
    }

    private async Task ShowOfferAsync(CancellationTokenSource closing)
    {
        CancellationToken closed = closing.Token;
        UpdateResult? offer = null;
        UpdateWindow window = steps.CreateWindow();
        window.OpenReleasePage += (_, _) => RunButton(() => steps.OpenPage(offer?.ReleasePage));
        window.Closed += (_, _) =>
        {
            _window = null;
            closing.Cancel();
        };
        window.ShowChecking();
        steps.Show(window);
        _window = window;

        // An update whose window was closed may still be cleaning up.
        await _update.WaitAsync(closed);
        offer = await FindOfferAsync(closed);
        if (offer is null)
        {
            // The check has already told the user why there is nothing to offer.
            window.Close();
            return;
        }

        string changelog = await ReadChangelogAsync(offer, closed);
        window.Skip += (_, _) => RunButton(() => steps.Skip(VersionOf(offer)));
        window.Apply += (_, _) =>
        {
            if (_update.IsCompleted) _update = UpdateAsync(window, offer, changelog, closed);
        };
        ShowOffer(window, offer, changelog);
    }

    private void ShowOffer(UpdateWindow window, UpdateResult offer, string changelog) =>
        window.ShowOffer(VersionOf(offer), steps.InstalledVersion(), offer.Package?.Size ?? 0, changelog);

    // The tag without the leading "v" and without a "-" or "+" suffix, as in the package name.
    private static string VersionOf(UpdateResult offer) =>
        (offer.Tag ?? string.Empty).Trim().TrimStart('v', 'V').Split('-', '+')[0];

    private static void RunButton(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Trace.TraceError("A button of the update window failed: " + ex);
        }
    }

    // The offer is not stored on disk, so after a restart of the app it has to be read again.
    private async Task<UpdateResult?> FindOfferAsync(CancellationToken closed)
    {
        UpdateCheckSeam check = steps.Check();
        if (check.LastOffer is { } known) return known;
        var done = new TaskCompletionSource();
        void OnChecked() => done.TrySetResult();
        check.Checked += OnChecked;
        try
        {
            // When another check already runs, the call returns at once and only the event reports the end.
            await Task.WhenAll(check.CheckNowAsync(), done.Task).WaitAsync(_checkLimit, closed);
        }
        catch (TimeoutException)
        {
            Trace.TraceWarning("The update check did not end in time.");
        }
        finally
        {
            check.Checked -= OnChecked;
        }
        return check.LastOffer;
    }

    // Returns the section in the app's language, else the release text.
    private async Task<string> ReadChangelogAsync(UpdateResult offer, CancellationToken closed)
    {
        string notes = offer.Notes ?? string.Empty;
        if (offer.Changelog is not { Size: <= UpdateChangelog.MaxBytes } asset) return notes;
        string path = Path.Combine(Path.GetTempPath(), "OpenTURZX-" + Guid.NewGuid().ToString("N") + ".md");
        try
        {
            UpdateDownloadResult result = await steps.Download(asset, path, UpdateChangelog.MaxBytes, null, closed);
            closed.ThrowIfCancellationRequested();
            if (result != UpdateDownloadResult.Ok) return notes;
            return UpdateChangelog.Select(await File.ReadAllTextAsync(path, closed), steps.Language()) ?? notes;
        }
        finally
        {
            DeleteFile(path);
        }
    }

    private static void DeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("The changelog file could not be deleted: " + ex.GetType().Name);
        }
    }

    private async Task UpdateAsync(UpdateWindow window, UpdateResult offer, string changelog, CancellationToken closed)
    {
        var run = new Run();
        string? error;
        try
        {
            error = await RunStepsAsync(run, window, offer, closed);
        }
        catch (OperationCanceledException) when (closed.IsCancellationRequested)
        {
            error = null;
        }
        catch (Exception ex)
        {
            Trace.TraceError("The update failed: " + ex);
            error = run.ErrorOnException;
        }
        if (run.Exited) return;

        await CleanUpAsync(run);
        if (closed.IsCancellationRequested) return;
        if (error is null) ShowOffer(window, offer, changelog);
        else window.ShowError(steps.Text(error));
    }

    // Returns the key of the error to show, or null when the app exits or the user wants to keep it running.
    private async Task<string?> RunStepsAsync(Run run, UpdateWindow window, UpdateResult offer, CancellationToken closed)
    {
        if (offer.Package is not { } package) return DownloadError;
        if (steps.IsEditorOpen()) return EditorError;

        window.ShowDownloading(0, package.Size);
        run.Folder = await Task.Run(steps.CreateFolder);
        closed.ThrowIfCancellationRequested();
        if (run.Folder is not { } folder) return PrepareError;
        bool fits = await Task.Run(() => steps.HasStagingSpace(folder, SpaceFactor * package.Size));
        closed.ThrowIfCancellationRequested();
        if (!fits) return SpaceError;

        run.ErrorOnException = DownloadError;
        string path = Path.Combine(folder, package.Name);
        var progress = new Progress<UpdateDownloadProgress>(p => window.ShowDownloading(p.Received, p.Total));
        UpdateDownloadResult downloaded = await steps.Download(package, path, UpdateDownloader.MaxPackageBytes, progress, closed);
        closed.ThrowIfCancellationRequested();
        if (downloaded != UpdateDownloadResult.Ok) return ErrorOf(downloaded);

        run.ErrorOnException = PrepareError;
        window.ShowChecking();
        fits = await Task.Run(() => steps.HasUnpackedSpace(path));
        closed.ThrowIfCancellationRequested();
        if (!fits) return SpaceError;

        window.ShowPreparing();
        UpdateUnpackResult unpacked = await steps.Unpack(folder, path, VersionOf(offer), closed);
        closed.ThrowIfCancellationRequested();
        if (unpacked != UpdateUnpackResult.Ok) return ErrorOf(unpacked);

        // Asked before the new version starts, because that one waits only a limited time for the app to end.
        if (!await steps.ConfirmExit().WaitAsync(closed)) return null;

        run.ErrorOnException = StartError;
        run.Ready = await Task.Run(steps.CreateReadyEvent);
        closed.ThrowIfCancellationRequested();
        if (run.Ready is not { } ready) return StartError;
        run.Applier = await Task.Run(() => steps.StartApplier(folder));
        closed.ThrowIfCancellationRequested();
        if (run.Applier is null) return StartError;
        bool isReady = await Task.Run(() => WaitReady(ready, closed));
        closed.ThrowIfCancellationRequested();
        if (!isReady) return StartError;
        if (steps.IsEditorOpen()) return EditorError;

        // From here on closing the window no longer cancels: the new version needs the folder.
        await Task.Run(steps.Exit);
        run.Exited = true;
        return null;
    }

    // Waits in short turns, so that closing the window ends the wait.
    private bool WaitReady(IUpdateSignal ready, CancellationToken closed)
    {
        var watch = Stopwatch.StartNew();
        while (!closed.IsCancellationRequested)
        {
            TimeSpan left = _readyLimit - watch.Elapsed;
            if (left <= TimeSpan.Zero) return false;
            if (ready.Wait(left < CancelPoll ? left : CancelPoll)) return true;
        }
        return false;
    }

    private static string ErrorOf(UpdateDownloadResult result) => result switch
    {
        UpdateDownloadResult.MissingDigest or UpdateDownloadResult.WrongDigest or UpdateDownloadResult.TooLarge => DamagedError,
        _ => DownloadError,
    };

    // A program that does not answer with its version usually lacks a runtime.
    private static string ErrorOf(UpdateUnpackResult result) => result switch
    {
        UpdateUnpackResult.BadPackage or UpdateUnpackResult.TooLarge or UpdateUnpackResult.MissingProgram => DamagedError,
        UpdateUnpackResult.WrongVersion => RuntimeError,
        _ => PrepareError,
    };

    // The new version is stopped first, because its files cannot be removed while it runs.
    private async Task CleanUpAsync(Run run)
    {
        try
        {
            await Task.Run(() =>
            {
                try
                {
                    run.Applier?.Stop();
                }
                finally
                {
                    run.Applier?.Dispose();
                    run.Ready?.Dispose();
                    if (run.Folder is { } folder) steps.RemoveFolder(folder);
                }
            });
        }
        catch (Exception ex)
        {
            Trace.TraceError("The update could not be cleaned up: " + ex);
        }
    }

    // What one update has created so far.
    private sealed class Run
    {
        public string? Folder { get; set; }
        public IUpdateSignal? Ready { get; set; }
        public IUpdateProcess? Applier { get; set; }
        public string ErrorOnException { get; set; } = PrepareError;
        public bool Exited { get; set; }
    }
}
