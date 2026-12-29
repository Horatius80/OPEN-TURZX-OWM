// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Text.Json;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 sec 6.1 (Thm.Duplicate, Thm.Export, Thm.Item.N.Like, Thm.Filter.Likes), 6.2 (Imp.Start, Imp.Conflict),
// acceptance A20. S08 4.2 (themes.likes), 5.2 (import sources, executable reject), 5.3 (export/duplicate).
// Fakes only: library, file picker, dialog service, settings store. No UI, no filesystem.
public class ThemeLibraryCommandsTests
{
    private const string LikesKey = "themes.likes";

    [Fact]
    public async Task Duplicate_CallsLibraryOnce_ListRefreshed_NewItemSelected()
    {
        var lib = new FakeCommandLibrary("Alpha", "Beta");
        var vm = NewVm(lib, new FakeCommandPicker(), new FakeDialogService(), new FakeAppSettingsStore());

        int newIndex = await vm.DuplicateAsync(0);

        Assert.Equal(new[] { "Alpha" }, lib.DuplicateCalls);
        Assert.Contains("Alpha (copy)", vm.Names);
        Assert.Equal(2, newIndex);
        Assert.Equal(newIndex, vm.SelectedIndex);
        Assert.Equal("Alpha (copy)", vm.Names[vm.SelectedIndex]);
    }

    [Fact]
    public async Task Export_SavePickerCancelled_ExportsNothing()
    {
        var lib = new FakeCommandLibrary("Alpha");
        var picker = new FakeCommandPicker { ExportTarget = null };
        var vm = NewVm(lib, picker, new FakeDialogService(), new FakeAppSettingsStore());

        ThemeExportResult result = await vm.ExportAsync(0);

        Assert.False(result.Exported);
        Assert.Empty(lib.OpenExports);
        Assert.Empty(lib.TurthemeExports);
    }

    [Fact]
    public async Task Export_OpenFormatPath_CallsExportOpenFormat()
    {
        var lib = new FakeCommandLibrary("Alpha");
        var picker = new FakeCommandPicker
        {
            ExportTarget = new ThemeExportTarget(@"X:\out\alpha.openturzx", ThemeExportFormat.OpenZip, null),
        };
        var vm = NewVm(lib, picker, new FakeDialogService(), new FakeAppSettingsStore());

        ThemeExportResult result = await vm.ExportAsync(0);

        Assert.True(result.Exported);
        Assert.Equal(new[] { ("Alpha", @"X:\out\alpha.openturzx") }, lib.OpenExports);
        Assert.Empty(lib.TurthemeExports);
    }

    [Fact]
    public async Task Export_TurthemePath_CallsExportTurthemeWithVersion_SurfacesLossWarnings()
    {
        var lib = new FakeCommandLibrary("Alpha") { TurthemeWarnings = new[] { "Animated layer flattened to poster" } };
        var picker = new FakeCommandPicker
        {
            ExportTarget = new ThemeExportTarget(@"X:\out\alpha.turtheme", ThemeExportFormat.Turtheme, "v2"),
        };
        var vm = NewVm(lib, picker, new FakeDialogService(), new FakeAppSettingsStore());

        ThemeExportResult result = await vm.ExportAsync(0);

        Assert.True(result.Exported);
        Assert.Equal(new[] { ("Alpha", @"X:\out\alpha.turtheme", "v2") }, lib.TurthemeExports);
        Assert.NotEmpty(result.Warnings);
        Assert.All(result.Warnings, w => Assert.False(string.IsNullOrWhiteSpace(w)));
    }

    [Fact]
    public async Task Import_ExeRejectedWithError_OthersImported_SummaryCounts()
    {
        var lib = new FakeCommandLibrary();
        var picker = new FakeCommandPicker
        {
            ImportFiles = new[] { @"X:\in\a.turtheme", @"X:\in\b.zip", @"X:\in\c.exe" },
        };
        var dialogs = new FakeDialogService();
        var vm = NewVm(lib, picker, dialogs, new FakeAppSettingsStore());

        ThemeImportSummary summary = await vm.ImportAsync();

        Assert.Equal(2, summary.Imported);
        Assert.Equal(0, summary.Skipped);
        Assert.Single(summary.Errors);
        Assert.Contains("c.exe", summary.Errors[0]);
        Assert.False(string.IsNullOrWhiteSpace(summary.Errors[0]));
        Assert.Equal(new[] { @"X:\in\a.turtheme", @"X:\in\b.zip" }, lib.ImportedPaths);
        Assert.DoesNotContain(@"X:\in\c.exe", lib.ImportedPaths);
        Assert.Empty(dialogs.Requests);
    }

    [Fact]
    public async Task Import_DuplicateAsked_ViaDialog_DefaultCancelSkips()
    {
        var lib = new FakeCommandLibrary { DuplicatePaths = new[] { @"X:\in\a.turtheme" } };
        var picker = new FakeCommandPicker { ImportFiles = new[] { @"X:\in\a.turtheme" } };
        var dialogs = new FakeDialogService { Answer = false };
        var vm = NewVm(lib, picker, dialogs, new FakeAppSettingsStore());

        ThemeImportSummary summary = await vm.ImportAsync();

        Assert.Single(dialogs.Requests);
        Assert.Equal("Dlg.Confirm", dialogs.Requests[0].DialogId);
        Assert.Equal(DialogButton.Cancel, dialogs.Requests[0].DefaultButton);
        Assert.Equal(0, summary.Imported);
        Assert.Equal(1, summary.Skipped);
        Assert.Empty(lib.CopyImportPaths);
    }

