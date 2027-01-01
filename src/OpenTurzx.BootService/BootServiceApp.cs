// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Service;
using OpenTurzx.Core.Transports;
using OpenTurzx.Core.Transports.Windows;

namespace OpenTurzx.BootService;

// Each failing place and exception type is logged once, so a failure that repeats every second cannot fill the log.
internal sealed class ServiceFailureLog
{
    private readonly Action<string> _write;
    private readonly HashSet<string> _seen = new();

    public ServiceFailureLog(Action<string> write) => _write = write;

    public void Report(string place, Exception ex)
    {
        string line = $"{place} failed: {ex.GetType().Name}";
        lock (_seen)
        {
            if (_seen.Add(line)) _write(line);
        }
    }
}

// Main runtime of OpenTURZX.BootService:
// 1. Listens on Named Pipe (BootServiceProtocol.PipeName) for CLAIM / RELEASE / UPDATE / STATUS.
// 2. When Mode == Standby, opens TURZX displays and draws Logo + Live Clock + Date once per minute.
// 3. Immediately closes all USB/Serial/HID links on CLAIM (zero COM-port collision with OpenTURZX.exe).
// 4. Detects orphaned portable installations on user logon and offers WTSSendMessageW self-uninstall.
internal sealed class BootServiceApp
{
    private const int StandbyBrightnessPercent = 3;
    private readonly BootDisplayConfigStore _store;
    private readonly BootOwnershipStateMachine _state = new();
    private readonly OpenThemeRenderer _renderer = new(new GdiImageDecoder(), new GdiTextRasterizer());
    private readonly object _usbGate = new();
    private readonly StandbyPanels _panels = new(StandbyBrightnessPercent);
    private string _lastMinuteKey = string.Empty;
    private bool _orphanPromptedThisBoot;
    private CancellationTokenSource? _runCts;
    private readonly ServiceFailureLog _failures = new(line => Program.AppendInstallLog(
        Path.GetDirectoryName(BootDisplayConfigStore.DefaultServiceExePath()) ?? "", line));

    public BootServiceApp(BootDisplayConfigStore? store = null)
    {
        _store = store ?? new BootDisplayConfigStore();
    }

    public void Run(CancellationToken ct)
    {
        _runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _runCts.Token;

        var pipeTask = Task.Run(() => PipeServerLoop(token), token);
        var displayTask = Task.Run(() => DisplayLoop(token), token);

        try
        {
            Task.WaitAll(new[] { pipeTask, displayTask }, token);
        }
        catch (OperationCanceledException) { }
        finally
        {
            CloseAllLinks();
        }
    }

    public void OnSuspend()
    {
        _state.OnSuspend();
        CloseAllLinks();
    }

    public void OnResume()
    {
        _state.OnResume(IsProcessAlive);
        _lastMinuteKey = string.Empty;
    }

