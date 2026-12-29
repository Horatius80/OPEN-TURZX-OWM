// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 lang wiring RED: packs must ship next to the app binary, and MainWindow must accept an injected LocalizationService.
[Collection("Views")]
public class LocalizationWiringTests
{
    private static readonly string[] ExpectedPacks =
    {
        "en.json", "cs.json", "sk.json", "hu.json", "fr.json",
        "de.json", "ja.json", "ko.json", "zh-Hans.json", "zh-Hant.json",
    };

    [Fact]
    public void BuildOutput_ShipsLangFolderWithAllTenPacks()
    {
        var appDir = Path.GetDirectoryName(typeof(MainWindow).Assembly.Location);
        Assert.False(string.IsNullOrEmpty(appDir), "OpenTurzx.App assembly location must resolve to a folder.");

        var langDir = Path.Combine(appDir!, "lang");
        Assert.True(Directory.Exists(langDir), $"App output must contain lang/ at '{langDir}' (S09 localization ship).");

        var missing = ExpectedPacks
            .Where(name => !File.Exists(Path.Combine(langDir, name)))
            .ToList();
        Assert.Empty(missing);
    }

    [Fact]
    public void InjectedLocalization_SetsWindowTitleFromPack()
    {
        var packDir = CreateFakePackDir(new Dictionary<string, string>
        {
            ["app.title"] = "T-FAKE",
            ["thm.apply.btn"] = "A-FAKE",
        });
        try
        {
            using var ui = new UiSession();
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = packDir, Setting = "en" });
            var window = ShowWindowWith(ui, loc);

            var title = ui.Invoke(() => window.Title);
            Assert.Equal("T-FAKE", title);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(packDir)!, recursive: true);
        }
    }

    private static Window ShowWindowWith(UiSession ui, LocalizationService loc)
    {
        var none = Array.Empty<DeviceInfo>();
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(none), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(none), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
            loc));
    }

    // Copies the real en.json into a fresh temp folder and overrides the given keys. Returns the lang folder path.
    private static string CreateFakePackDir(IReadOnlyDictionary<string, string> overrides)
    {
        var root = Path.Combine(Path.GetTempPath(), "s09-lang-" + Guid.NewGuid().ToString("N"));
        var langDir = Path.Combine(root, "lang");
        Directory.CreateDirectory(langDir);

        var sourceEn = FindRepoEnPack();
        var pack = (JsonObject)JsonNode.Parse(File.ReadAllText(sourceEn))!;
        foreach (var (key, value) in overrides)
        {
            pack[key] = value;
        }

        File.WriteAllText(Path.Combine(langDir, "en.json"), pack.ToJsonString());
        return langDir;
    }

    private static string FindRepoEnPack()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }
}
