// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Threading.Tasks;
using System.IO;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Shell;

// S09 sec 4.1/4.6/4.7 button actions. S08 RED stub: every action throws until GREEN.
public interface IFilePicker
{
    // Returns the chosen path, or null when the user cancelled.
    string? PickFile(string filter);
}

public interface IExternalLauncher
{
    void OpenFolder(string path);
    void OpenUrl(string url);
}

public interface IWindowFactory
{
    void ShowSettingsImport(SettingsImportViewModel vm);
    void ShowWeather();
}

public interface IUpdateCheck
{
    Task CheckNowAsync();
}

public sealed class ShellActions : IShellActions
{
    public const string ProjectUrl = "https://github.com/Horatius80/Open-TURZX-OWM";
    // T944 (A-027): official PawnIO page, same command path as the other About links.
    public const string PawnIoUrl = "https://pawnio.eu";

    private readonly IFilePicker _picker;
    private readonly IExternalLauncher _launcher;
    private readonly IWindowFactory _windows;
    private readonly IUpdateCheck _update;
    private readonly ISettingsImportSource _importSource;
    private readonly string _settingsDir;
    private readonly string _logDir;
    private readonly Func<string, string?> _savePath;
    private readonly Action<string> _notify;
    private readonly IShortcutCreator? _shortcuts;
    private readonly Func<string> _exePath;
    private readonly Func<string> _desktopDir;
    private readonly Action<string, string?> _notice;
    private readonly Func<string> _iconDir;

    public ShellActions(
        IFilePicker picker,
        IExternalLauncher launcher,
        IWindowFactory windows,
        IUpdateCheck update,
        ISettingsImportSource importSource,
        string settingsDir,
        string logDir,
        Func<string, string?>? savePath = null,
        Action<string>? notify = null,
        IShortcutCreator? shortcuts = null,
        Func<string>? exePath = null,
        Func<string>? desktopDir = null,
        Action<string, string?>? notice = null,
        Func<string>? iconDir = null)
    {
        _savePath = savePath ?? DefaultSavePath;
        _notify = notify ?? (_ => { });
        _shortcuts = shortcuts;
        _exePath = exePath ?? (() => Environment.ProcessPath ?? "");
        _desktopDir = desktopDir ?? (() => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        _notice = notice ?? ((_, _) => { });
        _iconDir = iconDir ?? (() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTURZX"));
        _picker = picker;
        _launcher = launcher;
        _windows = windows;
        _update = update;
        _importSource = importSource;
        _settingsDir = settingsDir;
        _logDir = logDir;
    }

    public void ImportOld()
    {
        string? path = _picker.PickFile("Old settings (*.simp)|*.simp|All files (*.*)|*.*");
        if (string.IsNullOrEmpty(path)) return;
        var vm = new SettingsImportViewModel(_importSource);
        vm.Load(path);
        _windows.ShowSettingsImport(vm);
    }

    public void OpenSettingsFolder() => _launcher.OpenFolder(_settingsDir);

    // Sensor helper arrives with S13; nothing to retry yet.
    public void RetryFpsHelper() { }

    public void CheckUpdateNow()
    {
        try { _ = _update.CheckNowAsync(); }
        catch (Exception) { /* update errors are silent (S08 sec 6.2) */ }
    }

    public void OpenLogFolder()
    {
        System.IO.Directory.CreateDirectory(_logDir);
        _launcher.OpenFolder(_logDir);
    }

    public void DownloadLog()
    {
        string? target = _savePath("OpenTURZX-logs.zip");
        if (string.IsNullOrEmpty(target)) return;
        DiagnosticsZip.CreateZip(_logDir, target, _notify);
    }

    private static string? DefaultSavePath(string suggested)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "Zip (*.zip)|*.zip", FileName = suggested };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    // T038: deletes weather-lastgood.json and files under <settingsDir>\cache\ only; reparse points are never followed.
    public void ClearCache()
    {
        try
        {
            if (Directory.Exists(_settingsDir)) File.Delete(Path.Combine(_settingsDir, "weather-lastgood.json"));
            DeleteFilesNoLinks(Path.Combine(_settingsDir, "cache"));
            _notify("set.cache.cleared");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            _notify("set.cache.error");
        }
    }

    private static void DeleteFilesNoLinks(string dir)
    {
        if (!Directory.Exists(dir)) return;
        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) return;
        foreach (string f in Directory.GetFiles(dir)) File.Delete(f);
        foreach (string d in Directory.GetDirectories(dir)) DeleteFilesNoLinks(d);
    }

    // T077: desktop .lnk that starts the editor (--editor); failures are reported, never thrown.
    public void CreateEditorShortcut()
    {
        string exe = _exePath();
        if (_shortcuts == null || string.IsNullOrEmpty(exe)) { _notice("set.editorshortcut.error", null); return; }
        try
        {
            string? iconPath = EnsureEditorIconFile();
            _shortcuts.Create(Path.Combine(_desktopDir(), "OpenTURZX Editor.lnk"), exe, "--editor", Path.GetDirectoryName(exe) ?? "", iconPath);
            _notice("set.editorshortcut.done", null);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Runtime.InteropServices.COMException)
        {
            _notice("set.editorshortcut.error", ex.Message);
        }
    }

    // Returns the editor icon file for the .lnk, or null when none can be provided (the shortcut then keeps the app icon).
    private string? EnsureEditorIconFile()
    {
        string dst = "";
        try
        {
            // Relative pack URI: an absolute one throws until the pack scheme is registered by an Application.
            var info = System.Windows.Application.GetResourceStream(new Uri("/OpenTURZX;component/Assets/editor.ico", UriKind.Relative));
            if (info?.Stream is null) return null;
            using var src = info.Stream;
            string dir = _iconDir();
            Directory.CreateDirectory(dir);
            dst = Path.Combine(dir, "editor.ico");
            using var fs = File.Create(dst);
            src.CopyTo(fs);
            return dst;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // A locked or read-only icon file from an earlier run is still usable.
            return File.Exists(dst) ? dst : null;
        }
    }

    public void OpenWeather() => _windows.ShowWeather();

    public void OpenProjectPage() => _launcher.OpenUrl(ProjectUrl);

    public void OpenVendorThemePack() => _launcher.OpenUrl(SettingsViewModel.VendorThemePackUrl);

    public void OpenPawnIoPage() => _launcher.OpenUrl(PawnIoUrl);
}
