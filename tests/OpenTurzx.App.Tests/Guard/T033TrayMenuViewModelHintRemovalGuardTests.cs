// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Reflection;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Guard;

// T033 RED: the dead one-time tray-hint balloon (NotifyHiddenToTray, shell.trayHintShown, tray.hint.msg) is removed.
// Reflection + static source scan, headless.
public sealed class T033TrayMenuViewModelHintRemovalGuardTests
{
    private static readonly BindingFlags All =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [Fact]
    public void TrayMenuViewModel_HasNoHintApi_AndCtorHasFourParams()
    {
        Type t = typeof(TrayMenuViewModel);

        Assert.Null(t.GetMethod("NotifyHiddenToTray", All));
        Assert.DoesNotContain(t.GetFields(All), f => f.Name.Contains("hint", StringComparison.OrdinalIgnoreCase));
        ConstructorInfo ctor = Assert.Single(t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance));
        Assert.Equal(4, ctor.GetParameters().Length);
        Assert.DoesNotContain(
            ctor.GetParameters(),
            p => (p.Name ?? string.Empty).Contains("hint", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AppBootstrap_HasNoTrayHintShownReader_AndLangPacksHaveNoTrayHintMsg()
    {
        string root = RepoRoot();

        string bootstrap = File.ReadAllText(Path.Combine(root, "src", "OpenTurzx.App", "AppBootstrap.cs"));
        Assert.DoesNotContain("trayHintShown", bootstrap);

        string[] packs = Directory.GetFiles(Path.Combine(root, "lang"), "*.json");
        Assert.NotEmpty(packs);
        foreach (string pack in packs)
        {
            Assert.DoesNotContain("\"tray.hint.msg\"", File.ReadAllText(pack));
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")) && Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }
}