    // S09 6.2 Imp.Folder (S08 5.2 c): cancelled picker imports nothing.
    [Fact]
    public async Task ImportFolder_PickerCancelled_ImportsNothing()
    {
        var lib = new FakeCommandLibrary();
        var picker = new FakeCommandPicker { ImportFolder = null };
        var dialogs = new FakeDialogService();
        var vm = NewVm(lib, picker, dialogs, new FakeAppSettingsStore());

        ThemeImportSummary summary = await vm.ImportFolderAsync();

        Assert.Equal(0, summary.Imported);
        Assert.Equal(0, summary.Skipped);
        Assert.Empty(summary.Errors);
        Assert.Empty(lib.ImportedPaths);
        Assert.Empty(dialogs.Requests);
    }

    // S09 6.2 Imp.Folder: picked folder goes to library ImportFile exactly once; summary counts the outcome.
    [Fact]
    public async Task ImportFolder_FolderPicked_ImportFileCalledOnce_SummaryCountsImported()
    {
        var lib = new FakeCommandLibrary();
        var picker = new FakeCommandPicker { ImportFolder = @"D:	hemes" };
        var dialogs = new FakeDialogService();
        var vm = NewVm(lib, picker, dialogs, new FakeAppSettingsStore());

        ThemeImportSummary summary = await vm.ImportFolderAsync();

        Assert.Equal(new[] { @"D:	hemes" }, lib.ImportedPaths);
        Assert.Equal(1, summary.Imported);
        Assert.Equal(0, summary.Skipped);
        Assert.Empty(summary.Errors);
        Assert.Empty(dialogs.Requests);
    }

    // S09 6.2 Imp.Conflict applies to folders too: duplicate asks Dlg.Confirm; default Cancel skips, Yes imports as copy.
    [Fact]
    public async Task ImportFolder_Duplicate_DialogAsked_CancelSkips_YesImportsAsCopy()
    {
        var lib = new FakeCommandLibrary { DuplicatePaths = new[] { @"D:	hemes" } };
        var picker = new FakeCommandPicker { ImportFolder = @"D:	hemes" };

        var cancelDialogs = new FakeDialogService { Answer = false };
        var skipVm = NewVm(lib, picker, cancelDialogs, new FakeAppSettingsStore());
        ThemeImportSummary skipped = await skipVm.ImportFolderAsync();

        Assert.Single(cancelDialogs.Requests);
        Assert.Equal("Dlg.Confirm", cancelDialogs.Requests[0].DialogId);
        Assert.Equal(DialogButton.Cancel, cancelDialogs.Requests[0].DefaultButton);
        Assert.Equal(0, skipped.Imported);
        Assert.Equal(1, skipped.Skipped);
        Assert.Empty(lib.CopyImportPaths);

        var yesDialogs = new FakeDialogService { Answer = true };
        var copyVm = NewVm(lib, picker, yesDialogs, new FakeAppSettingsStore());
        ThemeImportSummary copied = await copyVm.ImportFolderAsync();

        Assert.Single(yesDialogs.Requests);
        Assert.Equal(new[] { @"D:	hemes" }, lib.CopyImportPaths);
        Assert.Equal(1, copied.Imported);
        Assert.Equal(0, copied.Skipped);
    }

    private static ThemeLibraryViewModel NewVm(
        FakeCommandLibrary lib, FakeCommandPicker picker, FakeDialogService dialogs, FakeAppSettingsStore settings) =>
        new(new FakeDeviceSource(), lib, dialogs, settings, picker);
}

internal sealed class FakeCommandLibrary : IThemeLibrary
{
    private readonly List<string> _themes;

    public FakeCommandLibrary(params string[] themes)
    {
        _themes = themes.ToList();
    }

    public IReadOnlyList<string> Themes => _themes;
    public IReadOnlyList<string>? TurthemeWarnings { get; init; }
    public IReadOnlyList<string> DuplicatePaths { get; init; } = Array.Empty<string>();

    public List<string> DuplicateCalls { get; } = new();
    public List<(string Name, string Dest)> OpenExports { get; } = new();
    public List<(string Name, string Dest, string Version)> TurthemeExports { get; } = new();
    public List<string> ImportedPaths { get; } = new();
    public List<string> CopyImportPaths { get; } = new();

    public bool Delete(string name) => _themes.Remove(name);

    public string Duplicate(string name)
    {
        DuplicateCalls.Add(name);
        string copy = name + " (copy)";
        _themes.Add(copy);
        return copy;
    }

    public void ExportOpenFormat(string name, string destPath) => OpenExports.Add((name, destPath));

    public IReadOnlyList<string> ExportTurtheme(string name, string destPath, string version)
    {
        TurthemeExports.Add((name, destPath, version));
        return TurthemeWarnings ?? Array.Empty<string>();
    }

    public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy)
    {
        if (policy == DuplicatePolicy.ImportAsCopy) CopyImportPaths.Add(path);
        ImportedPaths.Add(path);
        if (policy == DuplicatePolicy.Skip && DuplicatePaths.Contains(path))
            return new ThemeImportOutcome(ThemeImportStatus.Duplicate, null);
        return new ThemeImportOutcome(ThemeImportStatus.Imported, null);
    }
}

internal sealed class FakeCommandPicker : IThemeFilePicker
{
    public IReadOnlyList<string> ImportFiles { get; set; } = Array.Empty<string>();
    public ThemeExportTarget? ExportTarget { get; set; }
    public string? ImportFolder { get; set; }

    public IReadOnlyList<string> PickImportFiles() => ImportFiles;

    public string? PickImportFolder() => ImportFolder;

    public ThemeExportTarget? PickExportTarget(string themeName) => ExportTarget;
}
