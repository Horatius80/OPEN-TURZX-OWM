// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 sec 0 (rule 3), 0.1, 1.1 (WCH), 2.1 (Serial), 3.1 (HID), 4.1 (207). Fake OS enumerators, no hardware.
// RED: DeviceDiscovery.Scan is a throwing stub; every test is expected to fail with NotImplementedException.
public class DeviceDiscoveryTests
{
    private sealed class FakeUsb : IUsbDeviceEnumerator
    {
        private readonly UsbDeviceEntry[] _items;
        public FakeUsb(params UsbDeviceEntry[] items) => _items = items;
        public IEnumerable<UsbDeviceEntry> Enumerate() => _items;
    }

    private sealed class FakeSerial : ISerialPortEnumerator
    {
        private readonly SerialPortEntry[] _items;
        public FakeSerial(params SerialPortEntry[] items) => _items = items;
        public IEnumerable<SerialPortEntry> Enumerate() => _items;
    }

    private sealed class FakeHid : IHidEnumerator
    {
        private readonly HidEntry[] _items;
        public FakeHid(params HidEntry[] items) => _items = items;
        public IEnumerable<HidEntry> Enumerate() => _items;
    }

    private static DeviceDiscovery Make(UsbDeviceEntry[]? usb = null, SerialPortEntry[]? serial = null, HidEntry[]? hid = null) =>
        new(new FakeUsb(usb ?? System.Array.Empty<UsbDeviceEntry>()),
            new FakeSerial(serial ?? System.Array.Empty<SerialPortEntry>()),
            new FakeHid(hid ?? System.Array.Empty<HidEntry>()));

    // OS device path shape: \?\<BUS>#VID_XXXX&PID_YYYY#<serial>#{guid}
    private static string DevPath(string bus, string vidPid, string serial) =>
        @"\?\" + bus + "#" + vidPid + "#" + serial + "#{00000000-0000-0000-0000-000000000000}";

    [Fact]
    public void Wch_usb_entry_yields_wch_candidate_with_serial_from_third_segment()
    {
        var path = DevPath("USB", "VID_43A8&PID_0E61", "WCHSER01");

        var result = Make(usb: new[] { new UsbDeviceEntry(path, 0x43A8, 0x0E61) }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Wch, c.Transport);
        Assert.Equal(0x43A8, c.Vid);
        Assert.Equal(0x0E61, c.Pid);
        Assert.Equal("WCHSER01", c.Serial);
        Assert.Equal(path, c.Address);
    }

    [Fact]
    public void Dev207_usb_entry_yields_207_candidate_with_serial_from_third_segment()
    {
        var path = DevPath("USB", "VID_1CBE&PID_0088", "SER207X");

        var result = Make(usb: new[] { new UsbDeviceEntry(path, 0x1CBE, 0x0088) }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Dev207, c.Transport);
        Assert.Equal(0x1CBE, c.Vid);
        Assert.Equal(0x0088, c.Pid);
        Assert.Equal("SER207X", c.Serial);
        Assert.Equal(path, c.Address);
    }

    [Fact]
    public void Serial_row_device_yields_one_serial_candidate_and_suppresses_usb_duplicate()
    {
        var usbPath = DevPath("USB", "VID_1D6B&PID_A068", "CDCSER02");
        var result = Make(
            usb: new[] { new UsbDeviceEntry(usbPath, 0x1D6B, 0xA068) },
            serial: new[] { new SerialPortEntry("COM7", @"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2") }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Serial, c.Transport);
        Assert.Equal(0x1D6B, c.Vid);
        Assert.Equal(0xA068, c.Pid);
        Assert.Equal("COM7", c.Address);
    }

