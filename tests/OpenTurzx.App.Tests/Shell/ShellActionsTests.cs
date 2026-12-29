// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S09 sec 4.1/4.6/4.7/7.1/7.2 and S08 sec 2.5/4.1/6: button actions dispatch to exactly one seam call.
// No real dialogs, processes or network: every seam is a fake. Temp dirs only under Path.GetTempPath().
public sealed class ShellActionsTests : IDisposable
{
    private readonly string _root;
    private readonly string _settingsDir;
    private readonly string _logDir;

    public ShellActionsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ota-shell-actions-" + Guid.NewGuid().ToString("N"));
        _settingsDir = Path.Combine(_root, "settings");
        _logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_settingsDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ImportOld_PickerCancelled_OpensNoWindowAndReadsNothing()
    {
        var picker = new FakePicker { Result = null };
        var windows = new FakeWindows();
        var source = new RecordingImportSource();
        var sut = NewSut(picker: picker, windows: windows, source: source);

        sut.ImportOld();

        Assert.Equal(1, picker.Calls);
        Assert.False(string.IsNullOrWhiteSpace(picker.LastFilter));
        Assert.Empty(source.Previewed);
        Assert.Equal(0, windows.SettingsImportCalls);
    }

    [Fact]
    public void ImportOld_PickedPath_LoadsViewModelThroughSourceAndShowsWindowOnce()
    {
        var pickedPath = Path.Combine(_root, "old.simp");
        var picker = new FakePicker { Result = pickedPath };
        var windows = new FakeWindows();
        var source = new RecordingImportSource();
        var sut = NewSut(picker: picker, windows: windows, source: source);

        sut.ImportOld();

        Assert.Equal(new[] { pickedPath }, source.Previewed);
        Assert.Equal(1, windows.SettingsImportCalls);
        var vm = Assert.IsType<SettingsImportViewModel>(windows.LastSettingsImport);
        Assert.True(vm.Readable);
        Assert.Single(vm.Rows);
        Assert.Equal("Fan.Speed", vm.Rows[0].Field);
    }

    [Fact]
    public void OpenSettingsFolder_OpensSettingsDirectoryOnly()
    {
        var launcher = new FakeLauncher();
        var windows = new FakeWindows();
        var sut = NewSut(launcher: launcher, windows: windows);

        sut.OpenSettingsFolder();

        Assert.Equal(new[] { _settingsDir }, launcher.Folders);
        Assert.Empty(launcher.Urls);
        Assert.Equal(0, windows.SettingsImportCalls + windows.WeatherCalls);
    }

    [Fact]
    public void OpenLogFolder_CreatesMissingLogDirectoryAndOpensIt()
    {
        var launcher = new FakeLauncher();
        var sut = NewSut(launcher: launcher);
        Assert.False(Directory.Exists(_logDir));

        sut.OpenLogFolder();

        Assert.True(Directory.Exists(_logDir));
        Assert.Equal(new[] { _logDir }, launcher.Folders);
        Assert.Empty(launcher.Urls);
    }

    [Fact]
    public void OpenProjectPage_NotCalledAtConstruction_ThenOpensHttpsUrlOnce()
    {
        var launcher = new FakeLauncher();
        var sut = NewSut(launcher: launcher);

        Assert.Empty(launcher.Urls);

        sut.OpenProjectPage();

        Assert.Single(launcher.Urls);
        Assert.True(Uri.TryCreate(launcher.Urls[0], UriKind.Absolute, out var uri));
        Assert.Equal("https", uri!.Scheme);
        Assert.Empty(launcher.Folders);
    }

    [Fact]
    public void OpenVendorThemePack_NotCalledAtConstruction_ThenOpensVendorThemePackUrlOnce()
    {
        var launcher = new FakeLauncher();
        var sut = NewSut(launcher: launcher);

        Assert.Empty(launcher.Urls);

        sut.OpenVendorThemePack();

        Assert.Single(launcher.Urls);
        Assert.Equal(SettingsViewModel.VendorThemePackUrl, launcher.Urls[0]);
        Assert.True(Uri.TryCreate(launcher.Urls[0], UriKind.Absolute, out var uri));
        Assert.Equal("https", uri!.Scheme);
        Assert.Empty(launcher.Folders);
    }

