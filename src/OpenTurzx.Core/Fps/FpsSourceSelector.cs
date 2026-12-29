// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Threading.Tasks;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Fps;

// S08 sec 2.2.1 HLP1/HLP13 HLP-I4b RED stub (compile-only, CEO-authorized): in-process EtwFpsSource first, helper fallback on needs-admin.
public enum FpsSourceKind { None, InProcess, Helper }

// Seam over the App launcher (ElevatedHelperLauncher): RequestLaunch = true when the helper link is connected.
public interface IFpsHelperLink
{
    HelperLinkState State { get; }
    IFpsSource? Source { get; }
    bool RequestLaunch();
}

// Helper link state for the App status mapping (S08 HLP2, S13 PL6 helper-unavailable).
public interface IFpsHelperStatus
{
    HelperLinkState HelperState { get; }
}

public sealed class FpsSourceSelector : IFpsSource, IFpsRuntimeStatus, IFpsHelperStatus
{
    private readonly EtwFpsSource _inProcess;
    private readonly IFpsHelperLink _helper;
    private readonly Func<string> _fpsMode;
    private readonly Func<Func<Task>, Task> _launchRunner;
    private bool _demand;
    private bool _launchAttempted;
    private Task? _launchTask;
    private volatile bool _launchFaulted;
    private FpsSourceKind _active = FpsSourceKind.None;

    // launchRunner schedules the helper launch; null = inline (synchronous on the caller).
    public FpsSourceSelector(EtwFpsSource inProcess, IFpsHelperLink helper, Func<string> fpsMode, Func<Func<Task>, Task>? launchRunner = null)
    {
        _inProcess = inProcess;
        _helper = helper;
        _fpsMode = fpsMode;
        _launchRunner = launchRunner ?? (work => work());
    }

    public FpsSourceKind ActiveSource => _active;

    public HelperLinkState HelperState => _launchFaulted ? HelperLinkState.HelperUnavailable : _helper.State;

    public FpsSample Current => _active == FpsSourceKind.Helper && _helper.Source is { } hs ? hs.Current : _inProcess.Current;

    public FpsSessionStatus Status => _active == FpsSourceKind.Helper ? FpsSessionStatus.Ok : _inProcess.Status;

    public bool IsRunning => _active == FpsSourceKind.Helper || _inProcess.IsRunning;

    public bool HasTarget => _active == FpsSourceKind.Helper ? Current.Target is { Length: > 0 } : _inProcess.HasTarget;

    public void SetDemand(bool fpsKeyBound)
    {
        _demand = fpsKeyBound;
        if (!fpsKeyBound)
        {
            _launchAttempted = false;
            _launchFaulted = false;
        }
    }

    public void Tick()
    {
        bool off = string.Equals(_fpsMode(), "off", StringComparison.OrdinalIgnoreCase);
        _inProcess.SetDemand(_demand && !off);
        if (off || !_demand)
        {
            _inProcess.Tick();
            _active = FpsSourceKind.None;
            return;
        }

        if (_helper.State == HelperLinkState.Connected)
        {
            _inProcess.SetDemand(false);
            _inProcess.Tick();
            _active = FpsSourceKind.Helper;
            return;
        }

        _inProcess.Tick();
        if (_inProcess.Status == FpsSessionStatus.NeedsAdmin)
        {
            if (!_launchAttempted)
            {
                _launchAttempted = true;
                try
                {
                    _launchTask = _launchRunner(() =>
                    {
                        try
                        {
                            _helper.RequestLaunch();
                        }
                        catch
                        {
                            // Observed here; maps to helper-unavailable.
                            _launchFaulted = true;
                        }

                        return Task.CompletedTask;
                    });
                }
                catch
                {
                    _launchFaulted = true;
                }
            }

            _active = _helper.State == HelperLinkState.Connected ? FpsSourceKind.Helper : FpsSourceKind.None;
            return;
        }

        _active = _inProcess.IsRunning ? FpsSourceKind.InProcess : FpsSourceKind.None;
    }
}
