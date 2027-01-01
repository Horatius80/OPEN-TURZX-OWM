// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using OpenTurzx.Editor;

namespace OpenTurzx.App.Views;

// S11 E5 seam (ED6): opens a non-modal EditorWindow with its own taskbar button and no owner.
// user decision 2026-12-26: only one editor window; a further open replaces it in place.
// the EditorDocument comes from the factories so tests can inject it.
public sealed class EditorWindowOpener : IEditorWindowOpener
{
    private readonly List<EditorWindow> _windows = new();
    private LocalizationService? _loc;
    private IAppSettingsStore? _settingsStore;
    private bool _recoveryOffered;

    public EditorWindowOpener(Func<Window?> owner, Func<string, EditorDocument> openTheme,
        Func<EditorDocument> newDocument, IDialogService dialogs, LocalizationService? loc = null)
    {
        Owner = owner;
        OpenThemeDocument = openTheme;
        NewDocument = newDocument;
        Dialogs = dialogs;
        _loc = loc;
    }

    // Test seam: placement hook run right before Show(); null in production.
    public Action<Window>? BeforeShow { get; init; }

    // Test seam: maps the carried state applied after Show() (identity by default); Maximized cannot be shown with ShowActivated=false.
    public Func<WindowState, WindowState>? CarriedStateFilter { get; init; }

    // State requested for the last replacing window, set before BeforeShow.
    public WindowState? LastCarriedState { get; private set; }

    public string? RecoveryFolder { get; set; }

    // Test seam: overrides the modal recovery prompt; production shows DialogWindows.AskEditorRecovery.
    public Func<string, DateTimeOffset, bool>? RecoveryPrompt { get; init; }

    public bool OfferStartupRecovery()
    {
        if (_recoveryOffered) return false;
        _recoveryOffered = true;
        if (string.IsNullOrEmpty(RecoveryFolder)) return false;
        var autosave = new AutosaveService(new DiskEditorFileSystem(), new SystemEditorClock(), RecoveryFolder);
        var entries = autosave.ListRecovery();
        if (entries.Count == 0) return false;
        var entry = entries[^1];
        var loc = _loc ?? ShellModel.LoadShipped();
        var restore = RecoveryPrompt?.Invoke(entry.ThemeName, entry.SavedAt)
            ?? (loc is not null && OpenTurzx.App.Dialogs.DialogWindow.AskEditorRecovery(loc, entry.ThemeName, entry.SavedAt));
        if (!restore)
        {
            autosave.DiscardEntry(entry);
            return false;
        }
        var doc = autosave.Restore(entry);
        autosave.DiscardEntry(entry);
        if (doc is null) return false;
        doc.History.MarkUnsaved();
        Show(doc, null);
        return true;
    }

    public Func<Window?> Owner { get; }

    public Func<string, EditorDocument> OpenThemeDocument { get; }

    public Func<EditorDocument> NewDocument { get; }

    public IDialogService Dialogs { get; }

    // S15 6.8 production hooks, copied onto each window (null = feature inert).
    // T1069: setting the store also makes later editors follow its language; CloseAll (app exit) unsubscribes.
    public IAppSettingsStore? SettingsStore
    {
        get => _settingsStore;
        set
        {
            _settingsStore = value;
            Shell.SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
            if (value is Shell.SettingsStoreAdapter) Shell.SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
        }
    }

    public Shell.IOsThemeSource? OsThemeSource { get; set; }

    public Action? ThemeChanged { get; set; }

    public OpenTurzx.Core.Logging.RollingLog? AppLog { get; set; }
    public Func<OpenTurzx.Core.Telemetry.NetUnitMode> NetUnitSource { get; set; } = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
    public Func<IReadOnlyList<string>>? DiskNamesSource { get; set; }

    public Func<IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.ExtraSensor>>? ExtraSensorsSource { get; set; }
    public Func<string, string?>? ExtraSensorValueLookup { get; set; }
    public Func<IReadOnlySet<string>?>? SupportedHardwareKeysSource { get; set; }

    public Action? SettingsRequested { get; set; }

    public Func<(string Name, int Width, int Height)?>? TargetDisplayLookup { get; set; }

    public IReadOnlyList<EditorWindow> Windows => _windows;

    // Replace in place raises neither.
    public event Action<EditorWindow>? FirstOpened;

    public event Action<EditorWindow>? LastClosed;

    public void CloseAll()
    {
        Shell.SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
        foreach (var w in _windows.ToArray()) w.ForceClose();
    }

    public bool HasOpenEditors => _windows.Count > 0;

    public bool RequestCloseAll()
    {
        foreach (var w in _windows.ToArray())
        {
            if (!w.RequestClose()) return false;
        }
        return true;
    }

    // Open editors relabel themselves; this only covers editors opened later.
    internal void ApplyLanguage(LocalizationService loc) => _loc = loc;

    private void OnLanguageChanged(Shell.SettingsStoreAdapter sender, LocalizationService loc)
    {
        if (sender == _settingsStore) ApplyLanguage(loc);
    }

