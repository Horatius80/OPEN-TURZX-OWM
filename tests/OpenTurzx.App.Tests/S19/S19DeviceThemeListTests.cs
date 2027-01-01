// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Tests.ViewModels;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.S19;

// S19 items 2/3: per-device Motivy list wiring (adapter over Core ThemeListing/ThemeSelection + ThemeLibraryViewModel).
public sealed class S19DeviceThemeListTests : IDisposable
{
    private const string Dev = "dev-1";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s19-list", Guid.NewGuid().ToString("N"));
    private string Settings => Path.Combine(_dir, "settings");
    private string Lib => Path.Combine(_dir, "lib");

    public S19DeviceThemeListTests()
    {
        Directory.CreateDirectory(Settings);
        Directory.CreateDirectory(Lib);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void Theme(string id, string name, int w, int h)
    {
        Directory.CreateDirectory(Path.Combine(Lib, id));
        File.WriteAllText(Path.Combine(Lib, id, "theme.json"), $"{{\"name\":\"{name}\",\"canvas\":{{\"width\":{w},\"height\":{h}}}}}");
    }

    private void Device(string json) => File.WriteAllText(Path.Combine(Settings, "devices.json"), "{\"devices\":{\"" + Dev + "\":" + json + "}}");

    private DeviceThemeLists Lists(int w = 1920, int h = 480) => new(Settings, () => Lib, _ => (w, h));

    private string? Stored(string field)
    {
        var s = new SettingsStore(Settings);
        s.Load();
        return s.GetDeviceField(Dev, field)?.ToJsonString().Trim('"');
    }

    [Fact]
    public void Get_FiltersByPanel_SortsNaturally_AndNumbers()
    {
        Theme("t1", "b10", 1920, 480); Theme("t2", "b2", 1920, 480); Theme("t3", "b1", 1920, 480);
        Theme("t4", "tall", 480, 1920); Theme("t5", "nine", 1920, 462);
        Device("{\"rotation\":0}");
        DeviceThemeList l = Lists().Get(Dev)!;
        Assert.Equal(new[] { "1.b1", "2.b2", "3.b10", "4.tall" }, l.Items.Select(i => i.Label));
        Assert.Equal(new[] { "t3", "t2", "t1", "t4" }, l.Items.Select(i => i.Key));
    }

    [Fact]
    public void Get_Rotation90_ListsBothOrientations()
    {
        Theme("t1", "wide", 1920, 480); Theme("t4", "tall", 480, 1920);
        Device("{\"rotation\":90}");
        Assert.Equal(new[] { "tall", "wide" }, Lists().Get(Dev)!.Items.Select(i => i.Name));
    }

    [Fact]
    public void Get_RememberedIdHit_SelectsAndWritesNothingNew()
    {
        Theme("t1", "a", 1920, 480); Theme("t2", "b", 1920, 480);
        Device("{\"activeThemeId\":\"t2\",\"lastSelectThemeIndex\":2}");
        Assert.Equal("t2", Lists().Get(Dev)!.SelectedKey);
        Assert.Equal("t2", Stored("activeThemeId"));
    }

    [Fact]
    public void Get_MissingId_FallsBackToFirst_AndWritesBack()
    {
        Theme("t1", "a", 1920, 480); Theme("t2", "b", 1920, 480);
        Device("{\"activeThemeId\":\"gone\"}");
        Assert.Equal("t1", Lists().Get(Dev)!.SelectedKey);
        Assert.Equal("t1", Stored("activeThemeId"));
        Assert.Equal("1", Stored("lastSelectThemeIndex"));
    }

    [Fact]
    public void Get_NoFittingTheme_IsEmpty_AndStoredIdUntouched()
    {
        Theme("t4", "other", 800, 480);
        Device("{\"activeThemeId\":\"t4\"}");
        DeviceThemeList l = Lists().Get(Dev)!;
        Assert.True(l.IsEmpty);
        Assert.Null(l.SelectedKey);
        Assert.Equal("t4", Stored("activeThemeId"));
    }

    [Fact]
    public void Get_UnknownPanel_ReturnsNull()
        => Assert.Null(new DeviceThemeLists(Settings, () => Lib, _ => null).Get(Dev));

    [Fact]
    public void Remember_PersistsChoice_AndIndex()
    {
        Theme("t1", "a", 1920, 480); Theme("t2", "b", 1920, 480);
        Device("{\"activeThemeId\":\"t1\"}");
        var lists = Lists();
        lists.Remember(Dev, "t2");
        Assert.Equal("t2", Stored("activeThemeId"));
        Assert.Equal("2", Stored("lastSelectThemeIndex"));
        Assert.Equal("t2", lists.Get(Dev)!.SelectedKey);
    }

    // ---- ThemeLibraryViewModel wiring (fake lists) ----

    private sealed class FakeLists : IDeviceThemeLists
    {
        public Dictionary<string, DeviceThemeList?> ByDevice { get; } = new();
        public List<(string Dev, string Key)> Remembered { get; } = new();
        public DeviceThemeList? Get(string id) => ByDevice.TryGetValue(id, out var l) ? l : null;
        public void Remember(string id, string key) => Remembered.Add((id, key));
    }

    private sealed class Applier : IThemeDeviceApplier
    {
        public List<(string Dev, string Key)> Applied { get; } = new();
        public void ApplyManual(string id, string key) => Applied.Add((id, key));
    }

    private static DeviceThemeList L(string? sel, params string[] keys)
        => new(keys.Select((k, i) => new DeviceThemeItem(k, k.ToUpperInvariant(), i + 1, $"{i + 1}.{k.ToUpperInvariant()}")).ToList(), sel);

    private static (ThemeLibraryViewModel Vm, FakeLists Lists, Applier Applier) Vm()
    {
        var devices = new FakeDeviceSource(new DeviceInfo(Dev, "TURZX", DeviceConnectionState.Connected, 0));
        var applier = new Applier();
        var vm = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("x", "y", "z"), new FakeDialogService(), null, null, null, null, applier);
        var lists = new FakeLists();
        vm.DeviceLists = lists;
        return (vm, lists, applier);
    }

