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
        string applied = vm.GetValue("Set.Display.Units") ?? "metric";
        void Apply()
        {
            string units = vm.GetValue("Set.Display.Units") ?? "metric";
            if (units == applied) return;
            applied = units;
            // Settings are queued until flushed; production flushes only the theme, so persist the units here.
            vm.FlushAsync().GetAwaiter().GetResult();
            sessions?.ApplyGlobalUnits(units == "imperial");
            weather?.SetDisplayUnits(units);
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
