// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T381 (D12): vendor 8.8/9.2 inch theme pack link on the About page.
// The app never fetches the URL: the browser downloads it (user click only, S08 sec 6.1 CEO ruling).
public sealed class T381VendorThemeLinkTests
{
    public const string VendorThemeUrl = "https://www.turzx.com/en/2023/03/02/%E7%9B%B4%E9%93%BE%E4%B8%8B%E8%BD%BDdirectdownload/";

    [Fact]
    public void VendorThemePackUrl_IsExactUserDecisionUrl()
    {
        // USER 2026-12-13 (user-decisions.md): exact vendor URL, no variation.
        Assert.Equal(VendorThemeUrl, SettingsViewModel.VendorThemePackUrl);
    }

    [Fact]
    public void VendorThemeHost_IsInAboutLinkAllowlist_NotInNetworkAllowedHosts()
    {
        // Browser-link host: user-click only, never an app network call (guard uses AllowedHosts).
        Assert.Contains("www.turzx.com", NetworkPolicy.AboutLinkHosts, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("www.turzx.com", NetworkPolicy.AllowedHosts, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void VendorThemeUrl_HostMatchesAllowlistedHost()
    {
        Assert.True(Uri.TryCreate(SettingsViewModel.VendorThemePackUrl, UriKind.Absolute, out var uri));
        Assert.Equal("https", uri!.Scheme);
        Assert.Contains(uri.Host, NetworkPolicy.AboutLinkHosts, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExecuteAction_VendorRow_DispatchesOpenVendorThemePack_AndProjectRowStillDispatches()
    {
        // The About row id must be registered and dispatched without touching other seams.
        var shell = new RecordingShell();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, shell);

        vm.ExecuteAction("Abt.Link.VendorThemes");
        vm.ExecuteAction("Abt.Link.Project");

        Assert.Equal(new[] { "OpenVendorThemePack", "OpenProjectPage" }, shell.Calls);
    }

    [Fact]
    public void ExecuteAction_PawnIoRow_DispatchesOpenPawnIoPage_AndOtherRowsStillDispatch()
    {
        // T944 (A-027): the About PawnIO row must be dispatched through the same command path.
        var shell = new RecordingShell();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, shell);

        vm.ExecuteAction("Abt.Link.PawnIo");

        Assert.Equal(new[] { "OpenPawnIoPage" }, shell.Calls);
    }

    [Fact]
    public void ExecuteAction_PawnIoRow_Regression_ProjectAndVendorRowsStillDispatch()
    {
        var shell = new RecordingShell();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, shell);

        vm.ExecuteAction("Abt.Link.PawnIo");
        vm.ExecuteAction("Abt.Link.VendorThemes");
        vm.ExecuteAction("Abt.Link.Project");

        Assert.Equal(new[] { "OpenPawnIoPage", "OpenVendorThemePack", "OpenProjectPage" }, shell.Calls);
    }

    [Fact]
    public void ExecuteAction_UnknownControlId_NoShellCall_AndNoThrow()
    {
        var shell = new RecordingShell();
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, shell);

        var ex = Record.Exception(() => vm.ExecuteAction("Abt.Link.Nope"));

        Assert.Null(ex);
        Assert.Empty(shell.Calls);
    }

    private sealed class RecordingShell : IShellActions
    {
        public List<string> Calls { get; } = new();

        public void ImportOld() => Calls.Add(nameof(ImportOld));
        public void OpenSettingsFolder() => Calls.Add(nameof(OpenSettingsFolder));
        public void RetryFpsHelper() => Calls.Add(nameof(RetryFpsHelper));
        public void CheckUpdateNow() => Calls.Add(nameof(CheckUpdateNow));
        public void OpenLogFolder() => Calls.Add(nameof(OpenLogFolder));
        public void OpenWeather() => Calls.Add(nameof(OpenWeather));
        public void OpenProjectPage() => Calls.Add(nameof(OpenProjectPage));
        public void OpenVendorThemePack() => Calls.Add(nameof(OpenVendorThemePack));
        public void OpenPawnIoPage() => Calls.Add(nameof(OpenPawnIoPage));
    }
}
