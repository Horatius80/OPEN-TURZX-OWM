// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S08 2.3 / S09 3.1 / S01 0: IDeviceSource over Core DeviceRuntime. Headless: fake scan, link and scheduler; no hardware.
[Collection("Views")]
public sealed class RuntimeDeviceSourceTests
{
    private static readonly DeviceCandidate Panel = new(TransportChoice.Serial, 0x1234, 0x5678, "SN1", "COM3");

    [Fact]
    public void Devices_MapsIdNameAndConnectedState_FromRuntimeEntry()
    {
        var rt = Runtime(() => new[] { Panel }, _ => new FakeLink(() => true));
        var source = new RuntimeDeviceSource(rt);

        rt.StartDiscovery();

        DeviceInfo info = Assert.Single(source.Devices);
        Assert.Equal("Serial:SN1", info.Id);
        Assert.Equal("Serial 1234:5678", info.Name);
        Assert.Equal(DeviceConnectionState.Connected, info.State);
    }

    [Fact]
    public void Devices_Maps68InchCode_FromRuntimeEntry()
    {
        var panel68 = new DeviceCandidate(TransportChoice.Serial, 0x1CBE, 0x0068, "SN1", "COM3");
        var rt = Runtime(() => new[] { panel68 }, _ => new FakeLink(() => true));
        var source = new RuntimeDeviceSource(rt);

        rt.StartDiscovery();

        DeviceInfo info = Assert.Single(source.Devices);
        Assert.Equal("VID_1CBE&PID_0068", info.Code);
    }

    // T765: the panel name of the opened link rides along on DeviceInfo, separate from the display Name.
    [Fact]
    public void Devices_CarriesPanelName_FromRuntimeEntry()
    {
        var rt = Runtime(() => new[] { Panel }, _ => new IdentFakeLink(() => true, "88inch"));
        var source = new RuntimeDeviceSource(rt);

        rt.StartDiscovery();

        DeviceInfo info = Assert.Single(source.Devices);
        Assert.Equal("88inch", info.PanelName);
        Assert.Equal("Serial 1234:5678", info.Name);
    }

    [Fact]
    public void Devices_MapsConnectingState_WhileLinkIsOpening()
    {
        RuntimeDeviceSource? source = null;
        DeviceConnectionState? seen = null;
        var rt = Runtime(() => new[] { Panel }, _ => new FakeLink(() =>
        {
            seen = source!.Devices.Single().State;
            return true;
        }));
        source = new RuntimeDeviceSource(rt);

        rt.StartDiscovery();

        Assert.NotNull(seen);
        Assert.Equal(DeviceConnectionState.Connecting, seen!.Value);
        Assert.Equal(DeviceConnectionState.Connected, source.Devices.Single().State);
    }

    [Fact]
    public void Devices_MapsReconnectingState_WhenLinkOpenFails()
    {
        var rt = Runtime(() => new[] { Panel }, _ => new FakeLink(() => false));
        var source = new RuntimeDeviceSource(rt);

        rt.StartDiscovery();

        Assert.Equal(DeviceConnectionState.Reconnecting, Assert.Single(source.Devices).State);
    }

    [Fact]
    public void Changed_IsRaised_WhenRuntimeDevicesChange()
    {
        var candidates = new List<DeviceCandidate>();
        var rt = Runtime(() => candidates, _ => new FakeLink(() => true));
        var source = new RuntimeDeviceSource(rt);
        int changed = 0;
        source.Changed += (_, _) => changed++;

        candidates.Add(Panel);
        rt.StartDiscovery();
        FlushAppDispatcher();

        Assert.True(changed > 0, "IDeviceSource.Changed was not raised on DevicesChanged");
        Assert.Single(source.Devices);
    }

    [Fact]
    public void DeviceListViewModel_ShowsEmptyState_WhenRuntimeHasNoDevices()
    {
        var rt = Runtime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException("no link expected"));
        var vm = new DeviceListViewModel(new RuntimeDeviceSource(rt), new NoDialogs());

