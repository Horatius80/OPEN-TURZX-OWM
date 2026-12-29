// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.Shell;

// S08 2.3 / S09 3.1 / S01 0: IDeviceSource over Core DeviceRuntime.
public sealed class RuntimeDeviceSource : IDeviceSource
{
    private readonly DeviceRuntime _runtime;
    private readonly Func<string, bool>? _forget;

    private readonly Func<IReadOnlyList<(string Id, string Name)>>? _known;

    public RuntimeDeviceSource(DeviceRuntime runtime, Func<string, bool>? forget = null,
        Func<IReadOnlyList<(string Id, string Name)>>? known = null)
    {
        _runtime = runtime;
        _forget = forget;
        _known = known;
        _runtime.DevicesChanged += OnDevicesChanged;
    }

    public IReadOnlyList<DeviceInfo> Devices
    {
        get
        {
            var rows = _runtime.Devices.Select(ToDeviceInfo).ToList();
            if (_known is not null)
            {
                // S09: the runtime drops lost slots, so known absent ids are appended here; read on every call.
                var attached = rows.Select(r => r.Id).ToHashSet();
                rows.AddRange(_known().Where(k => !attached.Contains(k.Id))
                    .Select(k => new DeviceInfo(k.Id, k.Name, DeviceConnectionState.Disconnected, 0)));
            }
            return rows;
        }
    }

    public bool CompanionOnly => _runtime.CompanionOnly;

    public event EventHandler? Changed;

    public bool Forget(string id)
    {
        // Attached devices: runtime manages them, delegate never called.
        if (_runtime.Devices.Any(e => e.Id == id)) return false;
        if (_forget is null) return false;
        bool result = _forget(id);
        if (result) OnDevicesChanged();
        return result;
    }

    private static DeviceInfo ToDeviceInfo(DeviceRuntimeEntry e)
    {
        bool hasIds = TryParseVidPid(e.Code, out int vid, out int pid);
        return new DeviceInfo(
            e.Id,
            e.Name,
            Map(e.State),
            0,
            Code: e.Code,
            PanelName: e.PanelName,
            IsDesktopCapable: hasIds && UsbIdTable.IsDesktopCapable(vid, pid),
            IsDesktopMode: hasIds && UsbIdTable.Resolve(vid, pid) == TransportChoice.HidModeSwitch);
    }

    internal static bool TryParseVidPid(string? code, out int vid, out int pid)
    {
        vid = 0;
        pid = 0;
        if (string.IsNullOrEmpty(code)) return false;
        int vi = code.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        int pi = code.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
        if (vi < 0 || pi < 0 || vi + 8 > code.Length || pi + 8 > code.Length) return false;
        return int.TryParse(code.AsSpan(vi + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out vid)
            && int.TryParse(code.AsSpan(pi + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }

    private static DeviceConnectionState Map(DeviceRuntimeState s) => s switch
    {
        DeviceRuntimeState.Connecting => DeviceConnectionState.Connecting,
        DeviceRuntimeState.Connected => DeviceConnectionState.Connected,
        DeviceRuntimeState.Reconnecting => DeviceConnectionState.Reconnecting,
        DeviceRuntimeState.Busy => DeviceConnectionState.Busy,
        DeviceRuntimeState.Disconnected => DeviceConnectionState.Disconnected,
        DeviceRuntimeState.Off => DeviceConnectionState.Off,
        _ => DeviceConnectionState.Disconnected,
    };

    private void OnDevicesChanged()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) Changed?.Invoke(this, EventArgs.Empty);
        else d.BeginInvoke(new Action(() => Changed?.Invoke(this, EventArgs.Empty)));
    }
}
