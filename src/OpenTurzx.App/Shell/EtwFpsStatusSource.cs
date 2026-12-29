// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Fps;
using OpenTurzx.Core.Helper;

namespace OpenTurzx.App.Shell;

// S13 sec 9 PL6: maps fps.mode + EtwFpsSource runtime facts to FpsState; Changed on Poll() (1000 ms FPS tick) when the mapped state changes.
internal sealed class EtwFpsStatusSource : IFpsStatusSource
{
    private readonly IFpsRuntimeStatus _source;
    private readonly Func<string> _fpsMode;
    private readonly IFpsHelperStatus? _helper;
    private FpsState _state = FpsState.Off;

    public EtwFpsStatusSource(IFpsRuntimeStatus source, Func<string> fpsMode)
    {
        _source = source;
        _fpsMode = fpsMode;
    }

    // S08 HLP2 / S13 PL6: helper link state joins the mapping (helper-unavailable); fps.mode off still wins.
    public EtwFpsStatusSource(IFpsRuntimeStatus source, Func<string> fpsMode, IFpsHelperStatus helper)
        : this(source, fpsMode)
    {
        _helper = helper;
    }

    public FpsState State => _state;

    public event EventHandler? Changed;

    public void Poll()
    {
        var next = Map();
        if (next == _state)
        {
            return;
        }

        _state = next;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private FpsState Map()
    {
        if (string.Equals(_fpsMode(), "off", StringComparison.OrdinalIgnoreCase))
        {
            return FpsState.Off;
        }

        switch (_source.Status)
        {
            case FpsSessionStatus.NeedsAdmin:
                if (_helper?.HelperState == HelperLinkState.HelperUnavailable)
                {
                    return FpsState.HelperUnavailable;
                }

                return FpsState.NeedsElevation;
            case FpsSessionStatus.SessionError:
            case FpsSessionStatus.UnsupportedOs:
                return FpsState.Error;
        }

        return _source.IsRunning && _source.HasTarget ? FpsState.Running : FpsState.Idle;
    }
}
