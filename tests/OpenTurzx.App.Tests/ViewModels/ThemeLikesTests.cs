// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Text.Json;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 "Like toggles themes.likes"; S08 4.2: one global string[] of theme ids, default [].
public class ThemeLikesTests
{
    private const string LikesKey = "themes.likes";

    private static ThemeLibraryViewModel NewVm(IAppSettingsStore? settings) =>
        new(new FakeDeviceSource(), new FakeThemeLibrary("Alpha", "Beta", "Gamma"), new FakeDialogService(), settings, null);

    private static string[] Stored(IAppSettingsStore store) =>
        JsonSerializer.Deserialize<string[]>(store.Read(LikesKey)!)!;

    [Fact]
    public void Toggle_FreshStore_AddsKey()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.ToggleLike(0);

        Assert.True(vm.IsLiked(0));
        Assert.False(vm.IsLiked(1));
        Assert.Equal(new[] { "Alpha" }, Stored(store));
        Assert.Equal(1, store.WriteCount);
        Assert.Contains(nameof(ThemeLibraryViewModel.IsLiked), raised);
    }

    [Fact]
    public void Toggle_Twice_RemovesKey()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);

        vm.ToggleLike(0);
        vm.ToggleLike(0);

        Assert.False(vm.IsLiked(0));
        Assert.Empty(Stored(store));
    }

    [Fact]
    public void NewViewModel_SameStore_SeesLike()
    {
        var store = new FakeAppSettingsStore();
        NewVm(store).ToggleLike(1);

        Assert.True(NewVm(store).IsLiked(1));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{oops")]
    [InlineData("123")]
    [InlineData("null")]
    [InlineData("")]
    public void InvalidStoredValue_IsEmptyList_ToggleWritesValidArray(string raw)
    {
        var store = new FakeAppSettingsStore();
        store.Write(LikesKey, raw);
        var vm = NewVm(store);

        Assert.False(vm.IsLiked(0));
        vm.ToggleLike(0);

        Assert.Equal(new[] { "Alpha" }, Stored(store));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void OutOfRangeIndex_NoWrite(int index)
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);

        vm.ToggleLike(index);

        Assert.False(vm.IsLiked(index));
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void NoSettingsStore_NoOp()
    {
        var vm = NewVm(null);

        vm.ToggleLike(0);

        Assert.False(vm.IsLiked(0));
    }

    [Fact]
    public void MultipleLikes_KeepOrderAdded()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);

        vm.ToggleLike(2);
        vm.ToggleLike(0);
        Assert.Equal(new[] { "Gamma", "Alpha" }, Stored(store));

        vm.ToggleLike(0);
        Assert.Equal(new[] { "Gamma" }, Stored(store));
        Assert.True(vm.IsLiked(2));
    }
}
