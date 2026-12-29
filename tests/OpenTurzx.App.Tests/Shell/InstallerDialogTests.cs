// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Shell;

// T062: installer warn -> themed Notice, ask -> themed Confirm (Yes/No, default No, Esc = No); never a raw MessageBox.
// Seams: InstallerCommand.NoticeDialogOverride / ConfirmDialogOverride (title,text -> Yes?).
[Collection("Views")]
public sealed class InstallerDialogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-instdlg-" + Guid.NewGuid().ToString("N"));
    private readonly List<(string Title, string Text)> _notices = new();
    private readonly List<(string Title, string Text)> _confirms = new();

    public InstallerDialogTests()
    {
        Directory.CreateDirectory(_dir);
        InstallerCommand.NoticeDialogOverride = (t, m) => { _notices.Add((t, m)); return true; };
        InstallerCommand.ConfirmDialogOverride = (t, m) => { _confirms.Add((t, m)); return true; };
    }

    public void Dispose()
    {
        InstallerCommand.NoticeDialogOverride = null;
        InstallerCommand.ConfirmDialogOverride = null;
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static PermanentHelperUacRemoval Removal(bool quiet, bool testMode) =>
        new(null!, null!, null!, "d", testMode, quiet, null!, "app.exe");

    private LocalizationService Loc() => new(ShellPaths.LocalizationFor(_dir, "en"));

    private static string SourcePath([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src", "OpenTurzx.App", "Shell", "InstallerCommand.cs"));

    private static DependencyObject? FindVisual(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id) return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FindVisual(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    [Fact]
    public void Inform_RoutesToNoticeDialog_LiteralTextAndTitle_NoConfirm()
    {
        const string msg = "The permanent elevated helper was not removed (50% done) {0} <b>";
        Removal(quiet: false, testMode: false).Inform(msg);
        Assert.Single(_notices);
        Assert.Equal("OpenTURZX", _notices[0].Title);
        Assert.Equal(msg, _notices[0].Text);
        Assert.Empty(_confirms);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Inform_QuietOrTestMode_NoDialog(bool quiet, bool testMode)
    {
        Removal(quiet, testMode).Inform("x");
        Assert.Empty(_notices);
        Assert.Empty(_confirms);
    }

    [Theory]
    [InlineData("")]
    [InlineData("long")]
    public void Inform_EmptyAndLongMessage_PassedThrough(string kind)
    {
        var msg = kind == "long" ? new string('x', 2000) : "";
        Removal(false, false).Inform(msg);
        Assert.Single(_notices);
        Assert.Equal(msg, _notices[0].Text);
    }

    [Fact]
    public void Inform_DialogThrows_DoesNotPropagate()
    {
        InstallerCommand.NoticeDialogOverride = (_, _) => throw new InvalidOperationException("boom");
        var ex = Record.Exception(() => Removal(false, false).Inform("m"));
        Assert.Null(ex);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Confirm_MapsDialogAnswer_YesTrue_NoFalse(bool answer)
    {
        InstallerCommand.ConfirmDialogOverride = (t, m) => { _confirms.Add((t, m)); return answer; };
        var result = new MessageBoxPrompt().Confirm("Also delete your OpenTURZX settings?");
        Assert.Equal(answer, result);
        Assert.Single(_confirms);
        Assert.Equal("OpenTURZX", _confirms[0].Title);
        Assert.Equal("Also delete your OpenTURZX settings?", _confirms[0].Text);
        Assert.Empty(_notices);
    }

    [Fact]
    public void Confirm_DialogThrows_ReturnsNo_SettingsKept()
    {
        InstallerCommand.ConfirmDialogOverride = (_, _) => throw new InvalidOperationException("boom");
        Assert.False(new MessageBoxPrompt().Confirm("q"));
    }

    [Fact]
    public void Confirm_NonStaThread_NoOverride_ReturnsNo_NoThrow()
    {
        InstallerCommand.ConfirmDialogOverride = null;
        bool? result = null; Exception? err = null;
        var t = new Thread(() => { try { result = new MessageBoxPrompt().Confirm("q"); } catch (Exception e) { err = e; } });
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(20)), "deadlock");
        Assert.Null(err);
        Assert.False(result);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void CreateConfirm_RealWindow_DefaultNo_YesNoLabels_EscCancels_SelfThemed(ThemeMode mode)
    {
        using var ui = UiSession.OnApplicationThread();
        var loc = Loc();
        var s = ui.Invoke(() =>
        {
            var w = DialogWindow.CreateConfirm("OpenTURZX", "Also delete your OpenTURZX settings?", loc, mode);
            ui.ShowOffscreen(() => w);
            var ok = FindVisual(w, "Dlg.Confirm.Ok") as Button;
            var cancel = FindVisual(w, "Dlg.Confirm.Cancel") as Button;
            var r = (w.Title, w.Result, w.ShowActivated, w.Resources.Count,
                OkContent: ok?.Content as string, CancelContent: cancel?.Content as string,
                OkDefault: ok?.IsDefault, CancelDefault: cancel?.IsDefault, CancelIsCancel: cancel?.IsCancel, Found: ok is not null && cancel is not null);
            w.Close();
            return r;
        });
        Assert.True(s.Found, "Dlg.Confirm.Ok/.Cancel must exist");
        Assert.Equal("OpenTURZX", s.Title);
        Assert.Equal(loc.Get("dlg.btn.yes"), s.OkContent);
        Assert.Equal(loc.Get("dlg.btn.no"), s.CancelContent);
        Assert.True(s.CancelDefault);
        Assert.False(s.OkDefault);
        Assert.True(s.CancelIsCancel, "Esc must map to No");
        Assert.NotEqual(DialogButton.Ok, s.Result ?? DialogButton.Cancel);
        Assert.False(s.ShowActivated);
        Assert.True(s.Count > 0, "dialog must self-apply theme resources");
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void CreateNotice_RealWindow_NoticeIdSingleOk_LiteralText_SelfThemed(ThemeMode mode)
    {
        using var ui = UiSession.OnApplicationThread();
        var loc = Loc();
        var s = ui.Invoke(() =>
        {
            var w = DialogWindow.CreateNotice("OpenTURZX", "50% {0} literal", loc, mode);
            ui.ShowOffscreen(() => w);
            var ok = FindVisual(w, "Dlg.Notice.Ok") as Button;
            var r = (w.Title, Found: ok is not null, Count: w.Resources.Count, Id: AutomationProperties.GetAutomationId(w),
                HasConfirm: FindVisual(w, "Dlg.Confirm.Cancel") is not null);
            w.Close();
            return r;
        });
        Assert.True(s.Found);
        Assert.Equal("OpenTURZX", s.Title);
        Assert.Equal(DialogWindow.NoticeId, s.Id);
        Assert.False(s.HasConfirm);
        Assert.True(s.Count > 0, "dialog must self-apply theme resources");
    }

    [Fact]
    public void InstallerCommandSource_HasNoMessageBox()
    {
        var src = File.ReadAllText(SourcePath());
        Assert.DoesNotContain("MessageBox.Show", src);
        Assert.DoesNotContain("MessageBoxButton", src);
    }
}
