// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

namespace OpenTurzx.App.ViewModels;

public enum StartupStep { Settings, Devices, Displays, Autostart, Sensors }

/// <summary>Splash progress over the fixed startup steps. A failed or timed-out step is completed too.
/// <see cref="Complete"/> may be called from any thread; <see cref="Changed"/> is raised on that thread.</summary>
public sealed class StartupProgress
{
    // Indexed by StartupStep.
    private static readonly (string Category, string Step)[] Keys =
    {
        ("splash.cat.loading", "splash.step.settings"),
        ("splash.cat.loading", "splash.step.devices"),
        ("splash.cat.searching", "splash.step.displays"),
        ("splash.cat.checking", "splash.step.autostart"),
        ("splash.cat.checking", "splash.step.sensors"),
    };

    private readonly Func<string, string> _text;
    private readonly object _gate = new();
    private readonly bool[] _done = new bool[Keys.Length];

    public StartupProgress(Func<string, string> loc) => _text = loc;

    public event Action? Changed;

    public double Fraction
    {
        get { lock (_gate) return (double)_done.Count(d => d) / _done.Length; }
    }

    public string Category => _text(Keys[Current].Category);

    public string Step => _text(Keys[Current].Step);

    public bool IsComplete
    {
        get { lock (_gate) return !_done.Contains(false); }
    }

    // First unfinished step; the last one once everything is done.
    private int Current
    {
        get
        {
            lock (_gate)
            {
                var first = Array.IndexOf(_done, false);
                return first < 0 ? _done.Length - 1 : first;
            }
        }
    }

    public void Complete(StartupStep step)
    {
        lock (_gate)
        {
            if (_done[(int)step])
                return;
            _done[(int)step] = true;
        }

        Changed?.Invoke();
    }
}
