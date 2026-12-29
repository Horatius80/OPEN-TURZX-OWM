// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using OpenTurzx.App.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.App.Shell;

// S09 6.2: IImportLibrary over LibraryThemeSource. Duplicate = SHA-256 of the source file matches a stored content.sha256.
internal sealed class LibraryImportAdapter : IImportLibrary
{
    private readonly LibraryThemeSource _source;
    private readonly Action<string>? _imported;

    public LibraryImportAdapter(LibraryThemeSource source, Action<string>? imported = null)
    {
        _source = source;
        _imported = imported;
    }

    // T902: called off the UI thread after an import; everything window-related runs on the dispatcher.
    internal static Action<string> FontCheck(Func<MainWindow?> window) => id =>
        window()?.Dispatcher.BeginInvoke(() =>
        {
            if (window() is not { ThemesRoot: { } root } main) return;
            OpenThemeDocument theme;
            try
            {
                theme = OpenThemeLoader.LoadFolder(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(root, id));
            }
            catch (Exception ex) when (ex is OpenThemeLoadException
                or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                main.AppLog?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "fonts", $"Theme '{id}' not checked for fonts: {ex.Message}");
                return;
            }

            main.CheckThemeFonts(id, theme, false);
        });

    public bool IsDuplicate(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            return _source.HasContentHash(hash);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy)
    {
        var before = _source.Themes;
        var outcome = _source.ImportFile(path, policy);
        if (outcome.Status == ThemeImportStatus.Imported)
        {
            foreach (var id in _source.Themes.Except(before, StringComparer.Ordinal)) _imported?.Invoke(id);
        }

        return outcome;
    }
}

// S09 Thm.Import seam: shows a fresh Imp window (non-modal, owner = main window when visible).
internal sealed class ImportWindowOpener : IImportWindowOpener
{
    private LocalizationService _loc;
    private readonly IThemeFilePicker _picker;
    private readonly IImportLibrary _library;
    private readonly Func<System.Windows.Window?> _owner;

    public ImportWindowOpener(LocalizationService loc, IThemeFilePicker picker, IImportLibrary library, Func<System.Windows.Window?> owner)
    {
        _loc = loc;
        _picker = picker;
        _library = library;
        _owner = owner;
        SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
    }

    internal void Detach() => SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;

    private void OnLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc) => _loc = loc;

    public void ShowImport() => UiThread.Run(() =>
    {
        var w = new ImportWindow(new ImportViewModel(_library), _loc, _picker);
        OpenTurzx.App.Dialogs.ModalOwnerLock.Attach(w, _owner());
        w.Show();
    });
}