    // S01 ruling SID1: serial = PnP instance id segment after the last '\' (e.g. "5&1A2B3C&0&2"), not the '#' split.
    [Fact]
    public void Serial_candidate_takes_serial_from_pnp_instance_id_with_ampersands()
    {
        var result = Make(
            serial: new[] { new SerialPortEntry("COM7", @"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2") }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Serial, c.Transport);
        Assert.Equal("5&1A2B3C&0&2", c.Serial);
    }

    // T1257: serial candidates carry the PnP instance id for scoped restart; Address stays the COM name.
    [Fact]
    public void Serial_candidate_carries_pnp_instance_id_and_keeps_address_as_port_name()
    {
        var result = Make(
            serial: new[] { new SerialPortEntry("COM7", @"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2") }).Scan();

        var c = Assert.Single(result);
        Assert.Equal("COM7", c.Address);
        Assert.Equal(@"USB\VID_1D6B&PID_A068\5&1A2B3C&0&2", c.PnpInstanceId);
    }

    // T1257: an interface id (&MI_0x) is kept verbatim; no stripping or normalization.
    [Fact]
    public void Serial_candidate_keeps_mi_child_interface_id_verbatim()
    {
        var id = @"USB\VID_1D6B&PID_A068&MI_00\6&ABC&0&0000";
        var result = Make(serial: new[] { new SerialPortEntry("COM9", id) }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(id, c.PnpInstanceId);
        Assert.Equal("6&ABC&0&0000", c.Serial);
    }

    // T1257: WCH/207/HID candidates have no PnP id (null); 5-arg constructions keep compiling.
    [Fact]
    public void Non_serial_candidates_carry_null_pnp_instance_id()
    {
        var wchPath = DevPath("USB", "VID_43A8&PID_0E61", "WCHSER01");
        var hidPath = DevPath("HID", "VID_1A86&PID_AD11", "HIDSER03");

        var usb = Assert.Single(Make(usb: new[] { new UsbDeviceEntry(wchPath, 0x43A8, 0x0E61) }).Scan());
        var hid = Assert.Single(Make(hid: new[] { new HidEntry(hidPath, 0x1A86, 0xAD11) }).Scan());

        Assert.Null(usb.PnpInstanceId);
        Assert.Null(hid.PnpInstanceId);
    }

    [Fact]
    public void Serial_candidate_takes_plain_instance_id_as_serial()
    {
        var result = Make(
            serial: new[] { new SerialPortEntry("COM8", @"USB\VID_1D6B&PID_A068\ABC123") }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Serial, c.Transport);
        Assert.Equal("ABC123", c.Serial);
    }

    [Fact]
    public void Hid_mode_switch_entry_yields_hid_candidate()
    {
        var path = DevPath("HID", "VID_1A86&PID_AD11", "HIDSER03");

        var result = Make(hid: new[] { new HidEntry(path, 0x1A86, 0xAD11) }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.HidModeSwitch, c.Transport);
        Assert.Equal(0x1A86, c.Vid);
        Assert.Equal(0xAD11, c.Pid);
        Assert.Equal("HIDSER03", c.Serial);
        Assert.Equal(path, c.Address);
    }

    [Fact]
    public void Unknown_usb_entry_without_com_port_is_ignored()
    {
        var path = DevPath("USB", "VID_DEAD&PID_BEEF", "NOCOM04");

        var result = Make(usb: new[] { new UsbDeviceEntry(path, 0xDEAD, 0xBEEF) }).Scan();

        Assert.Empty(result);
    }

    [Fact]
    public void Random_com_port_without_vid_pid_is_ignored()
    {
        var result = Make(serial: new[] { new SerialPortEntry("COM1", @"ACPI\PNP0501\1") }).Scan();

        Assert.Empty(result);
    }

    [Theory]
    [InlineData(0x1D6B, 0xA068, "COM11")]
    [InlineData(0x125F, 0x7903, "COM12")]
    [InlineData(0x1A86, 0x5722, "COM13")]
    public void Unknown_usb_entry_with_com_port_in_serial_row_yields_serial(int vid, int pid, string com)
    {
        var usbPath = DevPath("USB", $"VID_{vid:X4}&PID_{pid:X4}", "ROWSER05");
        var result = Make(
            usb: new[] { new UsbDeviceEntry(usbPath, vid, pid) },
            serial: new[] { new SerialPortEntry(com, $@"USB\VID_{vid:X4}&PID_{pid:X4}\6&0&0&1") }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Serial, c.Transport);
        Assert.Equal(vid, c.Vid);
        Assert.Equal(pid, c.Pid);
        Assert.Equal(com, c.Address);
    }

    [Fact]
    public void Pnp_id_vid_pid_match_is_case_insensitive()
    {
        var result = Make(serial: new[] { new SerialPortEntry("COM21", @"usb\vid_1d6b&pid_a068\7&abc&0&2") }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.Serial, c.Transport);
        Assert.Equal(0x1D6B, c.Vid);
        Assert.Equal(0xA068, c.Pid);
        Assert.Equal("COM21", c.Address);
    }

    [Fact]
    public void Candidates_are_ordered_by_transport_then_address()
    {
        var wchB = DevPath("USB", "VID_43A8&PID_0E61", "BBBBWCH");
        var wchA = DevPath("USB", "VID_43A8&PID_0E64", "AAAAWCH");
        var dev207 = DevPath("USB", "VID_1CBE&PID_0088", "CCCC207");
        var hid = DevPath("HID", "VID_1A86&PID_AD11", "DDDDHID");

        var result = Make(
            usb: new[]
            {
                new UsbDeviceEntry(wchB, 0x43A8, 0x0E61),
                new UsbDeviceEntry(dev207, 0x1CBE, 0x0088),
                new UsbDeviceEntry(wchA, 0x43A8, 0x0E64),
            },
            serial: new[] { new SerialPortEntry("COM3", @"USB\VID_1D6B&PID_A068\8&0&0&2") },
            hid: new[] { new HidEntry(hid, 0x1A86, 0xAD11) }).Scan();

        Assert.Equal(
            new[] { dev207, wchA, wchB, "COM3", hid },
            result.Select(c => c.Address).ToArray());
        Assert.Equal(
            new[] { TransportChoice.Dev207, TransportChoice.Wch, TransportChoice.Wch, TransportChoice.Serial, TransportChoice.HidModeSwitch },
            result.Select(c => c.Transport).ToArray());
    }

    [Fact]
    public void Identical_device_paths_are_deduplicated()
    {
        var path = DevPath("USB", "VID_43A8&PID_0E61", "DUPWCH08");

        var result = Make(usb: new[]
        {
            new UsbDeviceEntry(path, 0x43A8, 0x0E61),
            new UsbDeviceEntry(path, 0x43A8, 0x0E61),
        }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(path, c.Address);
    }

    // S01 sec 0.1 (HID row = 1A86:AD11 only), 3.2 (discovery: enumerate HID devices matching table entries).
    [Fact]
    public void Hid_enumerator_returns_only_table_entry_1A86_AD11()
    {
        var mouse = DevPath("HID", "VID_046D&PID_C52B", "MOUSE09");
        var keyboard = DevPath("HID", "VID_045E&PID_07A5", "KEYB10");
        var panel = DevPath("HID", "VID_1A86&PID_AD11", "PANEL11");

        var result = Make(hid: new[]
        {
            new HidEntry(mouse, 0x046D, 0xC52B),
            new HidEntry(keyboard, 0x045E, 0x07A5),
            new HidEntry(panel, 0x1A86, 0xAD11),
        }).Scan();

        var c = Assert.Single(result);
        Assert.Equal(TransportChoice.HidModeSwitch, c.Transport);
        Assert.Equal(0x1A86, c.Vid);
        Assert.Equal(0xAD11, c.Pid);
        Assert.Equal("PANEL11", c.Serial);
        Assert.Equal(panel, c.Address);
    }
}
