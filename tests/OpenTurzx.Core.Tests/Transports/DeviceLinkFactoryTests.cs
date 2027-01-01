// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 0.1 (transport choice), 1.1 (candidate address), 2.1 / 3.1 (IO seams). Fake IO only, no hardware.
// RED: DeviceLinkFactory.cs is signature-only; tests are expected to fail with NotImplementedException.
// Jpeg/png/clock are only stored by the transport constructors, so the tests pass null for them.
public class DeviceLinkFactoryTests
{
    private sealed class FakePort : ISerialPort
    {
        public bool Open(SerialPortSettings settings) => false;
        public void Close() { }
        public bool Write(byte[] data, int timeoutMs) => false;
        public byte[] Read(int length, int timeoutMs) => Array.Empty<byte>();
    }

    private sealed class FakeBulk : IBulkDevice
    {
        public bool Open() => false;
        public void Close() { }
        public IBulkEndpoint? Endpoint => null;
    }

    private sealed class FakeHid : IHidDevice
    {
        public bool Write(byte[] report) => false;
        public byte[]? Read(int length, int timeoutMs) => null;
    }

    private sealed class NoDelay : IDelay
    {
        public List<int> Sleeps { get; } = new();
        public void Sleep(int ms) => Sleeps.Add(ms);
    }

    private sealed class NoRestart : IUsbDeviceRestarter
    {
        public bool Restart() => false;
    }

    // Records every address the factory hands to each IO seam.
    private sealed class Recorder
    {
        public List<string> SerialAddresses { get; } = new();
        public List<string> CompanionAddresses { get; } = new();
        public List<string> BulkAddresses { get; } = new();
        public List<string> HidAddresses { get; } = new();
    }

    private static DeviceLinkFactory Build(Recorder r) => Build(r, null, new NoDelay());

    private static DeviceLinkFactory Build(Recorder r, IPanelUsbRestarter? panelRestarter, IDelay delay) => new(
        a => { r.SerialAddresses.Add(a); return new FakePort(); },
        c => { r.CompanionAddresses.Add(c.Address); return new FakePort(); },
        a => { r.BulkAddresses.Add(a); return new FakeBulk(); },
        a => { r.HidAddresses.Add(a); return new FakeHid(); },
        delay,
        new NoRestart(),
        null!,
        null!,
        null!,
        new FrameDeviceSettings(),
        null,
        panelRestarter);

    // T1257: records the id handed to the panel restarter.
    private sealed class RecordingPanel : IPanelUsbRestarter
    {
        public List<string?> Calls { get; } = new();
        public bool Restart(string? pnpInstanceId) { Calls.Add(pnpInstanceId); return true; }
    }

    [Fact]
    public void Serial_candidate_creates_SerialTransport_and_passes_COM_address_to_port_factory()
    {
        var r = new Recorder();
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SN1", "COM7");

        IDeviceLink link = Build(r).Create(candidate);

        Assert.IsType<SerialTransport>(link);
        Assert.Equal(new[] { "COM7" }, r.SerialAddresses);
        Assert.Single(r.CompanionAddresses);
        Assert.Empty(r.BulkAddresses);
        Assert.Empty(r.HidAddresses);
    }

    // T1257: the serial panel is restarted by its PnP instance id, never by the COM address.
    [Fact]
    public void Serial_link_restarts_panel_by_pnp_instance_id_not_com_address()
    {
        var r = new Recorder();
        var delay = new NoDelay();
        var panel = new RecordingPanel();
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SN1", "COM7")
        {
            PnpInstanceId = @"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2",
        };

        var link = Build(r, panel, delay).Create(candidate);

        Assert.IsType<SerialTransport>(link);
        Assert.Equal(new[] { "COM7" }, r.SerialAddresses);
        link.Open();
        // Open() restarts on connect tries 2 and 4 -> two scoped calls with the same id.
        Assert.Equal(
            new[] { candidate.PnpInstanceId, candidate.PnpInstanceId },
            panel.Calls);
        Assert.DoesNotContain("COM7", panel.Calls);
    }

    // T1257: without a PnP id the scoped restarter reports failure and never restarts all panels.
    [Fact]
    public void Serial_link_without_pnp_id_reports_restart_false_and_never_falls_back()
    {
        var r = new Recorder();
        var delay = new NoDelay();
        var panel = new RecordingPanel();
        var candidate = new DeviceCandidate(TransportChoice.Serial, 0x1A86, 0x5722, "SN1", "COM7");

        var link = Build(r, panel, delay).Create(candidate);

        link.Open();
        // Null id -> Restart(null) on both connect tries; never the unscoped restart-all path.
        Assert.Equal(new string?[] { null, null }, panel.Calls);
    }

    [Fact]
    public void Wch_candidate_creates_WchTransport_and_passes_device_path_to_bulk_factory()
    {
        var r = new Recorder();
        var candidate = new DeviceCandidate(TransportChoice.Wch, 0x43A8, 0x0E61, "SN2", @"\\?\usb#vid_43a8&pid_0e61#SN2");

        IDeviceLink link = Build(r).Create(candidate);

        Assert.IsType<WchTransport>(link);
        Assert.Equal(new[] { candidate.Address }, r.BulkAddresses);
        Assert.Empty(r.SerialAddresses);
        Assert.Empty(r.HidAddresses);
    }

    [Fact]
    public void Dev207_candidate_creates_Transport207_and_passes_device_path_to_bulk_factory()
    {
        var r = new Recorder();
        var candidate = new DeviceCandidate(TransportChoice.Dev207, 0x1CBE, 0x0088, "SN3", @"\\?\usb#vid_1cbe&pid_0088#SN3");

        IDeviceLink link = Build(r).Create(candidate);

        Assert.IsType<Transport207>(link);
        Assert.Equal(new[] { candidate.Address }, r.BulkAddresses);
        Assert.Empty(r.SerialAddresses);
        Assert.Empty(r.HidAddresses);
    }

    [Fact]
    public void HidModeSwitch_candidate_creates_HidModeSwitch_and_passes_device_path_to_hid_factory()
    {
        var r = new Recorder();
        var candidate = new DeviceCandidate(TransportChoice.HidModeSwitch, 0x1A86, 0xAD11, "SN4", @"\\?\hid#vid_1a86&pid_ad11#SN4");

        IDeviceLink link = Build(r).Create(candidate);

        Assert.IsType<HidModeSwitch>(link);
        Assert.Equal(new[] { candidate.Address }, r.HidAddresses);
        Assert.Empty(r.SerialAddresses);
        Assert.Empty(r.BulkAddresses);
    }
}
