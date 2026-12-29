// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.App.Tests;

// S29 network rate unit global setting: key net.unitMode = bytes (default) | bits, live, persisted via IAppSettingsStore.
public class S29NetUnitSettingTests
{
    private static SettingsViewModel NewVm(FakeAppSettingsStore store) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

    [Fact]
    public void S29_NetUnitMode_DefaultsToBytes_WhenStoreEmpty()
    {
        var vm = NewVm(new FakeAppSettingsStore());

        Assert.Equal(NetUnitMode.Bytes, vm.NetUnitMode);
    }

    [Fact]
    public async Task S29_SetBits_PersistsNetUnitModeAsBits()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);

        vm.NetUnitMode = NetUnitMode.Bits;
        await vm.FlushAsync();

        Assert.Equal("bits", store.Read("net.unitMode"));
    }

    [Fact]
    public async Task S29_SetBytesAfterBits_PersistsNetUnitModeAsBytes()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);
        vm.NetUnitMode = NetUnitMode.Bits;
        await vm.FlushAsync();

        vm.NetUnitMode = NetUnitMode.Bytes;
        await vm.FlushAsync();

        Assert.Equal("bytes", store.Read("net.unitMode"));
    }

    [Fact]
    public async Task S29_NewViewModelOverSameStore_ReadsBitsBack()
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);
        vm.NetUnitMode = NetUnitMode.Bits;
        await vm.FlushAsync();

        var reopened = NewVm(store);

        Assert.Equal(NetUnitMode.Bits, reopened.NetUnitMode);
    }

    [Theory]
    [InlineData(NetUnitMode.Bytes, NetUnitMode.Bits, "bytes")]
    [InlineData(NetUnitMode.Bits, NetUnitMode.Bytes, "bits")]
    [InlineData(NetUnitMode.Bits1024, NetUnitMode.Bytes, "bits1024")]
    [InlineData(NetUnitMode.Bytes1000, NetUnitMode.Bytes, "bytes1000")]
    public async Task S29_EachMode_IsStoredAndReadBack(NetUnitMode mode, NetUnitMode before, string text)
    {
        var store = new FakeAppSettingsStore();
        var vm = NewVm(store);
        vm.NetUnitMode = before;
        vm.NetUnitMode = mode;
        await vm.FlushAsync();

        Assert.Equal(mode, NewVm(store).NetUnitMode);
        if (mode != NetUnitMode.Bytes) Assert.Equal(text, store.Read("net.unitMode"));
    }

    [Theory]
    [InlineData("BITS1024", NetUnitMode.Bits1024)]
    [InlineData("Bytes1000", NetUnitMode.Bytes1000)]
    [InlineData("Bits", NetUnitMode.Bits)]
    [InlineData("nonsense", NetUnitMode.Bytes)]
    [InlineData("", NetUnitMode.Bytes)]
    public void S29_StoredText_IgnoresCase_UnknownIsBytes(string text, NetUnitMode expected)
    {
        var store = new FakeAppSettingsStore();
        store.Write("net.unitMode", text);

        Assert.Equal(expected, NewVm(store).NetUnitMode);
    }
}
