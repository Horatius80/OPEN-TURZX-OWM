// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// The banner rows for a finished and a failed update: version in the text, chip colour,
// no open button, and registered automation ids.
[Collection("Views")]
public class UpdateBannerRowTests
{
    private const string Version = "1.2.3.4";
    private const string UpdatedId = "Banner.Updated";
    private const string FailedId = "Banner.UpdateFailed";
    private const string UpdatedText = "Updated to version 1.2.3.4.";
    private const string FailedText = "The update failed. The previous version was restored.";

    [Fact]
    public void Updated_RowContainsVersion_AndHasNoOpenButton()
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        Post(ui, banners, "Updated", "banner.updated.msg", Version);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Equal(UpdatedText, Assert.Single(nodes, n => n.AutomationId == UpdatedId).Name);
        Assert.DoesNotContain(nodes, n => n.AutomationId == UpdatedId + ".Open" && !n.IsOffscreen);
        Assert.Single(nodes, n => n.AutomationId == UpdatedId + ".Dismiss");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Updated_WithoutVersion_ShowsNoPlaceholder(string? detail)
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        Post(ui, banners, "Updated", "banner.updated.msg", detail);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.DoesNotContain("{version}", Assert.Single(nodes, n => n.AutomationId == UpdatedId).Name);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("x")]
    public void UpdateFailed_ShowsPlainText_AndHasNoOpenButton(string? detail)
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        Post(ui, banners, "UpdateFailed", "banner.update.failed.msg", detail);
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Equal(FailedText, Assert.Single(nodes, n => n.AutomationId == FailedId).Name);
        Assert.DoesNotContain(nodes, n => n.AutomationId == FailedId + ".Open" && !n.IsOffscreen);
        Assert.Single(nodes, n => n.AutomationId == FailedId + ".Dismiss");
    }

    [Fact]
    public void UpdateFound_RowKeepsText_AndHasNoOpenButton()
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        Post(ui, banners, "Update", "banner.update.found", "v9");
        var expected = ui.Invoke(() => CreateLocalization("en").Get("banner.update.found"));
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Equal(expected, Assert.Single(nodes, n => n.AutomationId == "Banner.Update").Name);
        Assert.DoesNotContain(nodes, n => n.AutomationId == "Banner.Update.Open");
    }

    [Fact]
    public void LanguageChange_KeepsVersion_ErrorShowsFirst_DismissShowsTheNext()
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        Post(ui, banners, "Updated", "banner.updated.msg", "1.0.0.0");
        Post(ui, banners, "UpdateFailed", "banner.update.failed.msg", null);
        Post(ui, banners, "Updated", "banner.updated.msg", Version);
        ui.Invoke(() =>
        {
            ((ShellModel)window.DataContext).SetLanguage(CreateLocalization("cs"));
            return true;
        });
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        // T1609: one bar at a time, the error hides the success until it is dismissed.
        Assert.Single(nodes, n => n.AutomationId == FailedId);
        Assert.DoesNotContain(nodes, n => n.AutomationId == UpdatedId);

        ui.Invoke(() =>
        {
            banners.Dismiss("UpdateFailed");
            return true;
        });
        nodes = ui.Invoke(() => UiTree.Walk(window));

        Assert.Equal("Aktualizováno na verzi 1.2.3.4.", Assert.Single(nodes, n => n.AutomationId == UpdatedId).Name);
        Assert.DoesNotContain(nodes, n => n.AutomationId == FailedId);
    }

    [Theory]
    [InlineData("Updated", "banner.updated.msg", "Tok.Ok")]
    [InlineData("UpdateFailed", "banner.update.failed.msg", "Tok.Err")]
    public void Row_ChipColourFollowsOutcome(string kind, string textKey, string token)
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);
        var brushes = new Dictionary<string, Brush>
        {
            ["Tok.Ok"] = Frozen(Colors.Green),
            ["Tok.Err"] = Frozen(Colors.Red),
            ["Tok.Warn"] = Frozen(Colors.Yellow),
        };
        ui.Invoke(() =>
        {
            foreach (var pair in brushes)
            {
                window.Resources[pair.Key] = pair.Value;
            }

            return true;
        });

        Post(ui, banners, kind, textKey, Version);
        var background = ui.Invoke(() =>
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            var label = FindLabel(window, "Banner." + kind);
            Assert.NotNull(label);
            return label!.Background;
        });

        Assert.Same(brushes[token], background);
    }

    [Fact]
    public void OutcomeIds_RegisteredInUiIdRegistry()
    {
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);

        Assert.Contains(UpdatedId, registry);
        Assert.Contains(UpdatedId + ".Dismiss", registry);
        Assert.Contains(FailedId, registry);
        Assert.Contains(FailedId + ".Dismiss", registry);
    }

    // A frozen brush has no owning thread, so the window thread can use it.
    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static BannerViewModel CreateBanners() =>
        new(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));

    private static void Post(UiSession ui, BannerViewModel banners, string kind, string textKey, string? detail) =>
        ui.Invoke(() =>
        {
            banners.Post(kind, textKey, detail);
            return true;
        });

    private static Label? FindLabel(DependencyObject root, string automationId)
    {
        if (root is Label label && AutomationProperties.GetAutomationId(label) == automationId)
        {
            return label;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var found = FindLabel(VisualTreeHelper.GetChild(root, i), automationId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static Window ShowWindow(UiSession ui, BannerViewModel banners)
    {
        var none = Array.Empty<DeviceInfo>();
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
            banners,
            CreateLocalization("en")));
    }

    private static LocalizationService CreateLocalization(string language) =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = language });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private sealed class SilentBalloonSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }
}
