// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S08 settings debounce RED (spec S08 line 115): a Set.* change is saved atomically after a 500 ms debounce.
// Fake clock only (no real sleep). RED: SettingsViewModel never schedules a save, so nothing is written.
public class SettingsDebounceRedTests
{
    [Fact]
    public void Bool_change_is_written_only_after_500ms_debounce()
    {
        var store = new FakeAppSettingsStore();
        var clock = new FakeDebounceClock();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()) { SaveScheduler = clock };

        Assert.True(vm.TrySet("Set.General.MsgOnBoot", "true").Accepted);

        clock.Advance(499);
        Assert.Null(store.Read("shell.msgOnBoot"));
        clock.Advance(1);
        Assert.Equal("true", store.Read("shell.msgOnBoot"));
    }

    [Fact]
    public void Two_changes_within_500ms_produce_one_write()
    {
        var store = new FakeAppSettingsStore();
        var clock = new FakeDebounceClock();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()) { SaveScheduler = clock };

        Assert.True(vm.TrySet("Set.General.Theme", "dark").Accepted);
        clock.Advance(300);
        Assert.True(vm.TrySet("Set.General.Theme", "light").Accepted);

        clock.Advance(499);
        Assert.Equal(0, store.WriteCount);
        clock.Advance(1);
        Assert.Equal(1, store.WriteCount);
        Assert.Equal("light", store.Read("ui.theme"));
    }

    [Theory]
    [InlineData("Set.General.Language", "de", "language")]
    [InlineData("Set.Display.Units", "imperial", "display.units")]
    public void Non_bool_change_is_written_after_500ms_debounce(string controlId, string value, string key)
    {
        var store = new FakeAppSettingsStore();
        var clock = new FakeDebounceClock();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()) { SaveScheduler = clock };

        Assert.True(vm.TrySet(controlId, value).Accepted);

        clock.Advance(500);
        Assert.Equal(value, store.Read(key));
    }
}
