// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T305: confirm dialog substitutes the subject into {name} and labels the confirm button with the action key.
[Collection("Views")]
public class ConfirmDialogSubjectT305Tests
{
    private sealed class CaptureDialogs : IDialogService
    {
        public ConfirmRequest? Last;

        public Task<bool> ConfirmAsync(ConfirmRequest request)
        {
            Last = request;
            return Task.FromResult(false);
        }
    }

    [Fact]
    public void ConfirmDialog_Forget_ShowsNameNoRawKeyOrPlaceholder()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, Build("forget", "Pokoj"), loc);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        var expected = loc.Get("dlg.confirm.forget.msg").Replace("{name}", "Pokoj");
        Assert.Contains("Pokoj", expected);
        Assert.Contains(nodes, n => n.Name == expected);
        Assert.DoesNotContain(nodes, n => n.Name.Contains("[!", StringComparison.Ordinal) || n.Name.Contains("{name}", StringComparison.Ordinal));
    }

    [Fact]
    public void ConfirmDialog_Firmware_ShowsMessageNoRawKey()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, Build("firmware", "1.2_ENGv309"), loc);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        var expected = loc.Get("dlg.confirm.firmware.msg").Replace("{name}", "1.2_ENGv309");
        Assert.DoesNotContain("[!", expected);
        Assert.Contains(nodes, n => n.Name == expected);
        Assert.DoesNotContain(nodes, n => n.Name.Contains("[!", StringComparison.Ordinal));
    }

    [Fact]
    public void ConfirmDialog_FirmwareSubjectWithColon_ShowsFullPath()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, Build("firmware", @"C:\fw.bin"), loc);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Contains(nodes, n => n.Name.Contains(@"C:\fw.bin", StringComparison.Ordinal));
        Assert.DoesNotContain(nodes, n => n.Name.Contains("[!", StringComparison.Ordinal));
    }

    [Fact]
    public void ConfirmDialog_OkLabelKey_UsesActionLabel_CancelStaysDefault()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, new ConfirmRequest("Dlg.Confirm", "dlg.confirm.wxkey.title", "dlg.confirm.wxkey.msg", DialogButton.Cancel, "dev.sub.delete"), loc);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Equal(loc.Get("dev.sub.delete"), nodes.FirstOrDefault(n => n.AutomationId == "Dlg.Confirm.Ok")?.Name);
        var cancelIsDefault = ui.Invoke(() => (FindVisual(window, "Dlg.Confirm.Cancel") as Button)?.IsDefault ?? false);
        Assert.True(cancelIsDefault);
    }

    [Fact]
    public void ConfirmDialog_ForgetOkButton_FallsBackToOk()
    {
        using var ui = new UiSession();
        var loc = CreateLocalization();
        var window = Show(ui, Build("forget", "x"), loc);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Equal(loc.Get("dlg.btn.ok"), nodes.FirstOrDefault(n => n.AutomationId == "Dlg.Confirm.Ok")?.Name);
    }

    private static ConfirmRequest Build(string area, string subject)
    {
        var dialogs = new CaptureDialogs();
        var type = typeof(ConfirmRequest).Assembly.GetType("OpenTurzx.App.ViewModels.ConfirmDialogs", throwOnError: true)!;
        var method = type.GetMethod("ConfirmDestructiveAsync", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!;
        ((Task)method.Invoke(null, new object[] { dialogs, area, subject })!).GetAwaiter().GetResult();
        return dialogs.Last!;
    }

    private static Window Show(UiSession ui, ConfirmRequest request, LocalizationService loc) =>
        ui.ShowOffscreen(() => DialogWindow.Create(request, loc));

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = "en" });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static DependencyObject? FindVisual(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id)
        {
            return root;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FindVisual(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }
}
