// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 TH2 (CEO 2026-11-14): Set.General.Theme maps to ui.theme = system|dark|light, default system,
// invalid stored value shows System, changes reapply live once per change, lang keys in every pack.
public class SettingsThemeTests
{
    private const string ThemeId = "Set.General.Theme";
    private const string ThemeKey = "ui.theme";

    private static readonly string[] ThemePacks =
    {
        "en.json", "cs.json", "sk.json", "hu.json", "fr.json",
        "de.json", "ja.json", "ko.json", "zh-Hans.json", "zh-Hant.json",
    };

    [Fact]
    public void TH2_ThemeOptions_SystemDarkLightAccepted_OtherValueRejected()
    {
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        Assert.True(vm.TrySet(ThemeId, "system").Accepted);
        Assert.True(vm.TrySet(ThemeId, "dark").Accepted);
        Assert.True(vm.TrySet(ThemeId, "light").Accepted);

        var rejected = vm.TrySet(ThemeId, "neon");
        Assert.False(rejected.Accepted);
        Assert.Equal("set.error.choice", rejected.ErrorKey);
    }

    [Fact]
    public async Task TH2_SelectingDark_WritesDarkToUiThemeKey()
    {
        var store = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        Assert.True(vm.TrySet(ThemeId, "dark").Accepted);
        await vm.FlushAsync();

        Assert.Equal("dark", store.Read(ThemeKey));
    }

    [Fact]
    public void TH2_DefaultWithNothingStored_ShowsSystem()
    {
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        Assert.Equal("system", vm.GetValue(ThemeId));
    }

    [Fact]
    public void TH2_InvalidStoredValue_ShowsSystem()
    {
        var store = new FakeAppSettingsStore();
        store.Write(ThemeKey, "neon");
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        Assert.Equal("system", vm.GetValue(ThemeId));
    }

    [Fact]
    public async Task TH2_ThemeChange_RaisesReapplyExactlyOncePerChange()
    {
        var store = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());
        var reapplies = 0;
        vm.UiThemeChanged += (_, _) => reapplies++;

        Assert.True(vm.TrySet(ThemeId, "dark").Accepted);
        await vm.FlushAsync();
        Assert.Equal(1, reapplies);

        Assert.True(vm.TrySet(ThemeId, "light").Accepted);
        await vm.FlushAsync();
        Assert.Equal(2, reapplies);
    }

    [Fact]
    public void TH2_ThemeLangKeys_PresentInEveryPack()
    {
        var langDir = FindRepoLangDir();
        var keys = new[] { "set.general.theme", "set.general.theme.system", "set.general.theme.dark", "set.general.theme.light" };

        foreach (var pack in ThemePacks)
        {
            var path = Path.Combine(langDir, pack);
            Assert.True(File.Exists(path), $"Missing lang pack {pack}.");
            var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            foreach (var key in keys)
            {
                var value = root[key]?.GetValue<string>();
                Assert.False(string.IsNullOrWhiteSpace(value), $"{pack} lacks non-empty {key}.");
            }
        }
    }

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
}
