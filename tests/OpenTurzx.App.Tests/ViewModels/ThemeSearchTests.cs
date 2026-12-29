// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T731: gallery search filters the theme library by display name; all indices follow the filtered order.
public class ThemeSearchTests
{
    private sealed class NamedLibrary : IThemeLibrary
    {
        private readonly List<string> _keys = new() { "k1", "k2", "k3" };
        private readonly Dictionary<string, string> _names = new() { ["k1"] = "Alpha", ["k2"] = "Beta", ["k3"] = "Gamma" };

        public List<string> Duplicated { get; } = new();

        public IReadOnlyList<string> Themes => _keys;

        public bool Delete(string name) => _keys.Remove(name);

        public string DisplayName(string key) => _names[key];

        public string Duplicate(string name)
        {
            Duplicated.Add(name);
            _keys.Add(name + "-copy");
            _names[name + "-copy"] = _names[name] + " copy";
            return name + "-copy";
        }
    }

    private sealed class Applier : IThemeDeviceApplier
    {
        public List<string> Applied { get; } = new();

        public void ApplyManual(string deviceId, string themeId) => Applied.Add(themeId);
    }

    private sealed class Lists : IDeviceThemeLists
    {
        public DeviceThemeList? Get(string deviceId) => new(new[]
        {
            new DeviceThemeItem("k1", "Alpha", 1, "1.Alpha"),
            new DeviceThemeItem("k2", "Beta", 2, "2.Beta"),
            new DeviceThemeItem("k3", "Gamma", 3, "3.Gamma"),
        }, "k2");

        public void Remember(string deviceId, string themeKey)
        {
        }
    }

    private static (ThemeLibraryViewModel Vm, NamedLibrary Library, Applier Applier) NewVm()
    {
        var library = new NamedLibrary();
        var applier = new Applier();
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var vm = new ThemeLibraryViewModel(devices, library, new FakeDialogService(), new FakeAppSettingsStore(), null, null, null, applier);
        return (vm, library, applier);
    }

    [Fact]
    public void Search_IsCaseInsensitiveSubstringOfDisplayName_AndClearingRestores()
    {
        var (vm, _, _) = NewVm();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.SearchText = "MM";

        Assert.Equal(new[] { "k3" }, vm.Keys);
        Assert.Equal(new[] { "Gamma" }, vm.Names);
        Assert.Equal(new[] { "Gamma" }, vm.Labels);
        Assert.Equal(new[] { "Gamma" }, vm.VisibleNames);
        Assert.Contains(nameof(ThemeLibraryViewModel.Names), raised);
        Assert.Contains(nameof(ThemeLibraryViewModel.Keys), raised);
        Assert.Contains(nameof(ThemeLibraryViewModel.Labels), raised);

        vm.SearchText = "";

        Assert.Equal(new[] { "k1", "k2", "k3" }, vm.Keys);
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, vm.Names);
    }

    [Fact]
    public void Selection_FollowsKey_AndResetsWhenFilteredOut()
    {
        var (vm, _, _) = NewVm();
        vm.SelectTheme(2);

        vm.SearchText = "gam";
        Assert.Equal(0, vm.SelectedIndex);

        vm.SearchText = "";
        Assert.Equal(2, vm.SelectedIndex);

        vm.SearchText = "beta";
        Assert.Equal(-1, vm.SelectedIndex);
        Assert.False(vm.ApplyEnabled);
    }

    [Fact]
    public async Task ApplyDuplicateAndLike_OnFilteredIndex_ActOnShownTheme()
    {
        var (vm, library, applier) = NewVm();
        vm.SearchText = "gamma";

        vm.SelectTheme(0);
        vm.Apply();
        vm.ToggleLike(0);
        int copy = await vm.DuplicateAsync(0);

        Assert.Equal(new[] { "k3" }, applier.Applied);
        Assert.Equal(new[] { "k3" }, library.Duplicated);
        Assert.Equal(1, copy);
        vm.SearchText = "";
        Assert.True(vm.IsLiked(2));
        Assert.False(vm.IsLiked(0));
    }

    [Fact]
    public void NoMatch_DoesNotReportEmptyLibrary()
    {
        var (vm, _, _) = NewVm();

        vm.SearchText = "zzz";

        Assert.Empty(vm.Names);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public void DeviceList_IsFilteredInTheSameOrder()
    {
        var (vm, _, _) = NewVm();
        vm.DeviceLists = new Lists();
        vm.SetListDevice("dev-1");

        vm.SearchText = "a";
        Assert.Equal(1, vm.SelectedIndex);
        vm.SearchText = "ta";

        Assert.Equal(new[] { "k2" }, vm.Keys);
        Assert.Equal(new[] { "Beta" }, vm.Names);
        Assert.Equal(new[] { "2.Beta" }, vm.Labels);
        Assert.Equal(0, vm.SelectedIndex);
    }
}