    public void OnUserLogon()
    {
        if (_orphanPromptedThisBoot) return;
        // Wait 15 s after logon so any autostarting OpenTURZX.exe can send CLAIM (and update moved paths) first.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(15_000, _runCts?.Token ?? CancellationToken.None).ConfigureAwait(false);
                if (_orphanPromptedThisBoot || _state.Mode == BootDisplayMode.Claimed) return;
                var cfg = _store.Load();
                if (cfg.RegisteredApps is null || cfg.RegisteredApps.Count == 0) return;
                if (_store.AnyRegisteredAppExists(p => IsAllowedAppPath(p) && File.Exists(p))) return;
                _orphanPromptedThisBoot = true;
                string example = cfg.RegisteredApps[0].ExePath;
                if (WindowsServiceHost.PromptOrphanRemoval(cfg.Language, example))
                {
                    CloseAllLinks();
                    WindowsServiceHost.SelfUninstall();
                }
            }
            catch (OperationCanceledException) { } // service stop during the wait
            catch (Exception ex) { _failures.Report("orphan check", ex); }
        });
    }

    private void DisplayLoop(CancellationToken ct)
    {
        var discovery = new DeviceDiscovery(
            new UsbDeviceEnumerator(),
            new SerialPortEnumerator(),
            new HidEnumerator());
        var factory = new DeviceLinkFactory(
            path => new ServiceLazySerialPort(() => new SerialPortAdapter(path)),
            _ => new ServiceUnavailableSerialPort(),
            path => new OpenTurzx.App.Shell.WinUsbBulkDevice(path),
            _ => new ServiceUnavailableHidDevice(),
            _panels,
            new NoopUsbRestarter(),
            new GdiJpegEncoder(),
            new GdiPngEncoder(),
            new OpenTurzx.Core.Telemetry.Providers.Windows.SystemLocalClock(),
            new FrameDeviceSettings());

        while (!ct.IsCancellationRequested)
        {
            try
            {
                _state.ReapDeadOwner(IsProcessAlive);
                if (!_state.ShouldHoldDisplay)
                {
                    CloseAllLinks();
                    ct.WaitHandle.WaitOne(250);
                    continue;
                }

                var cfg = _store.Load();
                var now = DateTime.Now;
                string minuteKey = $"{now:yyyyMMddHHmm}|{cfg.RotationDegrees}|{cfg.Brightness}|{cfg.Language}|{cfg.Use12Hour}";

                lock (_usbGate)
                {
                    if (!_state.ShouldHoldDisplay)
                    {
                        CloseAllLinksUnlocked();
                        continue;
                    }

                    if (_panels.Refresh(discovery.Scan, factory.Create, () => ct.IsCancellationRequested || !_state.ShouldHoldDisplay))
                        _lastMinuteKey = string.Empty;

                    if (_panels.Links.Count > 0 && !string.Equals(_lastMinuteKey, minuteKey, StringComparison.Ordinal))
                    {
                        var culture = ResolveCulture(cfg.Language);
                        var dead = new List<string>();
                        foreach (var (id, entry) in _panels.Links)
                        {
                            try
                            {
                                var model = DisplayModelTable.ByName(entry.PanelName);
                                int bw = model?.Width ?? 480;
                                int bh = model?.Height ?? 1920;
                                bool wideGate = model?.WideGate ?? false;
                                int rot = cfg.RotationDegrees;
                                bool wantLandscape = wideGate ? (rot == 0 || rot == 180) : (bw >= bh ? (rot == 0 || rot == 180) : (rot == 90 || rot == 270));
                                int cw = wantLandscape ? Math.Max(bw, bh) : Math.Min(bw, bh);
                                int ch = wantLandscape ? Math.Min(bw, bh) : Math.Max(bw, bh);

                                var canvas = _renderer.RenderStandby(cw, ch, now, cfg.Use12Hour, culture);
                                var oriented = FrameOrientation.Apply(canvas, entry.PanelName, rot, false);
                                var enc = new DeltaEncoder();
                                var decision = enc.Encode(null, oriented);
                                entry.Link.SetBrightness(StandbyBrightnessPercent);
                                if (!entry.Link.Send(decision.Kind, decision.Bytes))
                                    dead.Add(id);
                                else
                                {
                                    entry.Link.SetBrightness(StandbyBrightnessPercent);
                                    _panels.Sent(id);
                                }
                            }
                            catch (Exception ex)
                            {
                                _failures.Report($"standby frame on {entry.PanelName}", ex);
                                dead.Add(id);
                            }
                        }
                        foreach (var id in dead) _panels.Drop(id);
                        if (dead.Count == 0) _lastMinuteKey = minuteKey;
                    }
                }
            }
            catch (Exception ex) { _failures.Report("standby display", ex); }

            ct.WaitHandle.WaitOne(1000);
        }
    }

    private void CloseAllLinks()
    {
        lock (_usbGate) CloseAllLinksUnlocked();
    }

    private void CloseAllLinksUnlocked()
    {
        if (_panels.Links.Count > 0) _lastMinuteKey = string.Empty;
        _panels.CloseAll();
    }

    private void PipeServerLoop(CancellationToken ct) =>
        BootServiceProtocol.ServePipe(BootServiceProtocol.PipeName, BootServiceProtocol.PipeSddl, HandleClient, ct);

    // Rejected paths are never stored or probed.
    private static bool IsAllowedAppPath(string path) =>
        BootServiceProtocol.IsLocalAppPathAllowed(path, root => new DriveInfo(root).DriveType == DriveType.Network);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(IntPtr hPipe, out uint pid);

    // Determines the caller from the pipe itself (never from message fields). On failure: unknown caller.
    private BootServiceCaller GetCaller(NamedPipeServerStream server)
    {
        try
        {
            if (GetNamedPipeClientProcessId(server.SafePipeHandle.DangerousGetHandle(), out uint pid) && pid > 0)
                return new BootServiceCaller(null, (int)pid);
        }
        catch (Exception ex) { _failures.Report("caller process id", ex); }
        return new BootServiceCaller(null, 0);
    }

    private void HandleClient(NamedPipeServerStream server)
    {
        using var writer = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
        // A slow or oversized request is dropped so the server loop goes on.
        string? line = BootServiceProtocol.ReadLineLimited(server, 8192, TimeSpan.FromSeconds(2));
        if (string.IsNullOrWhiteSpace(line)) return;

        BootServiceRequest? req;
        try { req = BootServiceProtocol.Deserialize<BootServiceRequest>(line); }
        catch
        {
            writer.WriteLine(BootServiceProtocol.Serialize(new BootServiceResponse(false, Error: "bad-json")));
            return;
        }
        if (req is null || string.IsNullOrWhiteSpace(req.Type))
        {
            writer.WriteLine(BootServiceProtocol.Serialize(new BootServiceResponse(false, Error: "missing-type")));
            return;
        }

        // R1-A20: the caller is determined from the pipe, never trusted from the message.
        var caller = GetCaller(server);
        if (!string.IsNullOrWhiteSpace(req.Type) && !req.Type.Equals("status", StringComparison.OrdinalIgnoreCase)
            && caller.Pid <= 0)
        {
            writer.WriteLine(BootServiceProtocol.Serialize(new BootServiceResponse(false, Error: "denied")));
            return;
        }

        string? callerSid = null;
        if (!req.Type.Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                server.RunAsClient(() =>
                {
                    callerSid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
                });
            }
            catch (Exception ex)
            {
                _failures.Report("caller identity", ex);
                callerSid = null;
            }
        }
        caller = new BootServiceCaller(callerSid, caller.Pid);

        var auth = BootServiceAuthorization.AuthorizeRequest(
            req, caller, _state.OwnerPid ?? 0, null, _store.Load().RegisteredApps);
        if (!auth.Ok && auth.Error == "denied")
        {
            writer.WriteLine(BootServiceProtocol.Serialize(new BootServiceResponse(false, Error: "denied")));
            return;
        }

        BootServiceResponse resp;
        bool triggerSelfUninstall = false;
        switch (req.Type.ToLowerInvariant())
        {
            case "claim":
                _state.Claim(req.Pid);
                // Synchronously close all USB links BEFORE replying OK so OpenTURZX.exe opens a free port.
                CloseAllLinks();
                // Claim saves only a new or moved app path.
                _store.RecordClaim(req.UserSid, req.AppPath, IsAllowedAppPath);
                resp = BuildResponse(true);
                break;

            case "release":
                _state.Release(req.Pid, req.Mode);
                _lastMinuteKey = string.Empty;
                resp = BuildResponse(true);
                break;

            case "update":
                if (req.RotationDegrees.HasValue || req.Brightness.HasValue || !string.IsNullOrWhiteSpace(req.Language) || req.Use12Hour.HasValue)
                {
                    _store.UpdateDisplay(req.RotationDegrees, req.Brightness, req.Language, req.Use12Hour);
                    _lastMinuteKey = string.Empty;
                }
                if (req.AutostartEnabled == true && !string.IsNullOrWhiteSpace(req.UserSid) && !string.IsNullOrWhiteSpace(req.AppPath) && IsAllowedAppPath(req.AppPath))
                {
                    _store.UpsertApp(req.UserSid, req.AppPath);
                }
                else if (req.AutostartEnabled == false && !string.IsNullOrWhiteSpace(req.UserSid))
                {
                    var updated = _store.RemoveUser(req.UserSid);
                    if ((updated.RegisteredApps?.Count ?? 0) == 0)
                        triggerSelfUninstall = true;
                }
                resp = BuildResponse(true, shouldUninstall: triggerSelfUninstall);
                break;

            case "status":
                resp = BuildResponse(true);
                break;

            default:
                resp = new BootServiceResponse(false, Error: "unknown-type");
                break;
        }

        writer.WriteLine(BootServiceProtocol.Serialize(resp));

        if (triggerSelfUninstall)
        {
            CloseAllLinks();
            _ = Task.Run(async () =>
            {
                await Task.Delay(300).ConfigureAwait(false);
                WindowsServiceHost.SelfUninstall();
            });
        }
    }

    private BootServiceResponse BuildResponse(bool ok, bool shouldUninstall = false)
    {
        var cfg = _store.Load();
        string st = _state.Mode switch
        {
            BootDisplayMode.Claimed => "claimed",
            BootDisplayMode.Off => "off",
            _ => "standby",
        };
        return new BootServiceResponse(ok, st, _state.OwnerPid, cfg.RegisteredApps?.Count ?? 0, shouldUninstall);
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch { return false; }
    }

    private static CultureInfo ResolveCulture(string tag)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(tag) || string.Equals(tag, "auto", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.CurrentCulture;
            return CultureInfo.GetCultureInfo(tag);
        }
        catch { return CultureInfo.InvariantCulture; }
    }

    private sealed class NoopUsbRestarter : IUsbDeviceRestarter { public bool Restart() => false; }
    private sealed class ServiceUnavailableSerialPort : ISerialPort
    {
        public bool Open(SerialPortSettings settings) => false;
        public void Close() { }
        public bool Write(byte[] data, int timeoutMs) => false;
        public byte[] Read(int length, int timeoutMs) => Array.Empty<byte>();
    }
    private sealed class ServiceLazySerialPort : ISerialPort
    {
        private readonly Func<ISerialPort> _create;
        private ISerialPort? _inner;
        public ServiceLazySerialPort(Func<ISerialPort> create) => _create = create;
        private ISerialPort Inner => _inner ??= _create();
        public bool Open(SerialPortSettings settings) => Inner.Open(settings);
        public void Close() => _inner?.Close();
        public bool Write(byte[] data, int timeoutMs) => Inner.Write(data, timeoutMs);
        public byte[] Read(int length, int timeoutMs) => Inner.Read(length, timeoutMs);
    }
    private sealed class ServiceUnavailableHidDevice : IHidDevice
    {
        public bool Write(byte[] report) => false;
        public byte[]? Read(int length, int timeoutMs) => null;
    }
}
