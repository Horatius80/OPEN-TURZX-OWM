// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 P2b RED: no focus stealing (zero-focus rule), message path via IDialogService (S09 Dlg.*),
// recent colours persisted to settings.json display.customColors (S08 4.2, max 16).
// Shares the "Views" collection: UiSession/ThemeThumbnails/Adapters rely on serial execution (UiHarness.cs:11).
[Collection("Views")]
public class StudioP2bRedTests
{
    [Fact]
    public void ShowOwned_offscreen_non_activating_window_is_not_activated_on_Loaded()
    {
        // Dedicated STA thread, NOT the process-wide Application (UiHarness.cs:57): that global
        // Application would leak to every later Views/Shell test and break WPF thread affinity.
        using var ui = UiSession.OnApplicationThread();
        var r = ui.Invoke(() =>
        {
            var w = new Window
            {
                Width = 200, Height = 120, WindowStyle = WindowStyle.None,
                ShowActivated = false, Left = -32000, Top = -32000,
            };
            bool loaded = false;
            int activations = 0;
            w.Loaded += (_, _) => loaded = true;
            w.Activated += (_, _) => activations++;
            try
            {
                DialogHelper.ShowOwned(w, modal: false);
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return (loaded, activations, isActive: w.IsActive);
            }
            finally
            {
                w.Close();
            }
        });
        Assert.True(r.loaded, "Loaded never fired; the no-focus assertion would be vacuous");
        Assert.Equal(0, r.activations);
        Assert.False(r.isActive, "DialogHelper activated a ShowActivated=false dialog on Loaded");
    }

    [Fact]
    public void Editor_source_contains_no_MessageBox_Show()
    {
        var dir = Path.Combine(RepoRoot(), "src", "OpenTurzx.App", "Editor");
        var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"))
            .ToList();
        Assert.NotEmpty(files);
        var hits = files
            .Where(f => File.ReadAllText(f).Contains("MessageBox.Show", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(dir, f))
            .ToList();
        Assert.True(hits.Count == 0, "MessageBox.Show found in: " + string.Join(", ", hits));
    }

    [Fact]
    public async Task DialogHelper_message_path_goes_to_injected_IDialogService()
    {
        var fake = new FakeEditorDialogs { Answer = true };
        var previous = DialogHelper.Dialogs;
        try
        {
            DialogHelper.Dialogs = fake;
            bool ok = await DialogHelper.ConfirmAsync("Discard changes?", "OpenTURZX");
            Assert.Single(fake.Requests);
            Assert.Equal("Discard changes?", fake.Requests[0].Message);
            Assert.True(ok);
        }
        finally
        {
            DialogHelper.Dialogs = previous;
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private sealed class FakeEditorDialogs : IDialogService
    {
        public List<ConfirmRequest> Requests { get; } = new();
        public bool Answer { get; init; }

        public Task<bool> ConfirmAsync(ConfirmRequest request)
        {
            Requests.Add(request);
            return Task.FromResult(Answer);
        }
    }
}