    [Fact]
    public void OpenPawnIoPage_NotCalledAtConstruction_ThenOpensPawnIoHttpsUrlOnce()
    {
        var launcher = new FakeLauncher();
        var sut = NewSut(launcher: launcher);

        Assert.Empty(launcher.Urls);

        sut.OpenPawnIoPage();

        Assert.Single(launcher.Urls);
        Assert.True(Uri.TryCreate(launcher.Urls[0], UriKind.Absolute, out var uri));
        Assert.Equal("https", uri!.Scheme);
        Assert.Equal("pawnio.eu", uri.Host);
        Assert.Empty(launcher.Folders);
    }

    [Fact]
    public void CheckUpdateNow_InvokesUpdateCheckOnce_AndNoOtherSeam()
    {
        var update = new FakeUpdateCheck();
        var launcher = new FakeLauncher();
        var windows = new FakeWindows();
        var sut = NewSut(update: update, launcher: launcher, windows: windows);

        sut.CheckUpdateNow();

        Assert.Equal(1, update.Calls);
        Assert.Empty(launcher.Urls);
        Assert.Empty(launcher.Folders);
        Assert.Equal(0, windows.SettingsImportCalls + windows.WeatherCalls);
    }

    [Fact]
    public void OpenWeather_ShowsWeatherWindowOnce()
    {
        var windows = new FakeWindows();
        var launcher = new FakeLauncher();
        var sut = NewSut(windows: windows, launcher: launcher);

        sut.OpenWeather();

        Assert.Equal(1, windows.WeatherCalls);
        Assert.Equal(0, windows.SettingsImportCalls);
        Assert.Empty(launcher.Urls);
    }

    [Fact]
    public void RetryFpsHelper_IsNoOpWithoutThrowingUntilS13()
    {
        var picker = new FakePicker { Result = null };
        var launcher = new FakeLauncher();
        var windows = new FakeWindows();
        var update = new FakeUpdateCheck();
        var sut = NewSut(picker: picker, launcher: launcher, windows: windows, update: update);

        var ex = Record.Exception(() => sut.RetryFpsHelper());

        Assert.Null(ex);
        Assert.Equal(0, picker.Calls);
        Assert.Empty(launcher.Urls);
        Assert.Empty(launcher.Folders);
        Assert.Equal(0, windows.SettingsImportCalls + windows.WeatherCalls);
        Assert.Equal(0, update.Calls);
    }

    private ShellActions NewSut(
        FakePicker? picker = null,
        FakeLauncher? launcher = null,
        FakeWindows? windows = null,
        FakeUpdateCheck? update = null,
        RecordingImportSource? source = null) =>
        new(
            picker ?? new FakePicker(),
            launcher ?? new FakeLauncher(),
            windows ?? new FakeWindows(),
            update ?? new FakeUpdateCheck(),
            source ?? new RecordingImportSource(),
            _settingsDir,
            _logDir);

    private sealed class FakePicker : IFilePicker
    {
        public string? Result { get; set; }
        public int Calls { get; private set; }
        public string? LastFilter { get; private set; }

        public string? PickFile(string filter)
        {
            Calls++;
            LastFilter = filter;
            return Result;
        }
    }

    private sealed class FakeLauncher : IExternalLauncher
    {
        public List<string> Folders { get; } = new();
        public List<string> Urls { get; } = new();

        public void OpenFolder(string path) => Folders.Add(path);
        public void OpenUrl(string url) => Urls.Add(url);
    }

    private sealed class FakeWindows : IWindowFactory
    {
        public int SettingsImportCalls { get; private set; }
        public int WeatherCalls { get; private set; }
        public SettingsImportViewModel? LastSettingsImport { get; private set; }

        public void ShowSettingsImport(SettingsImportViewModel vm)
        {
            SettingsImportCalls++;
            LastSettingsImport = vm;
        }

        public void ShowWeather() => WeatherCalls++;
    }

    private sealed class FakeUpdateCheck : IUpdateCheck
    {
        public int Calls { get; private set; }

        public Task CheckNowAsync()
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingImportSource : ISettingsImportSource
    {
        public List<string> Previewed { get; } = new();

        public SettingsImportPreview Preview(string path)
        {
            Previewed.Add(path);
            return new SettingsImportPreview(
                Readable: true,
                Message: string.Empty,
                Rows: new List<SettingsImportRow> { new("Fan.Speed", "1", "2") });
        }

        public void Apply(IReadOnlyList<SettingsImportRow> rows)
        {
        }
    }
}
