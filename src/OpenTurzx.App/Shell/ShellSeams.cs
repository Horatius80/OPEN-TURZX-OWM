// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Shell;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OpenTurzx.App.Tests")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("OpenTURZX.EditorApp")]

namespace OpenTurzx.App.Shell;

// S08 real seams for ShellActions. All are reached only through user clicks.

internal sealed class WpfFilePicker : IFilePicker
{
    private readonly Func<System.Windows.Window?> _owner;
    public WpfFilePicker(Func<System.Windows.Window?> owner) => _owner = owner;

    public string? PickFile(string filter)
    {
        string? result = null;
        UiThread.Run(() =>
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = true };
            bool? ok = _owner() is { } w ? dlg.ShowDialog(w) : dlg.ShowDialog();
            if (ok == true) result = dlg.FileName;
        });
        return result;
    }
}

// S20 sec 5 Nahrat: file dialog with all file types, via the shared picker.
internal sealed class DeviceUploadFilePicker : IDeviceFilePicker
{
    public const string AllFiles = "All files (*.*)|*.*";
    private readonly IFilePicker _picker;
    public DeviceUploadFilePicker(IFilePicker picker) => _picker = picker;
    public string? PickUploadFile() => _picker.PickFile(AllFiles);
}

internal sealed class ExternalLauncher : IExternalLauncher
{
    public void OpenFolder(string path)
    {
        var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        psi.ArgumentList.Add(path);
        using var _ = Process.Start(psi);
    }

    public void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        if (!NetworkPolicy.AboutLinkHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase)) return;
        using var _ = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }
}

internal sealed class WindowFactory : IWindowFactory
{
    private LocalizationService _loc;
    private readonly WeatherViewModel _weather;
    private readonly Func<System.Windows.Window?> _owner;

    public WindowFactory(LocalizationService loc, WeatherViewModel weather, Func<System.Windows.Window?> owner)
    {
        _loc = loc;
        _weather = weather;
        _owner = owner;
        SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
    }

    // T1070: follows the live language; only the field changes, so no UI marshaling is needed.
    internal void Detach() => SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;

    private void OnLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc) => _loc = loc;

    public void ShowSettingsImport(SettingsImportViewModel vm) => UiThread.Run(() => Show(new SettingsImportWindow(vm, _loc)));

    public void ShowWeather() => UiThread.Run(() => Show(new WeatherWindow(_weather, _loc)));

    private void Show(System.Windows.Window w)
    {
        OpenTurzx.App.Dialogs.ModalOwnerLock.Attach(w, _owner());
        w.Show();
    }
}

internal sealed class UpdateCheckSeam : IUpdateCheck
{
    private readonly IExternalLauncher _launcher;
    private readonly string _dir;
    private readonly Func<Task<UpdateResult>>? _source;
    private readonly BannerViewModel? _banners;

    private readonly HttpMessageHandler? _handler;
    private readonly Func<DateTimeOffset> _clock = () => DateTimeOffset.UtcNow;
    private Uri? _releasePage;

    // T12a: test seam, live path with an injected transport and clock.
    internal UpdateCheckSeam(IExternalLauncher launcher, string settingsDir, BannerViewModel? banners, HttpMessageHandler handler, Func<DateTimeOffset> clock)
        : this(launcher, settingsDir, banners)
    {
        _handler = handler;
        _clock = clock;
    }

    public UpdateCheckSeam(IExternalLauncher launcher, string settingsDir, BannerViewModel? banners = null)
    {
        _launcher = launcher;
        _dir = settingsDir;
        _banners = banners;
    }

    // S08 RED seam: injectable update source and banner target. Banner posting and action dispatch not implemented yet.
    public UpdateCheckSeam(IExternalLauncher launcher, Func<Task<UpdateResult>> source, BannerViewModel banners)
    {
        _launcher = launcher;
        _dir = string.Empty;
        _source = source;
        _banners = banners;
    }

    public Task CheckNowAsync() => RunAsync(automatic: false);

    // T12a: startup auto-check, only when update.checkEnabled is on; live path honours the 24 h throttle.
    public Task CheckAutoAsync(bool enabled) => enabled ? RunAsync(automatic: true) : Task.CompletedTask;

    private async Task RunAsync(bool automatic)
    {
        try
        {
            var r = _source is not null
                ? await _source()
                : await CheckLiveAsync(automatic);
            if (r.Outcome == UpdateOutcome.Offer && r.ReleasePage is { } page)
            {
                _releasePage = page;
                _banners?.Post("Update", "banner.update.found", r.Tag);
            }
        }
        catch (Exception)
        {
            // silent on error (S08 sec 6.2)
        }
    }

    private async Task<UpdateResult> CheckLiveAsync(bool automatic)
    {
        var version = NetworkPolicy.CurrentVersion();
        using var http = NetworkPolicy.CreateClient(_handler ?? NetworkPolicy.CreateDefaultTransport(), version, updateChecksEnabled: true);
        var checker = new UpdateChecker(http, _clock, version, _dir);
        return await checker.CheckAsync(automatic).ConfigureAwait(false);
    }

    // S09 sec 4.6: opens the release page on explicit user click only.
    public void OnBannerAction(string actionId)
    {
        if (actionId == "Banner.Update.Open" && _releasePage is { } page)
            _launcher.OpenUrl(page.AbsoluteUri);
    }
}