        rt.StartDiscovery();

        Assert.Empty(vm.Rows);
        Assert.True(vm.EmptyVisible, "Dev.Empty must be visible with no runtime devices");
    }

    [Fact]
    public void DeviceListViewModel_ShowsRow_ForRuntimeDevice()
    {
        var rt = Runtime(() => new[] { Panel }, _ => new FakeLink(() => true));
        var vm = new DeviceListViewModel(new RuntimeDeviceSource(rt), new NoDialogs());

        rt.StartDiscovery();
        FlushAppDispatcher();

        Assert.False(vm.EmptyVisible);
        DeviceRowViewModel row = Assert.Single(vm.Rows);
        Assert.Equal("Serial:SN1", row.Id);
        Assert.Equal("Serial 1234:5678", row.Name);
    }

    // --- T634: Forget delegate tests ---

    [Fact]
    public void Forget_AttachedDevice_ReturnsFalse_AndDoesNotCallDelegate()
    {
        bool delegateCalled = false;
        var rt = Runtime(() => new[] { Panel }, _ => new FakeLink(() => true));
        var source = new RuntimeDeviceSource(rt, _ => { delegateCalled = true; return true; });

        rt.StartDiscovery();

        // "Serial:SN1" is attached -> Forget returns false, delegate not called.
        Assert.False(source.Forget("Serial:SN1"));
        Assert.False(delegateCalled, "Forget must not call the delegate for an attached device");
    }

    [Fact]
    public void Forget_AbsentDevice_DelegateReturnsTrue_ReturnsTrue_AndRaisesChangedOnce()
    {
        using var app = OpenTurzx.App.Tests.Views.UiSession.OnApplicationThread();
        var rt = Runtime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException("no link"));
        var source = new RuntimeDeviceSource(rt, _ => true);
        int changed = 0;
        source.Changed += (_, _) => changed++;

        bool result = source.Forget("Serial:SN1");
        FlushAppDispatcher();

        Assert.True(result, "Forget must return the delegate result when delegate returns true");
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Forget_AbsentDevice_DelegateReturnsFalse_ReturnsFalse_AndDoesNotRaiseChanged()
    {
        var rt = Runtime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException("no link"));
        var source = new RuntimeDeviceSource(rt, _ => false);
        int changed = 0;
        source.Changed += (_, _) => changed++;

        bool result = source.Forget("Serial:SN1");

        Assert.False(result, "Forget must return the delegate result when delegate returns false");
        Assert.Equal(0, changed);
    }

    [Fact]
    public void Forget_NoDelegate_ReturnsFalse()
    {
        var rt = Runtime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException("no link"));
        var source = new RuntimeDeviceSource(rt);

        bool result = source.Forget("Serial:SN1");

        Assert.False(result, "Forget must return false when no delegate is set");
    }

    [Fact]
    public void KnownAbsentDevice_ListedAsDisconnected_WithStoredName()
    {
        var rt = Runtime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException("no link"));
        var source = new RuntimeDeviceSource(rt, known: () => new[] { ("Serial:GONE", "My Panel") });

        rt.StartDiscovery();

        DeviceInfo info = Assert.Single(source.Devices);
        Assert.Equal("Serial:GONE", info.Id);
        Assert.Equal("My Panel", info.Name);
        Assert.Equal(DeviceConnectionState.Disconnected, info.State);
        Assert.Null(info.Code);
    }

    [Fact]
    public void AttachedDevice_ListedOnce()
    {
        var rt = Runtime(() => new[] { Panel }, _ => new FakeLink(() => true));
        var source = new RuntimeDeviceSource(rt,
            known: () => new[] { ("Serial:SN1", "Stale Name"), ("Serial:GONE", "Other") });

        rt.StartDiscovery();

        IReadOnlyList<DeviceInfo> devices = source.Devices;
        Assert.Equal(2, devices.Count);
        DeviceInfo attached = Assert.Single(devices, d => d.Id == "Serial:SN1");
        Assert.Equal("Serial 1234:5678", attached.Name);
        Assert.Equal(DeviceConnectionState.Connected, attached.State);
        DeviceInfo gone = Assert.Single(devices, d => d.Id == "Serial:GONE");
        Assert.Equal(DeviceConnectionState.Disconnected, gone.State);
    }

    [Fact]
    public void Known_ReturnsEmpty_NoExtraRows()
    {
        var rt = Runtime(() => Array.Empty<DeviceCandidate>(), _ => throw new InvalidOperationException("no link"));
        var source = new RuntimeDeviceSource(rt, known: () => Array.Empty<(string Id, string Name)>());

        rt.StartDiscovery();

        Assert.Empty(source.Devices);
    }

    // Product marshals Changed via Application.Current.Dispatcher.BeginInvoke when an Application leaked from another
    // test class exists; drain that queue (Background runs after the Normal-priority marshal) before asserting.
    private static void FlushAppDispatcher()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) return;
        d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Background, default, TimeSpan.FromSeconds(10));
    }

    private static DeviceRuntime Runtime(Func<IReadOnlyList<DeviceCandidate>> scan, Func<DeviceCandidate, IDeviceLink> links) =>
        new(scan, links, new NoopScheduler());

    // Every() never fires: StartDiscovery's immediate Tick is the only scan, so tests are deterministic.
    private sealed class NoopScheduler : IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Handle();

        private sealed class Handle : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class FakeLink : IDeviceLink
    {
        private readonly Func<bool> _open;

        public FakeLink(Func<bool> open) => _open = open;

        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public bool Open() => _open();
        public void Close() { }
        public bool SetBrightness(int percent) => false;
        public bool SetRotation(int degrees) => false;
        public bool PowerOff() => false;
        public bool Wake() => false;
        public bool Send(FrameDecisionKind kind, byte[] payload) => false;
    }

    // T765: a link that reports its panel identity (IDeviceIdentity), so the runtime can surface the name.
    private sealed class IdentFakeLink : IDeviceLink, IDeviceIdentity
    {
        private readonly Func<bool> _open;
        private readonly string _panel;

        public IdentFakeLink(Func<bool> open, string panel) { _open = open; _panel = panel; }

        public DeviceTransportKind Kind => DeviceTransportKind.Serial;
        public int MinPeriodMs => 0;
        public string? PanelName => _panel;
        public string? RomVersion => null;
        public bool Open() => _open();
        public void Close() { }
        public bool SetBrightness(int percent) => false;
        public bool SetRotation(int degrees) => false;
        public bool PowerOff() => false;
        public bool Wake() => false;
        public bool Send(FrameDecisionKind kind, byte[] payload) => false;
    }

    [Theory]
    [InlineData(0x1CBE, 0x0088, true, false)]
    [InlineData(0x1CBE, 0x0005, false, false)]
    [InlineData(0x0525, 0xA4A7, false, false)]
    [InlineData(0x1A86, 0xAD11, false, true)]
    public void Dm05b_RuntimeDeviceSource_SetsDesktopFlags(int vid, int pid, bool expectedCapable, bool expectedMode)
    {
        var choice = UsbIdTable.Resolve(vid, pid);
        var runtime = Runtime(
            () => new[] { new DeviceCandidate(choice, vid, pid, $"SER{pid:X4}", $"COM{pid:X4}") },
            _ => new IdentFakeLink(() => true, "88inch"));
        runtime.StartDiscovery();

        var src = new RuntimeDeviceSource(runtime);
        var dev = Assert.Single(src.Devices);
        Assert.Equal(expectedCapable, dev.IsDesktopCapable);
        Assert.Equal(expectedMode, dev.IsDesktopMode);
    }

    private sealed class NoDialogs : IDialogService
    {
        public Task<bool> ConfirmAsync(ConfirmRequest request) => Task.FromResult(false);
    }
}
