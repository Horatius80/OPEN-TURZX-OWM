// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App.Shell;

// S19 1: ILibraryFolders over Core (LibraryFolders, ThemeLibrary copy/switch, AutoImporter). The old root is never modified.
internal sealed class LibraryFolderService : ILibraryFolders
{
    private readonly ThemeLibrary _lib;
    private readonly SettingsStore _store;
    private readonly IManufacturerThemeLocator _locator;
    private readonly IThemeFilePicker _picker;
    private readonly Func<Task<LibraryCopyChoice>> _ask;
    private readonly Action _rebuild;
    private readonly object _io; // SettingsStoreAdapter lock: one writer for settings.json

    public LibraryFolderService(ThemeLibrary lib, SettingsStore store, IManufacturerThemeLocator locator, IThemeFilePicker picker,
        Func<Task<LibraryCopyChoice>> ask, Action rebuild, string appPath, string appdataPath, object? ioLock = null)
    {
        _io = ioLock ?? new object();
        (_lib, _store, _locator, _picker, _ask, _rebuild, AppPath, AppdataPath) = (lib, store, locator, picker, ask, rebuild, appPath, appdataPath);
    }

    public string AppPath { get; }
    public string AppdataPath { get; }
    public bool HasEntries => _lib.ThemeIds().Count > 0;
    public event Action<string>? RootChanged;

    public LibraryMode Derive(string? libraryDir) =>
        (LibraryMode)(int)LibraryFolders.Derive(libraryDir, AppPath, AppdataPath);

    public string? Validate(string path, bool mustExist) => LibraryFolders.Validate(path, mustExist, _lib.Root, _locator.Find()).ErrorKey;

    public string? PickFolder() => _picker.PickImportFolder();

    public Task<LibraryCopyChoice> AskCopyAsync() => _ask();

    public void Switch(string newRoot, bool copy)
    {
        if (copy) _lib.CopyContentsTo(newRoot);
        _lib.SwitchRoot(newRoot);
        RootChanged?.Invoke(_lib.Root);
        _rebuild();
    }

    public async Task<int> ImportAgainAsync()
    {
        try
        {
            lock (_io) _store.Model.Set("themes.autoImportDone", false);
            AutoImportResult? r = await AutoImporter.RunOnceAsync(_store, _lib, _locator, default, _io);
            lock (_io) _store.Save();
            _rebuild();
            return r?.Imported ?? 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }
}