    [Fact]
    public void Vm_ShowsDeviceList_SelectsResolvedItem_AndNotEmpty()
    {
        var (vm, lists, _) = Vm();
        lists.ByDevice[Dev] = L("z", "z", "y");
        vm.SetListDevice(Dev);
        Assert.Equal(new[] { "Z", "Y" }, vm.Names);
        Assert.Equal(new[] { "z", "y" }, vm.Keys);
        Assert.Equal(new[] { "1.Z", "2.Y" }, vm.Labels);
        Assert.Equal(0, vm.SelectedIndex);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public void Vm_EmptyDeviceList_IsEmpty_AndNoSelection()
    {
        var (vm, lists, _) = Vm();
        lists.ByDevice[Dev] = L(null);
        vm.SetListDevice(Dev);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Names);
        Assert.Equal(-1, vm.SelectedIndex);
    }

    [Fact]
    public void Vm_UnknownPanel_FallsBackToFullLibrary()
    {
        var (vm, _, _) = Vm();
        vm.SetListDevice(Dev);
        Assert.Equal(new[] { "x", "y", "z" }, vm.Keys);
        Assert.False(vm.IsEmpty);
    }

    [Fact]
    public void Vm_ActiveIndex_AppliesFilteredKey_AndRemembers()
    {
        var (vm, lists, applier) = Vm();
        lists.ByDevice[Dev] = L("z", "z", "y");
        vm.SetListDevice(Dev);
        vm.ActiveIndex = 1;
        Assert.Equal(new[] { (Dev, "y") }, applier.Applied);
        Assert.Equal(new[] { (Dev, "y") }, lists.Remembered);
    }

    [Fact]
    public void Vm_RefreshList_Rebuilds()
    {
        var (vm, lists, _) = Vm();
        lists.ByDevice[Dev] = L("z", "z");
        vm.SetListDevice(Dev);
        lists.ByDevice[Dev] = L("z", "z", "y");
        vm.RefreshList();
        Assert.Equal(2, vm.Names.Count);
    }

