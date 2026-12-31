// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T079 RED (manifest T067c): editor shortcut result is a themed Notice (title set.editorshortcut.label), error text gets the reason for {error}.
// Seams (to add): ShellActions notice = Action<string, string?> (key, optional reason);
// internal static Action<string, string?> MainWindowHost.BuildEditorNotice(LocalizationService loc, Action<string, string> showNotice) (title, text).
public sealed class EditorShortcutNoticeTests
{
    private sealed class P : IFilePicker { public string? PickFile(string filter) => null; }
    private sealed class L : IExternalLauncher { public void OpenFolder(string path) { } public void OpenUrl(string url) { } }
    private sealed class W : IWindowFactory { public void ShowSettingsImport(SettingsImportViewModel vm) { } public void ShowWeather() { } }
    private sealed class U : IUpdateCheck { public System.Threading.Tasks.Task CheckNowAsync() => System.Threading.Tasks.Task.CompletedTask; }
    private sealed class S : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => throw new InvalidOperationException();
        public void Apply(IReadOnlyList<SettingsImportRow> rows) => throw new InvalidOperationException();
    }
    private sealed class Creator : IShortcutCreator
    {
        public Exception? Throw;
        public void Create(string shortcutPath, string targetPath, string arguments, string workingDirectory) { if (Throw != null) throw Throw; }
        public ShortcutInfo? Read(string shortcutPath) => null;
        public bool Exists(string shortcutPath) => false;
        public void Delete(string shortcutPath) { }
    }

    private static LocalizationService Loc() => new(ShellPaths.LocalizationFor(AppContext.BaseDirectory, "en"));

    // Real ShellActions + real notice builder; only the dialog (OS window) is a recorded seam.
    private static List<(string Title, string Text)> Run(Exception? fail)
    {
        var shown = new List<(string, string)>();
        var loc = Loc();
        var notice = MainWindowHost.BuildEditorNotice(loc, (t, m) => shown.Add((t, m)));
        // Temp icon folder: the test must never write the user's %LOCALAPPDATA%\OpenTURZX\editor.ico.
        var iconDir = Path.Combine(Path.GetTempPath(), "openturzx-notice-" + Guid.NewGuid().ToString("N"));
        var sa = new ShellActions(new P(), new L(), new W(), new U(), new S(), "s", "l",
            shortcuts: new Creator { Throw = fail }, exePath: () => @"C:\a\app.exe", desktopDir: () => @"C:\d", notice: notice,
            iconDir: () => iconDir);
        try
        {
            sa.CreateEditorShortcut();
        }
        finally
        {
            if (Directory.Exists(iconDir)) Directory.Delete(iconDir, recursive: true);
        }
        return shown;
    }

    [Fact]
    public void Success_Shows_Notice_With_Label_Title_And_Done_Text()
    {
        var loc = Loc();
        var shown = Run(null);
        var one = Assert.Single(shown);
        Assert.Equal(loc.Get("set.editorshortcut.label"), one.Title);
        Assert.Equal(loc.Get("set.editorshortcut.done"), one.Text);
    }

    [Fact]
    public void Failure_Text_Contains_Exception_Message_Not_Raw_Placeholder()
    {
        var shown = Run(new UnauthorizedAccessException("Access denied"));
        var one = Assert.Single(shown);
        Assert.Equal(Loc().Get("set.editorshortcut.error").Replace("{error}", "Access denied"), one.Text);
        Assert.Contains("Access denied", one.Text);
        Assert.DoesNotContain("{0}", one.Text);
        Assert.DoesNotContain("{error}", one.Text);
    }

    [Fact]
    public void Failure_Without_Reason_Never_Shows_Raw_Placeholder()
    {
        var shown = new List<(string, string)>();
        MainWindowHost.BuildEditorNotice(Loc(), (t, m) => shown.Add((t, m)))("set.editorshortcut.error", null);
        var one = Assert.Single(shown);
        Assert.DoesNotContain("{0}", one.Item2);
        Assert.DoesNotContain("{error}", one.Item2);
    }

    [Fact]
    public void Notice_Does_Not_Use_SaveMsg_Text()
    {
        var shown = Run(null);
        var one = Assert.Single(shown);
        Assert.DoesNotContain("set.savemsg", one.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Loc().Get("set.editorshortcut.done"), one.Text);
    }
}
