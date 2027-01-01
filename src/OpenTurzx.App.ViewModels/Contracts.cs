// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.App.ViewModels;

public enum DeviceConnectionState { Connected, Connecting, Off, Reconnecting, Busy, Disconnected }

// S20 sec 2: device-reported storage totals in bytes (SD total 0 = no card) and the panel/ROM handshake text.
public sealed record DeviceStorage(long InternalTotal, long InternalUsed, long SdTotal, long SdUsed, string RomText, long? InternalFree = null, long? SdFree = null);

public sealed record DeviceInfo(string Id, string Name, DeviceConnectionState State, int Rotation, DeviceStorage? Storage = null, string? Code = null, string? PanelName = null, bool IsDesktopCapable = false, bool IsDesktopMode = false);

public interface IDeviceSource
{
    IReadOnlyList<DeviceInfo> Devices { get; }
    event EventHandler? Changed;
    bool Forget(string id);

    // S01 A7: companion-only (CA88 present, display absent) for 60 s.
    bool CompanionOnly => false;
}

public interface IAppSettingsStore
{
    string? Read(string key);
    void Write(string key, string value);
    int WriteCount { get; }
    bool SaveIfPending() => true; // false: pending changes are not on disk
}

public enum FpsState { Running, Idle, Off, NeedsElevation, HelperUnavailable, Error }

public interface IFpsStatusSource
{
    FpsState State { get; }
    event EventHandler? Changed;
}

public enum WeatherState { NoKey, NoLocation, InvalidKey, RateLimited, Offline, BadResponse, Stale, Ok }

public interface IWeatherStateSource
{
    WeatherState State { get; }
    event EventHandler? Changed;
}

public enum DialogButton { Ok, Cancel }

public sealed record ConfirmRequest(string DialogId, string Title, string Message, DialogButton DefaultButton, string? OkLabelKey = null, string? CancelLabelKey = null);

public interface IAppRestarter
{
    Task RestartAsync();
}

public interface IDialogService
{
    Task<bool> ConfirmAsync(ConfirmRequest request);
}

public enum ElevationOutcome { Granted, Declined }

// S19 1: library folder mode, copy prompt answer and the seam to Core (ThemeLibrary, LibraryFolders, auto-import).
public enum LibraryMode { App, Appdata, Custom }

public enum LibraryCopyChoice { Copy, Empty, Cancel }

public interface ILibraryFolders
{
    string AppPath { get; }
    string AppdataPath { get; }
    LibraryMode Derive(string? libraryDir);
    // Error key (e.g. "set.error.libdir") or null when the folder is usable (created if missing unless mustExist, probe write).
    string? Validate(string path, bool mustExist);
    // True when the current root holds at least one theme (decides whether the copy prompt is shown).
    bool HasEntries { get; }
    // Null = cancelled.
    string? PickFolder();
    Task<LibraryCopyChoice> AskCopyAsync();
    // Optionally copies the old root into newRoot (never deletes), then reloads the library from newRoot.
    void Switch(string newRoot, bool copy);
    // Re-runs the manufacturer import ignoring the run-once flag; returns the number imported.
    Task<int> ImportAgainAsync();
}

public interface ISensorHelperLauncher
{
    Task<ElevationOutcome> RequestElevationAsync();
    void MarkExplicitEnable() { }
}

public interface IThemeLibrary
{
    IReadOnlyList<string> Themes { get; }

    // S09 sec 6.1/6.2, S08 sec 5.2-5.3. String parameters are opaque theme KEYS (Core theme id in the App adapter).
    string DisplayName(string key) => key;
    string Duplicate(string name) => throw new NotImplementedException("S09 Thm.Duplicate: default");
    void ExportOpenFormat(string name, string destPath) => throw new NotImplementedException("S09 Thm.Export open zip: default");
    IReadOnlyList<string> ExportTurtheme(string name, string destPath, string version) => throw new NotImplementedException("S09 Thm.Export turtheme: default");
    ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy) => throw new NotImplementedException("S09 Imp: default");
}

