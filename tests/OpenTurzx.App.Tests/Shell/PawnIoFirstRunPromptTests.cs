// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

[Collection("Views")]
public sealed class PawnIoFirstRunPromptTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t647-" + Guid.NewGuid().ToString("N"));

    public PawnIoFirstRunPromptTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void FirstRun_PawnIoMissing_ShowsPromptOnceWithOfficialUrl_SecondRunDoesNotPrompt()
    {
        var urls = new List<string>();
        var loc = ShellModel.LoadShipped();
        var host = new MainWindowHost(_dir, "cs", noActivate: true)
        {
            PawnIoProbe = () => false,
            PawnIoPromptOverride = u => urls.Add(u),
        };

        var s1 = new SettingsStore(_dir);
        s1.Load();
        Assert.True(s1.FirstRun);
        Assert.True(host.TryRunPawnIoFirstRunPrompt(s1, loc, _ => { }));
        Assert.Equal(new[] { ShellActions.PawnIoUrl }, urls);

        var s2 = new SettingsStore(_dir);
        s2.Load();
        Assert.False(s2.FirstRun);
        Assert.False(host.TryRunPawnIoFirstRunPrompt(s2, loc, _ => { }));
        Assert.Single(urls);
    }

    [Fact]
    public void FirstRun_PawnIoInstalled_DoesNotShowPrompt()
    {
        var urls = new List<string>();
        var loc = ShellModel.LoadShipped();
        var host = new MainWindowHost(_dir, "cs", noActivate: true)
        {
            PawnIoProbe = () => true,
            PawnIoPromptOverride = u => urls.Add(u),
        };

        var s1 = new SettingsStore(_dir);
        s1.Load();
        Assert.False(host.TryRunPawnIoFirstRunPrompt(s1, loc, _ => { }));
        Assert.Empty(urls);
    }

    [Fact]
    public void FirstRun_CreatePawnIoFirstRun_UsesApprovedStyleAndWideCenteredButton()
    {
        using var ui = new UiSession();
        var loc = ShellModel.LoadShipped();
        ui.Invoke(() =>
        {
            var dlg = DialogWindow.CreatePawnIoFirstRun(loc);
            Assert.Equal("Dlg.PawnIoFirstRun", AutomationProperties.GetAutomationId(dlg));
            Assert.Equal(loc.Get("pawnio.firstRun.title"), dlg.Title);
            var ok = FindButton(dlg, "Dlg.PawnIoFirstRun.Ok");
            Assert.NotNull(ok);
            Assert.True(ok!.MinWidth >= 172);
            Assert.Equal(HorizontalAlignment.Center, ok.HorizontalContentAlignment);
            dlg.Close();
        });
    }

    private static Button? FindButton(DependencyObject root, string id)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is Button b && AutomationProperties.GetAutomationId(b) == id) return b;
            if (child is DependencyObject dep && FindButton(dep, id) is { } found) return found;
        }
        return null;
    }
}
