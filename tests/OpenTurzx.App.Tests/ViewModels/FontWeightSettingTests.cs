// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T1049: Set.General.FontWeight maps to ui.fontWeight = 1..4, default 2, invalid stored value shows 2.
public class FontWeightSettingTests
{
    private const string Id = "Set.General.FontWeight";
    private const string Key = "ui.fontWeight";

    private static SettingsViewModel NewVm(FakeAppSettingsStore store) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

    [Theory]
    [InlineData(null, "2")]
    [InlineData("0", "2")]
    [InlineData("5", "2")]
    [InlineData("text", "2")]
    [InlineData("", "2")]
    [InlineData("1", "1")]
    [InlineData("4", "4")]
    public void Load_MissingOrInvalidStoredValue_ShowsDefault(string? stored, string expected)
    {
        var store = new FakeAppSettingsStore();
        if (stored is not null) store.Write(Key, stored);

        Assert.Equal(expected, NewVm(store).GetValue(Id));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("5")]
    [InlineData("text")]
    public void InvalidValue_IsRejected(string value)
    {
        var vm = NewVm(new FakeAppSettingsStore());

        foreach (var result in new[] { vm.TrySet(Id, value), vm.SetPending(Id, value) })
        {
            Assert.False(result.Accepted);
            Assert.Equal("set.error.choice", result.ErrorKey);
        }
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("4")]
    public async Task TrySet_ValidValue_SurvivesReload(string value)
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);

        Assert.True(vm.TrySet(Id, value).Accepted);
        await vm.FlushAsync();

        Assert.Equal(value, store.Read(Key));
        Assert.Equal(value, NewVm(store).GetValue(Id));
    }

    [Fact]
    public async Task Event_RaisedOncePerRealChange()
    {
        var vm = NewVm(new FakeAppSettingsStore());
        var raised = 0;
        vm.FontWeightChanged += (_, _) => raised++;

        Assert.True(vm.TrySet(Id, "2").Accepted); // equals default
        Assert.Equal(0, raised);
        Assert.True(vm.TrySet(Id, "3").Accepted);
        Assert.True(vm.TrySet(Id, "3").Accepted);
        await vm.FlushAsync();
        Assert.True(vm.TrySet(Id, "3").Accepted);
        Assert.Equal(1, raised);
        Assert.True(vm.TrySet(Id, "2").Accepted);
        Assert.Equal(2, raised);
    }

    [Fact]
    public void SetPendingThenSave_PersistsAndRaisesOnce()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);
        var raised = 0;
        vm.FontWeightChanged += (_, _) => raised++;

        Assert.True(vm.SetPending(Id, "4").Accepted);
        Assert.Equal(0, raised);
        Assert.Null(store.Read(Key));

        vm.SaveCommand.Execute(null);

        Assert.Equal(1, raised);
        Assert.Equal("4", store.Read(Key));
        Assert.Equal("4", NewVm(store).GetValue(Id));
    }
}
