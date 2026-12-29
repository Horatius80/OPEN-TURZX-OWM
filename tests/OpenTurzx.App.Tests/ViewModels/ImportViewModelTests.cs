// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 sec 6.2 Imp (F26), acceptance A20. VM-level RED tests; View tests come later.
public class ImportViewModelTests
{
    [Fact]
    public void A20_AddFiles_RejectsExe_WithErrorText_AndAddsNoItem()
    {
        var vm = new ImportViewModel(new FakeImportLibrary());

        vm.AddFiles(new[] { "C:/in/malware.exe", "C:/in/good.turtheme" });

        Assert.Equal(new[] { "C:/in/good.turtheme" }, vm.Items.Select(i => i.Path));
        Assert.Single(vm.Errors);
        Assert.Contains("malware.exe", vm.Errors[0]);
    }

    [Fact]
    public void A20_AddFiles_DuplicateInLibrary_IsFlaggedAsConflict()
    {
        var library = new FakeImportLibrary { Duplicates = { "C:/in/dup.turtheme" } };
        var vm = new ImportViewModel(library);

        vm.AddFiles(new[] { "C:/in/dup.turtheme", "C:/in/new.turtheme" });

        Assert.Equal(2, vm.Items.Count);
        Assert.True(vm.Items[0].Conflict);
        Assert.False(vm.Items[1].Conflict);
        Assert.Empty(library.Imported);
    }

    [Fact]
    public async Task A20_StartAsync_ImportsInOrder_AndProgressReaches100()
    {
        var library = new FakeImportLibrary();
        var vm = new ImportViewModel(library);
        var progress = new List<int>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ImportViewModel.Progress)) progress.Add(vm.Progress);
        };
        vm.AddFiles(new[] { "C:/in/a.turtheme", "C:/in/b.turtheme", "C:/in/c.turtheme" });

        await vm.StartAsync();

        Assert.Equal(new[] { "C:/in/a.turtheme", "C:/in/b.turtheme", "C:/in/c.turtheme" }, library.Imported);
        Assert.NotEmpty(progress);
        Assert.Equal(100, vm.Progress);
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.OrderBy(p => p).ToList(), progress);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task A20_Cancel_AfterFirstItem_ImportsExactlyOne_AndStopsRunning()
    {
        var library = new FakeImportLibrary();
        var vm = new ImportViewModel(library);
        library.OnImport = _ => vm.Cancel();
        vm.AddFiles(new[] { "C:/in/a.turtheme", "C:/in/b.turtheme", "C:/in/c.turtheme" });

        await vm.StartAsync();

        Assert.Equal(new[] { "C:/in/a.turtheme" }, library.Imported);
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public async Task A20_Summary_ListsPerFileWarningsAndErrors()
    {
        var library = new FakeImportLibrary();
        library.Outcomes["C:/in/a.turtheme"] = new ThemeImportOutcome(
            ThemeImportStatus.Imported, null, new[] { "S05 warn: fps cap clamped" });
        library.Outcomes["C:/in/b.turtheme"] = new ThemeImportOutcome(
            ThemeImportStatus.Failed, "bad archive entry", null);
        var vm = new ImportViewModel(library);
        vm.AddFiles(new[] { "C:/in/a.turtheme", "C:/in/b.turtheme" });

        await vm.StartAsync();

        Assert.NotEmpty(vm.Summary);
        Assert.Contains(vm.Summary, line => line.Contains("S05 warn: fps cap clamped"));
        Assert.Contains(vm.Summary, line => line.Contains("bad archive entry"));
    }

    [Fact]
    public async Task A20_ConflictDefaultPolicy_IsSkip()
    {
        var library = new FakeImportLibrary
        {
            Duplicates = { "C:/in/dup.turtheme" },
            Outcomes = { ["C:/in/dup.turtheme"] = new ThemeImportOutcome(ThemeImportStatus.Duplicate, null, null) },
        };
        var vm = new ImportViewModel(library);
        vm.AddFiles(new[] { "C:/in/dup.turtheme" });

        await vm.StartAsync();

        Assert.Equal(new[] { DuplicatePolicy.Skip }, library.Policies);
    }

    [Fact]
    public void A20_CanStart_IsFalse_WhenNoItems_AndTrueAfterAddFiles()
    {
        var vm = new ImportViewModel(new FakeImportLibrary());

        Assert.False(vm.CanStart);

        vm.AddFiles(new[] { "C:/in/a.turtheme" });

        Assert.True(vm.CanStart);
    }

    // Fake library: records every call so tests can assert order, policy and count.
    private sealed class FakeImportLibrary : IImportLibrary
    {
        public HashSet<string> Duplicates { get; } = new();
        public Dictionary<string, ThemeImportOutcome> Outcomes { get; } = new();
        public List<string> Imported { get; } = new();
        public List<DuplicatePolicy> Policies { get; } = new();
        public System.Action<string>? OnImport { get; set; }

        public bool IsDuplicate(string path) => Duplicates.Contains(path);

        public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy)
        {
            Imported.Add(path);
            Policies.Add(policy);
            OnImport?.Invoke(path);
            return Outcomes.TryGetValue(path, out var outcome)
                ? outcome
                : new ThemeImportOutcome(ThemeImportStatus.Imported, null, null);
        }
    }
}
