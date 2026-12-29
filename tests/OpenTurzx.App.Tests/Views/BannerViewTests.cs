// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 2.5 / 4.6 / A16 / A25: a posted background event shows Banner.<kind> in MainWindow,
// the banner exposes an alert-like (Assertive live) peer and a dismiss control, and the window never activates.
[Collection("Views")]
public class BannerViewTests
{
    private const string BannerId = "Banner.Update";
    private const string DismissId = "Banner.Update.Dismiss";

    [Fact]
    public void Post_UpdateFound_ShowsBannerUpdateElement()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        var banner = Assert.Single(nodes, n => n.AutomationId == BannerId);
        Assert.False(banner.IsOffscreen, "Banner.Update must be visible after a background update event (S09 2.5).");
    }

    [Fact]
    public void Post_UpdateFound_BannerExposesAssertiveLiveSettingAlertPeer()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var liveSetting = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var root = UIElementAutomationPeer.CreatePeerForElement(window);
            var peer = FindPeer(root, BannerId);
            Assert.NotNull(peer);
            return peer!.GetLiveSetting();
        });

        Assert.Equal(AutomationLiveSetting.Assertive, liveSetting);
    }

    [Fact]
    public void Post_UpdateFound_ShowsEnabledDismissControl()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        var dismiss = Assert.Single(nodes, n => n.AutomationId == DismissId);
        Assert.True(dismiss.IsEnabled, "Banner dismiss control must be enabled (S09 2.5).");
        Assert.False(string.IsNullOrWhiteSpace(dismiss.Name), "Banner dismiss control must have an accessible name.");
    }

    [Fact]
    public void Post_UpdateFound_DoesNotActivateWindow()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var isActive = ui.Invoke(() => window.IsActive);

        Assert.False(isActive, "A background banner event must never activate the main window (S09 2.5, A16).");
    }

    [Fact]
    public void BannerIds_RegisteredInUiIdRegistry()
    {
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);

        Assert.Contains(BannerId, registry);
        Assert.Contains(DismissId, registry);
    }

    private static void PostOnUi(UiSession ui, BannerViewModel banners, string textKey) =>
        ui.Invoke(() =>
        {
            banners.Post("Update", textKey, null);
            return true;
        });

    private static Window ShowWindow(UiSession ui, BannerViewModel banners)
    {
        var none = Array.Empty<DeviceInfo>();
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
            banners,
            CreateLocalization()));
    }

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = "en" });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static AutomationPeer? FindPeer(AutomationPeer? peer, string automationId)
    {
        if (peer is null)
        {
            return null;
        }

        if (peer.GetAutomationId() == automationId)
        {
            return peer;
        }

        foreach (var child in peer.GetChildren() ?? new List<AutomationPeer>())
        {
            var found = FindPeer(child, automationId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class SilentBalloonSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }
}
