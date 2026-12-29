// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.Core.Video;

namespace OpenTurzx.App.Views;

/// <summary>T810: turns a picked video or gif into the bytes and still of a device background.</summary>
internal static class VideoBackgroundImport
{
    /// <summary>All members null = cancelled.</summary>
    internal sealed record Result(string? Name, byte[]? Video, byte[]? Still, string? ErrorKey);

    private static readonly Result Cancelled = new(null, null, null, null);
    private static readonly Result Failed = new(null, null, null, "dev.sub.err.video");

    internal static Result Run(Window owner, string path, int width, int height, IVideoToolHost? host,
        Func<BitmapSource, int, int, VideoTransform?>? adjust, Func<Window, bool?>? showProgress)
    {
        var tools = host ?? new ProcessVideoToolHost();
        var runner = new VideoImportRunner(tools, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));
        var runDir = Path.Combine(Path.GetTempPath(), "OpenTurzx", "video", Guid.NewGuid().ToString("N"));
        try
        {
            var (stillCancelled, source) = BehindProgress(owner, tools, showProgress, () =>
            {
                var still = runner.ExtractStill(path, Path.Combine(runDir, "source.png"));
                return still.Success ? MainWindow.DecodeImage(File.ReadAllBytes(still.OutputPath!)) : null;
            });
            if (stillCancelled) return Cancelled;
            if (source is null) return Failed;

            var transform = adjust is not null ? adjust(source, width, height) : ShowAdjust(owner, source, width, height);
            if (transform is null) return Cancelled;

            var (importCancelled, result) = BehindProgress(owner, tools, showProgress, () =>
            {
                var run = runner.Import(path, width, height, DateTime.Now, runDir, transform);
                if (run.Error == VideoImportRunError.InvalidName) return new Result(null, null, null, "dev.sub.err.name");
                if (!run.Success) return Failed;
                var still = runner.ExtractStill(run.FinalPath!, Path.Combine(runDir, "final.png"));
                return still.Success
                    ? new Result(run.TargetFileName, File.ReadAllBytes(run.FinalPath!), File.ReadAllBytes(still.OutputPath!), null)
                    : Failed;
            });
            return importCancelled ? Cancelled : result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine("VideoBackgroundImport: " + ex);
            return Failed;
        }
        finally
        {
            DeleteRunDirectory(runDir);
        }
    }

    // Runs work off the UI thread behind the modal progress window; Cancel, Esc and close abort it.
    private static (bool Cancelled, T Value) BehindProgress<T>(Window owner, IVideoToolHost host, Func<Window, bool?>? show, Func<T> work)
    {
        var cancelled = false;
        var window = new VideoProgressWindow { Owner = owner };
        host.Progress = new Progress<double>(window.SetPercent);
        void Cancel()
        {
            cancelled = true;
            (host as ProcessVideoToolHost)?.CancelSession();
        }

        var task = Task.Run(work);
        window.CancelRequested += (_, _) => Cancel();
        // The window stays open until the worker has exited, so the run directory is free to delete.
        window.Closing += (_, e) =>
        {
            if (task.IsCompleted) return;
            e.Cancel = true;
            Cancel();
        };
        task.ContinueWith(_ => window.Dispatcher.BeginInvoke(new Action(window.Close)));
        if (show is not null) show(window);
        else window.ShowDialog();
        var value = task.GetAwaiter().GetResult();
        return (cancelled, value);
    }

    private static VideoTransform? ShowAdjust(Window owner, BitmapSource source, int width, int height)
    {
        var dialog = new VideoAdjustDialog(source, width, height) { Owner = owner };
        dialog.ShowDialog();
        return EditorWindow.VideoAdjustOutcome(dialog.Result, dialog.Transform);
    }

    private static void DeleteRunDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: only converted intermediates in the temp folder are left behind.
            System.Diagnostics.Debug.WriteLine("VideoBackgroundImport cleanup: " + ex);
        }
    }
}
