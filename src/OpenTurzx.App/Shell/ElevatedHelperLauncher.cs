// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Helper;
using OpenTurzx.Core.Shell;
using OpenTurzx.Core.Telemetry.Providers;

namespace OpenTurzx.App.Shell;

// S08 sec 2.2.1 HLP5/HLP8/HLP9: launches the elevated helper through the IElevatedLauncher seam, connects the pipe
// client, and stops it on exit. Win32 error 1223 = Declined; no relaunch until MarkExplicitEnable.
public sealed class ElevatedHelperLauncher : ISensorHelperLauncher, IHelperHost
{
    private const int ErrorCancelled = 1223;
    private const string HelperExeName = "OpenTURZX.Helper.exe";

    private readonly IElevatedLauncher _launcher;
    private readonly string _appDirectory;
    private readonly int _parentPid;
    private readonly string _userSid;
    private readonly Func<string> _nonceFactory;
    private readonly IHelperPipeConnector _connector;
    private readonly string? _appBuild;
    private bool _runasFallbackPending; // S34: one runas retry after a failed permanent-task start, despite the latch
    private bool _runasFallbackUsed;
    private readonly object _gate = new();
    private readonly object _launchGate = new();
    private readonly HelperFpsClient _fans;
    private string? _nonce;
    private volatile bool _declined;
    private volatile bool _failed; // launch/handshake failure: latched for the session (no automatic relaunch)
    private HelperFpsClient? _client;
    private IElevatedProcess? _process;
    private HelperLinkState _state = HelperLinkState.Disconnected;

    public ElevatedHelperLauncher(IElevatedLauncher launcher, IHelperPipeConnector connector, string appDirectory,
        int parentPid, string userSid, Func<string> nonceFactory)
        : this(launcher, connector, appDirectory, parentPid, userSid, nonceFactory, null)
    {
    }

    // appBuild (S34 Design 5): non-null -> a task-started helper whose hello build differs is replaced by a local runas helper.
    public ElevatedHelperLauncher(IElevatedLauncher launcher, IHelperPipeConnector connector, string appDirectory,
        int parentPid, string userSid, Func<string> nonceFactory, string? appBuild)
    {
        _connector = connector;
        _appBuild = appBuild;
        _launcher = launcher;
        _appDirectory = appDirectory;
        _parentPid = parentPid;
        _userSid = userSid;
        _nonceFactory = nonceFactory;
        _fans = new HelperFpsClient(connector);
    }

    public HelperLinkState State
    {
        get { lock (_gate) return _client?.State ?? _state; }
    }

    public string? UnavailableReason { get; private set; }

    // Stable fan-sensor client (unbound until the helper is launched); callers set FpsDemand/FanDemand before RequestElevationAsync.
    public HelperFpsClient Fans => _fans;

    // The connected client (IFpsSource) or null when no helper link exists.
    public HelperFpsClient? Client
    {
        get { lock (_gate) return _client; }
    }

    public void MarkExplicitEnable()
    {
        lock (_gate) _declined = false;
    }

    public Task<ElevationOutcome> RequestElevationAsync()
    {
        // Serialised, but never under _gate: the UAC prompt may block for a long time and State/Client are read by other threads.
        lock (_launchGate)
        {
            return Task.FromResult(Request());
        }
    }

    private ElevationOutcome Request()
    {
        if (_declined) return ElevationOutcome.Declined;
        bool forceRunas = false;
        if (_failed)
        {
            if (!_runasFallbackPending) return ElevationOutcome.Declined;
            _runasFallbackPending = false;
            _failed = false;
            forceRunas = true;
        }
        if (Client?.State == HelperLinkState.Connected) return ElevationOutcome.Granted;
        return Attempt(forceRunas, null);
    }

    private ElevationOutcome Attempt(bool forceRunas, string? successNote)
    {
        _nonce ??= _nonceFactory();
        var request = new ElevatedLaunchRequest(
            Path.Combine(_appDirectory, HelperExeName),
            $"--pipe-nonce {_nonce} --parent-pid {_parentPid} --user-sid {_userSid}", forceRunas);
        var result = _launcher.Launch(request);

        if (result.Win32Error == ErrorCancelled)
        {
            _declined = true;
            _fans.SetFanStatus(FanStatus.Declined);
            return ElevationOutcome.Declined;
        }

        if (result.Win32Error != 0 || result.Process is null)
        {
            // HLP6: no PID from the launch -> helper path refused.
            return Unavailable($"helper launch failed (Win32 error {result.Win32Error})");
        }

        // S34 Design 4: server identity (elevated + Program Files image) is verified only for the task path; runas keeps the HLP6 PID check.
        if (_connector is IVerifyingHelperPipeConnector verifying) verifying.VerifyIdentity = result.ViaTask;
        string pipe = $"OpenTURZX.Helper.{_userSid}.{_nonce}";
        var client = _fans;
        client.ExpectedBuild = result.ViaTask ? _appBuild : null;
        client.Bind(result.Process, pipe, _nonce);
        if (!client.Connect())
        {
            bool mismatch = client.BuildMismatch;
            client.Close();
            try { result.Process.Kill(); } catch (Exception) { /* already gone, or elevated: helper exits with its parent */ }
            if (result.ViaTask && !forceRunas && !_runasFallbackUsed)
            {
                _runasFallbackUsed = true;
                if (mismatch) return Attempt(true, "update-needed");
                var outcome = Unavailable("helper handshake failed");
                _runasFallbackPending = true;
                return outcome;
            }
            return Unavailable("helper handshake failed");
        }

        lock (_gate)
        {
            _client = client;
            _process = result.Process;
            UnavailableReason = successNote;
        }
        return ElevationOutcome.Granted;
    }

    private ElevationOutcome Unavailable(string reason)
    {
        _failed = true;
        lock (_gate)
        {
            _client = null;
            _state = HelperLinkState.HelperUnavailable;
            UnavailableReason = reason;
        }
        return ElevationOutcome.Declined;
    }

    // HLP9: send stop, close the pipe. Kill-after-2s last resort needs a process-exit seam (real adapter, later).
    public void Stop()
    {
        lock (_gate)
        {
            var process = _process;
            _client?.Stop();
            _client = null;
            _process = null;
            if (process is not null)
            {
                bool exited = process is IElevatedProcessExit exit && exit.WaitForExit(TimeSpan.FromSeconds(2));
                if (!exited && process is IElevatedProcessExit) process.Kill();
            }
            _state = HelperLinkState.Disconnected;
        }
    }
}

// S34 Design 4: connector that can skip the server-identity check (runas path keeps the HLP6 PID check only).
public interface IVerifyingHelperPipeConnector : IHelperPipeConnector
{
    bool VerifyIdentity { get; set; }
}
