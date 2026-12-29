// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T243 / M6 items 1,2,4: not-connected link + help state in DeviceListViewModel.
public class NotConnectedHelpTests
{
    private static DeviceInfo Dev(string id) => new(id, "Panel " + id, DeviceConnectionState.Connected, 0);

    [Fact]
    public void Link_VisibleAtZero_HiddenAtOneAndTwo()
    {
        Assert.True(new DeviceListViewModel(new MutableDeviceSource(), new FakeDialogService()).NotConnectedLinkVisible);
        Assert.False(new DeviceListViewModel(new MutableDeviceSource(Dev("a")), new FakeDialogService()).NotConnectedLinkVisible);
        Assert.False(new DeviceListViewModel(new MutableDeviceSource(Dev("a"), Dev("b")), new FakeDialogService()).NotConnectedLinkVisible);
    }

    [Fact]
    public void AddDevice_HidesLink_AndRaises()
    {
        var src = new MutableDeviceSource();
        var list = new DeviceListViewModel(src, new FakeDialogService());
        var raised = new List<string?>();
        list.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        src.Add(Dev("a"));

        Assert.False(list.NotConnectedLinkVisible);
        Assert.Contains(nameof(DeviceListViewModel.NotConnectedLinkVisible), raised);
    }

    [Fact]
    public void RemoveLastDevice_ShowsLink()
    {
        var src = new MutableDeviceSource(Dev("a"));
        var list = new DeviceListViewModel(src, new FakeDialogService());

        src.Remove("a");

        Assert.True(list.NotConnectedLinkVisible);
    }

    [Fact]
    public void ShowHelp_ClearsSelection_AndShowsHelp()
    {
        var src = new MutableDeviceSource(Dev("a"));
        var list = new DeviceListViewModel(src, new FakeDialogService());
        list.Select(0);

        list.ShowNotConnectedHelp();

        Assert.Null(list.SelectedDeviceId);
        Assert.Null(list.Detail);
        Assert.True(list.NotConnectedHelpVisible);
    }

    [Fact]
    public void ShowHelpCommand_ShowsHelp()
    {
        var list = new DeviceListViewModel(new MutableDeviceSource(), new FakeDialogService());

        list.ShowNotConnectedHelpCommand.Execute(null);

        Assert.True(list.NotConnectedHelpVisible);
    }

    [Fact]
    public void Help_AutoClosesWhenDeviceAttaches()
    {
        var src = new MutableDeviceSource();
        var list = new DeviceListViewModel(src, new FakeDialogService());
        list.ShowNotConnectedHelp();

        src.Add(Dev("a"));

        Assert.False(list.NotConnectedHelpVisible);
    }

    [Fact]
    public void SelectValid_ClosesHelp_SelectInvalid_KeepsHelp()
    {
        var src = new MutableDeviceSource(Dev("a"));
        var list = new DeviceListViewModel(src, new FakeDialogService());
        list.ShowNotConnectedHelp();
        list.Select(-1);
        Assert.True(list.NotConnectedHelpVisible);

        list.Select(0);

        Assert.False(list.NotConnectedHelpVisible);
    }
}

internal sealed class MutableDeviceSource : IDeviceSource
{
    private readonly List<DeviceInfo> _devices;

    public MutableDeviceSource(params DeviceInfo[] devices) => _devices = devices.ToList();

    public IReadOnlyList<DeviceInfo> Devices => _devices;

    public event EventHandler? Changed;

    public bool Forget(string id) => Remove(id);

    public void Add(DeviceInfo info)
    {
        _devices.Add(info);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Remove(string id)
    {
        var removed = _devices.RemoveAll(d => d.Id == id) > 0;
        Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }
}
