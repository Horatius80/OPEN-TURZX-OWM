// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Weather;

namespace OpenTurzx.App.Shell;

// S08 SCOPE3 / SCOPE11: a Set.Display.Units save is pushed to live sessions and the weather service at once.
internal static class DisplayUnitsLive
{
    public static IDisposable Wire(SettingsViewModel vm, DeviceSessionManager? sessions, WeatherService? weather)
    {
        string appliedUnits = vm.GetValue("Set.Display.Units") ?? "metric";
        string appliedRefresh = vm.GetValue("Set.Display.RefreshMs") ?? "250";
        void Apply()
        {
            string units = vm.GetValue("Set.Display.Units") ?? "metric";
            string refresh = vm.GetValue("Set.Display.RefreshMs") ?? "250";
            bool unitsChanged = units != appliedUnits;
            bool refreshChanged = refresh != appliedRefresh;
            if (!unitsChanged && !refreshChanged) return;
            appliedUnits = units;
            appliedRefresh = refresh;
            // Settings are queued until flushed; persist live display toggles immediately.
            vm.FlushAsync().GetAwaiter().GetResult();
            if (unitsChanged)
            {
                sessions?.ApplyGlobalUnits(units == "imperial");
                weather?.SetDisplayUnits(units);
            }
            if (refreshChanged && int.TryParse(refresh, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int ms))
            {
                sessions?.ApplyGlobalRefreshMs(ms);
            }
        }
        void OnChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e) => Apply();
        vm.PropertyChanged += OnChanged;
        return new Handle(() => vm.PropertyChanged -= OnChanged);
    }

    private sealed class Handle : IDisposable
    {
        private Action? _dispose;
        public Handle(Action dispose) { _dispose = dispose; }
        public void Dispose() { System.Threading.Interlocked.Exchange(ref _dispose, null)?.Invoke(); }
    }
}
