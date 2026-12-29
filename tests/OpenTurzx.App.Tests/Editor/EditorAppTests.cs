// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Windows.Automation;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

[Collection("Views")]
public sealed class EditorAppTests
{
    [Fact]
    public void T1137_CreateNeedMain_UsesLocalizedStrings()
    {
        using var ui = new UiSession();
        var loc = ShellModel.LoadShipped();
        ui.Invoke(() =>
        {
            var dlg = DialogWindow.CreateNeedMain(loc);
            Assert.Equal("Dlg.EditorNeedMain", AutomationProperties.GetAutomationId(dlg));
            Assert.Equal(loc.Get("edt.dlg.needmain.title"), dlg.Title);
            dlg.Close();
        });
    }

    [Fact]
    public void T1137_EditorApp_Manifest_IsAsInvoker()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var manifest = File.ReadAllText(Path.Combine(root, "src", "OpenTurzx.EditorApp", "app.manifest"));
        Assert.Contains(@"level=""asInvoker""", manifest, StringComparison.Ordinal);
        Assert.DoesNotContain("requireAdministrator", manifest, StringComparison.Ordinal);
    }
}
