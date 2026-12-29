// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T061: fatal crash shows the themed DialogWindow Error dialog (never a raw MessageBox) on the UI thread.
// Seams: CrashHandler.ErrorDialogOverride / MessageBoxFallbackOverride / ExitAction (never real Exit or real windows).
[Collection("Views")]
public sealed class CrashHandlerDialogTests : IDisposable
{
    private const string Expected = "OpenTURZX hit an unexpected error and must close. Details: ";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-crashdlg-" + Guid.NewGuid().ToString("N"));
    private readonly UiSession _ui = UiSession.OnApplicationThread();
    private int _exits;
    private readonly System.Collections.Generic.List<(string Title, string Text)> _dialogs = new();
    private readonly System.Collections.Generic.List<(string Title, string Text)> _boxes = new();

    public CrashHandlerDialogTests()
    {
        Directory.CreateDirectory(_dir);
        Reset(quiet: false);
    }

    public void Dispose()
    {
        CrashHandler.ErrorDialogOverride = null;
        CrashHandler.MessageBoxFallbackOverride = null;
        CrashHandler.ExitAction = () => Environment.Exit(1);
        SetStatic("_handling", 0);
        SetStatic("_quiet", true);
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static void SetStatic(string name, object value) =>
        typeof(CrashHandler).GetField(name, BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, value);

    private void Reset(bool quiet)
    {
        SetStatic("_settingsDir", _dir);
        SetStatic("_quiet", quiet);
        SetStatic("_handling", 0);
        _exits = 0;
        _dialogs.Clear();
        _boxes.Clear();
        CrashHandler.ErrorDialogOverride = (t, m) => { _dialogs.Add((t, m)); return true; };
        CrashHandler.MessageBoxFallbackOverride = (t, m) => _boxes.Add((t, m));
        CrashHandler.ExitAction = () => Interlocked.Increment(ref _exits);
    }

    private string[] CrashFiles() =>
        Directory.Exists(Path.Combine(_dir, "logs")) ? Directory.GetFiles(Path.Combine(_dir, "logs"), "crash-*.txt") : Array.Empty<string>();

    private void OnUi(Action a) => _ui.Invoke(() => { a(); return 0; });

    [Fact]
    public void FatalOnUiThread_ShowsThemedDialogOnce_TextUnchanged_NoMessageBox_ExitOnce()
    {
        OnUi(() => CrashHandler.Handle("Dispatcher", new InvalidOperationException("boom"), true));
        var files = CrashFiles();
        Assert.Single(files);
        Assert.Single(_dialogs);
        Assert.Equal("OpenTURZX", _dialogs[0].Title);
        Assert.Equal(Expected + files[0], _dialogs[0].Text);
        Assert.Empty(_boxes);
        Assert.Equal(1, _exits);
    }

    [Fact]
    public void FatalText_FileNull_EndsWithDetailsAndNoNre()
    {
        Assert.Equal(Expected, CrashHandler.FatalText(null));
        Assert.Equal(Expected + "x.txt", CrashHandler.FatalText("x.txt"));
    }

    [Fact]
    public void Quiet_NoDialogNoBox_ExitStillCalled()
    {
        Reset(quiet: true);
        OnUi(() => CrashHandler.Handle("Dispatcher", new InvalidOperationException("q"), true));
        Assert.Empty(_dialogs);
        Assert.Empty(_boxes);
        Assert.Equal(1, _exits);
    }

    [Fact]
    public void WorkerThreadCrash_NoDialogNoBox_FileWritten_ExitCalled_NoDeadlock()
    {
        var t = new Thread(() => CrashHandler.Handle("AppDomain", new InvalidOperationException("w"), true));
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(20)), "deadlock on worker thread");
        Assert.Empty(_dialogs);
        Assert.Empty(_boxes);
        Assert.Single(CrashFiles());
        Assert.Equal(1, _exits);
    }

    [Fact]
    public void NonFatal_NoDialogNoExit_FileWritten()
    {
        OnUi(() => CrashHandler.Handle("Task", new InvalidOperationException("nf"), false));
        Assert.Empty(_dialogs);
        Assert.Empty(_boxes);
        Assert.Equal(0, _exits);
        Assert.Single(CrashFiles());
    }

    [Fact]
    public void DialogThrows_ExactlyOneMessageBoxFallback_ExitOnce()
    {
        CrashHandler.ErrorDialogOverride = (_, _) => throw new InvalidOperationException("dlg");
        OnUi(() => CrashHandler.Handle("Dispatcher", new InvalidOperationException("d"), true));
        Assert.Single(_boxes);
        Assert.Equal(Expected + CrashFiles().Single(), _boxes[0].Text);
        Assert.Equal(1, _exits);
    }

    [Fact]
    public void DialogThrows_ReentrantFatalHandle_NoRecursion()
    {
        CrashHandler.ErrorDialogOverride = (_, _) =>
        {
            CrashHandler.Handle("Dispatcher", new InvalidOperationException("again"), true);
            throw new InvalidOperationException("dlg");
        };
        OnUi(() => CrashHandler.Handle("Dispatcher", new InvalidOperationException("r"), true));
        Assert.Single(_boxes);
        Assert.Single(CrashFiles());
        Assert.Equal(1, _exits);
    }

    [Fact]
    public void RealCreateError_WithoutAppResources_ThemesItselfAndKeepsLiteralText()
    {
        var res = _ui.Invoke(() =>
        {
            var loc = new OpenTurzx.Core.Localization.LocalizationService(ShellPaths.LocalizationFor(_dir, "en"));
            var w = OpenTurzx.App.Dialogs.DialogWindow.CreateError("OpenTURZX", Expected + "f.txt", loc, OpenTurzx.App.Shell.ThemeMode.Dark);
            try { return (w.Title, w.Resources.Count); } finally { w.Close(); }
        });
        Assert.Equal("OpenTURZX", res.Title);
        Assert.True(res.Count > 0, "dialog must self-apply theme resources");
    }
}
