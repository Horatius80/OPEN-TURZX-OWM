// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;

namespace OpenTurzx.App.Shell;

// S09 6.1 Thm.Apply / S08 SCOPE4: persists devices[target].activeThemeId via store Load+Save,
// applies via ILiveDeviceSink.ApplyTheme, notifies DeviceSessionConfigProvider.NotifyManualApply.
internal sealed class ThemeDeviceApplier : IThemeDeviceApplier
{
    private readonly IDeviceSettingsStore _store;
    private readonly ILiveDeviceSink _sink;
    private readonly DeviceSessionConfigProvider? _provider;

    public ThemeDeviceApplier(IDeviceSettingsStore store, ILiveDeviceSink sink, DeviceSessionConfigProvider? provider)
    {
        _store = store;
        _sink = sink;
        _provider = provider;
    }

    public void ApplyManual(string deviceId, string themeId)
    {
        if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(themeId)) return;
        // Load refreshes the store's remembered theme, Save then writes the changed activeThemeId only.
        DeviceSettingsDto cur = _store.Load(deviceId);
        _store.Save(deviceId, cur with { ActiveThemeId = themeId });
        _sink.ApplyTheme(deviceId, themeId);
        _provider?.NotifyManualApply(deviceId, themeId);
    }
}