    [Fact]
    public void Shell_SelectingDevice_ShowsThatDevicesList()
    {
        var src = new FakeDeviceSource(new DeviceInfo(Dev, "TURZX", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService();
        var vm = new ThemeLibraryViewModel(src, new FakeThemeLibrary("x", "y", "z"), dialogs, null, null, null, null, new Applier());
        var lists = new FakeLists();
        lists.ByDevice[Dev] = L("y", "y");
        vm.DeviceLists = lists;
        var devices = new DeviceListViewModel(src, dialogs);
        var shell = new ShellModel(devices, vm,
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UnixEpoch), null);
        Assert.Equal(3, shell.ThemeItems.Count);
        devices.Select(0);
        Assert.Single(shell.ThemeItems);
        Assert.Equal("Y", shell.ThemeItems[0].Name);
    }

    private static DeviceInfo Info(string id, DeviceConnectionState st = DeviceConnectionState.Connected) => new(id, "TURZX", st, 0);

    private static (ThemeLibraryViewModel Vm, DeviceListViewModel Devices, FakeDeviceSource Src, Applier Applier) TargetRig(params DeviceInfo[] infos)
    {
        var src = new FakeDeviceSource(infos);
        var dialogs = new FakeDialogService();
        var applier = new Applier();
        var vm = new ThemeLibraryViewModel(src, new FakeThemeLibrary("x", "y", "z"), dialogs, null, null, null, null, applier);
        var lists = new FakeLists();
        foreach (var d in infos) lists.ByDevice[d.Id] = L(null, "x", "y", "z");
        vm.DeviceLists = lists;
        var devices = new DeviceListViewModel(src, dialogs);
        _ = new ShellModel(devices, vm,
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UnixEpoch), null);
        return (vm, devices, src, applier);
    }

    [Fact]
    public void Shell_TwoDevices_SelectingOne_EnablesApplyForThatDeviceOnly()
    {
        var (vm, devices, _, applier) = TargetRig(Info("dev-1"), Info("dev-2"));
        vm.SelectTheme(0);
        Assert.False(vm.ApplyEnabled);
        devices.Select(1);
        vm.SelectTheme(0);
        Assert.True(vm.ApplyEnabled);
        vm.Apply();
        Assert.Single(applier.Applied);
        Assert.Equal("dev-2", applier.Applied[0].Dev);
        devices.Select(0);
        vm.SelectTheme(1);
        Assert.True(vm.ApplyEnabled);
        vm.Apply();
        Assert.Equal("dev-1", applier.Applied[^1].Dev);
        Assert.DoesNotContain(applier.Applied.Skip(1), a => a.Dev == "dev-2");
    }

    [Fact]
    public void Shell_TwoDevices_NoneSelected_ApplyDisabledWithTargetReason()
    {
        var (vm, _, _, applier) = TargetRig(Info("dev-1"), Info("dev-2"));
        vm.SelectTheme(0);
        Assert.False(vm.ApplyEnabled);
        Assert.Equal("thm.apply.disabled.target", vm.ApplyDisabledReason);
        vm.Apply();
        Assert.Empty(applier.Applied);
    }

    [Fact]
    public void Shell_OneDevice_AutoTargetsWithoutSelection()
    {
        var (vm, _, _, applier) = TargetRig(Info("dev-1"));
        vm.SelectTheme(0);
        Assert.True(vm.ApplyEnabled);
        vm.Apply();
        Assert.Equal("dev-1", Assert.Single(applier.Applied).Dev);
    }

    [Fact]
    public void Shell_ZeroDevices_ApplyDisabledNoThrow()
    {
        var (vm, devices, _, applier) = TargetRig();
        vm.SelectTheme(0);
        devices.Select(-1);
        Assert.False(vm.ApplyEnabled);
        Assert.Equal("thm.apply.disabled.nodevice", vm.ApplyDisabledReason);
        vm.Apply();
        Assert.Empty(applier.Applied);
    }

    [Fact]
    public void Shell_SelectedDeviceGoesOff_ApplyDisabledNoThrow()
    {
        var (vm, devices, src, applier) = TargetRig(Info("dev-1"), Info("dev-2"));
        devices.Select(1);
        vm.SelectTheme(0);
        Assert.True(vm.ApplyEnabled);
        src.Update(Info("dev-2", DeviceConnectionState.Off));
        Assert.False(vm.ApplyEnabled);
        vm.Apply();
        Assert.Empty(applier.Applied);
    }
}
