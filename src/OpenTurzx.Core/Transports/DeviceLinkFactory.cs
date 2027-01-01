// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.Core.Transports;

// T1224: scoped restart for a specific panel instance.
public interface IPanelUsbRestarter
{
    bool Restart(string? pnpInstanceId);
}

// S01 0.1 (transport choice), 1.1 (candidate address), 2.1 (serial), 3.1 (HID).
// Raw IO is injected as factories keyed by the candidate address; Serial also needs a companion port.
public sealed class DeviceLinkFactory
{
    private readonly Func<string, ISerialPort> _serialPorts;
    private readonly Func<DeviceCandidate, ISerialPort> _companionPorts;
    private readonly Func<string, IBulkDevice> _bulkDevices;
    private readonly Func<string, IHidDevice> _hidDevices;
    private readonly IDelay _delay;
    private readonly IUsbDeviceRestarter _restarter;
    private readonly FrameDeviceSettings _settings;
    private readonly IJpegEncoder _jpeg;
    private readonly IPngEncoder _png;
    private readonly ILocalClock _clock;
    private readonly OpenTurzx.Core.Logging.RollingLog? _log;
    private readonly IPanelUsbRestarter? _panelRestarter;

    public DeviceLinkFactory(
        Func<string, ISerialPort> serialPorts,
        Func<DeviceCandidate, ISerialPort> companionPorts,
        Func<string, IBulkDevice> bulkDevices,
        Func<string, IHidDevice> hidDevices,
        IDelay delay,
        IUsbDeviceRestarter restarter,
        IJpegEncoder jpeg,
        IPngEncoder png,
        ILocalClock clock,
        FrameDeviceSettings settings,
        OpenTurzx.Core.Logging.RollingLog? log = null,
        IPanelUsbRestarter? panelRestarter = null)
    {
        _serialPorts = serialPorts;
        _companionPorts = companionPorts;
        _bulkDevices = bulkDevices;
        _hidDevices = hidDevices;
        _delay = delay;
        _restarter = restarter;
        _settings = settings;
        _jpeg = jpeg;
        _png = png;
        _clock = clock;
        _log = log;
        _panelRestarter = panelRestarter;
    }

    // Serial -> SerialTransport, Wch -> WchTransport, Dev207 -> Transport207, HidModeSwitch -> HidModeSwitch.
    public IDeviceLink Create(DeviceCandidate candidate)
    {
        switch (candidate.Transport)
        {
            case TransportChoice.Serial:
                // T1224: scoped restart when panelRestarter is available; falls back to unscoped.
                var serialRestarter = _panelRestarter != null
                    ? new ScopedRestarter(_panelRestarter, candidate.PnpInstanceId)
                    : _restarter;
                // S01 2.9 A5: the companion seam resolves the sibling port by USB location group.
                return new SerialTransport(_serialPorts(candidate.Address), _companionPorts(candidate), _delay, serialRestarter, _settings)
                {
                    Panel = SerialPanelTable.ByUsbId(candidate.Vid, candidate.Pid),
                    Log = _log,
                };
            case TransportChoice.Wch:
                return new WchTransport(_bulkDevices(candidate.Address), _delay, _settings);
            case TransportChoice.Dev207:
                return new Transport207(_bulkDevices(candidate.Address), _delay, _jpeg, _png, candidate.Pid, _settings, _clock);
            case TransportChoice.HidModeSwitch:
                return new HidModeSwitch(_hidDevices(candidate.Address));
            default:
                throw new ArgumentOutOfRangeException(nameof(candidate));
        }
    }

    // T1224: routes Restart() to the scoped panel restarter with the candidate PnP instance id.
    private sealed class ScopedRestarter : IUsbDeviceRestarter
    {
        private readonly IPanelUsbRestarter _panel;
        private readonly string? _pnpInstanceId;
        public ScopedRestarter(IPanelUsbRestarter panel, string? pnpInstanceId) { _panel = panel; _pnpInstanceId = pnpInstanceId; }
        public bool Restart() => _panel.Restart(_pnpInstanceId);
    }
}