    public void OpenTheme(string themeKey)
    {
        var existing = _windows.FirstOrDefault(w => string.Equals(w.ThemeKey, themeKey, StringComparison.Ordinal));
        if (existing is not null) { existing.BringToFront(); return; }
        Open(() => OpenThemeDocument(themeKey), themeKey);
    }

    public void OpenNew() => Open(NewDocument, null);

    public void OpenNew(string name, int width, int height, string backgroundHex) =>
        Open(() => Prepare(name, width, height, backgroundHex), null);

    // Opens an already built document (import, recovery) as a new unsaved document.
    public void OpenDocument(EditorDocument document) => Open(() => document, null);

    // T802: after a theme Restore the replacement window keeps the original theme file path.
    public void OpenRestoredDocument(EditorDocument document, string? themePath) => Open(() => document, themePath);

    // The document is loaded before the question, so a load error leaves the current editor untouched.
    private void Open(Func<EditorDocument> load, string? themeKey)
    {
        if (_windows.LastOrDefault() is not { } current) { if (OfferStartupRecovery()) return; Show(load(), themeKey); return; }
        current.BringToFront();
        if (current.HasModalDialogOpen()) return;
        var document = load();
        if (!current.ConfirmUnsaved()) return;
        Show(document, themeKey, current);
        current.CloseReplaced();
    }

    private EditorDocument Prepare(string name, int width, int height, string backgroundHex)
    {
        var doc = NewDocument();
        doc.Model.Name = name;
        doc.Model.Canvas.Width = width;
        doc.Model.Canvas.Height = height;
        doc.Model.Background = backgroundHex;
        return doc;
    }

    // T46/T92: File.New / File.Open replace the requesting editor: the fresh window takes over its geometry and state before it is shown (the caller closes the old one).
    private static WindowState Carry(EditorWindow old, EditorWindow fresh)
    {
        var b = old.WindowState == WindowState.Normal ? new Rect(old.Left, old.Top, old.Width, old.Height) : old.RestoreBounds;
        fresh.Left = b.Left; fresh.Top = b.Top; fresh.Width = b.Width; fresh.Height = b.Height;
        return old.WindowState;
    }

    // Centred on the main window when it is shown normally, else on the screen.
    private void Place(EditorWindow window)
    {
        if (Owner() is { IsVisible: true, WindowState: WindowState.Normal } main)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = main.Left + (main.ActualWidth - window.Width) / 2;
            window.Top = main.Top + (main.ActualHeight - window.Height) / 2;
        }
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private EditorWindow Show(EditorDocument document, string? themeKey, EditorWindow? replaces = null)
    {
        EditorWindow? window = null;
        var loc = _loc ?? ShellModel.LoadShipped();
        // Missing key -> null, so DialogHelper falls back to en.json (Get marks it "[!key]").
        if (loc is not null)
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = key =>
                loc.Get(key) is var text && text != "[!" + key + "]" ? text : null!;
        window = new EditorWindow(document, themeKey)
        {
            Loc = loc,
            Dialogs = Dialogs,
            NewRequested = (name, w, h, bg, msg) => Show(Prepare(name, w, h, bg), null, window).ShowMessage(msg),
            ReplaceRequested = (doc, msg) => Show(doc, null, window).ShowMessage(msg),
            LibraryThemeRequested = OpenTheme,
            // The requesting window already asked. After a theme restore it closes itself; after recovery (no path) it is closed here.
            DocumentRequested = (doc, path) => { Show(doc, path, window); if (path is null) window!.CloseReplaced(); },
            SettingsStore = SettingsStore,
            OsThemeSource = OsThemeSource,
            ThemeChanged = ThemeChanged,
            AppLog = AppLog,
            NetUnitSource = NetUnitSource,
            DiskNamesSource = DiskNamesSource,
            ExtraSensorsSource = ExtraSensorsSource,
            ExtraSensorValueLookup = ExtraSensorValueLookup,
            SupportedHardwareKeysSource = SupportedHardwareKeysSource,
            TargetDisplay = TargetDisplayLookup?.Invoke(),
        };
        if (SettingsRequested is { } sr) window.SettingsRequested += sr;
        window.ApplyText();
        window.ShowInTaskbar = true;
        window.ShowActivated = true; // unowned: without activation it would open behind the main window
        _windows.Add(window);
        window.Closed += (_, _) => { if (_windows.Remove(window) && _windows.Count == 0) LastClosed?.Invoke(window); };
        WindowState? carried = null;
        if (replaces is not null)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            carried = Carry(replaces, window);
            LastCarriedState = carried;
        }
        else Place(window);
        BeforeShow?.Invoke(window);
        window.Show();
        if (carried is { } c) window.WindowState = CarriedStateFilter?.Invoke(c) ?? c;
        if (replaces is null && _windows.Count == 1) FirstOpened?.Invoke(window);
        return window;
    }
}