public enum DuplicatePolicy { Skip, ImportAsCopy }

public enum ThemeImportStatus { Imported, Duplicate, Failed }

public sealed record ThemeImportOutcome(ThemeImportStatus Status, string? Error, IReadOnlyList<string>? Warnings = null);

public enum ThemeExportFormat { OpenZip, Turtheme }

public sealed record ThemeExportTarget(string Path, ThemeExportFormat Format, string? Version);

public sealed record ThemeExportResult(bool Exported, IReadOnlyList<string> Warnings);

public sealed record ThemeImportSummary(int Imported, int Skipped, IReadOnlyList<string> Errors);

// S09 6.1/6.2 file seam for the ViewModel (ViewModels cannot reference App.Shell.IFilePicker).
public interface IThemeFilePicker
{
    // Empty list = cancelled.
    IReadOnlyList<string> PickImportFiles();
    // Null = cancelled.
    ThemeExportTarget? PickExportTarget(string themeName);
    // S09 6.2 Imp.Folder (S08 5.2 c): manufacturer theme folder. Null = cancelled.
    string? PickImportFolder();
}

public sealed record InputResult(bool Accepted, string? ErrorKey);

// S09 sec 4 button actions (ImportOld, OpenFolder, Fps.Retry, Update.CheckNow, Logging.OpenFolder, Weather.Open).
public interface IShellActions
{
    void ImportOld();
    void OpenSettingsFolder();
    void RetryFpsHelper();
    void CheckUpdateNow();
    void OpenLogFolder();
    void OpenWeather();
    void OpenProjectPage();
    // S21 sec 7: default no-op so existing implementers keep compiling.
    void DownloadLog() { }
    // T038: default no-op so existing implementers keep compiling.
    void ClearCache() { }
    // T077: default no-op so existing implementers keep compiling.
    void CreateEditorShortcut() { }
    // T688: default no-op so existing implementers keep compiling.
    void OpenVendorThemePack() { }
    // T944: default no-op so existing implementers keep compiling.
    void OpenPawnIoPage() { }
}

/// <summary>S21 sec 1: telemetry entries for one sensor-row combo (Auto is added by the VM).</summary>
public interface ISensorOptionsSource
{
    IReadOnlyList<string> Entries(string controlId);
}

/// <summary>T269: live rpm for one fan sensor; null = unknown. ViewModels cannot reference Core, so the
/// production adapter wraps IFanSensors.Current (App.Shell). Read-only snapshot, no event; the view polls.</summary>
public interface IFanRpmSource
{
    int? Rpm(string sensorId);
    FanStatus? Status { get; }   // null = not provided (legacy seam); other values = hint state for the popup
}

public sealed record AutostartApplyResult(bool Succeeded, string? Reason)
{
    public static AutostartApplyResult Success => new(true, null);
    public static AutostartApplyResult Failure(string reason) => new(false, reason);
}

// S08 sec 3.2: autostart toggle/delay applied immediately (create/delete run key).
public interface IAutostartController
{
    AutostartApplyResult Apply(bool enabled, int delaySec);
}

// RED seam (S07 sec 3): Wx saves go through this; the production adapter wraps WeatherStorage (DPAPI-protected key).
public interface IWeatherSettingsSink
{
    void SaveKey(string apiKey);
    string LoadKey() => string.Empty;
    bool HasKey => false;
    void SaveSettings(string apiKey, string units, double lat, double lon, string label);
    int RefreshMinutes => 30;
    void SaveRefreshMinutes(int minutes) { }
    string SavedCityLabel => string.Empty;
    string TextMode => "short";
    void SaveTextMode(string mode) { }
}

public enum CitySearchStatus { Found, NotFound, NoApiKey, Offline }

public sealed record CityResult(string Label, double Lat, double Lon);

public sealed record CitySearchOutcome(CitySearchStatus Status, IReadOnlyList<CityResult> Cities);

public interface ICitySearch
{
    Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct);
}
