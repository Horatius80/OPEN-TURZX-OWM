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
    private readonly Dictionary<string, (IDeviceLink Link, string PanelName)> _openLinks = new(StringComparer.Ordinal);
    private string _lastMinuteKey = string.Empty;
    private bool _orphanPromptedThisBoot;
    private CancellationTokenSource? _runCts;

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
                if (_store.AnyRegisteredAppExists()) return;
                _orphanPromptedThisBoot = true;
                string example = cfg.RegisteredApps[0].ExePath;
                if (WindowsServiceHost.PromptOrphanRemoval(cfg.Language, example))
                {
                    CloseAllLinks();
                    WindowsServiceHost.SelfUninstall();
                }
            }
            catch { }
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
            new ServiceThreadDelay(),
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

                    if (_openLinks.Count == 0)
                    {
                        var found = discovery.Scan();
                        foreach (var cand in found)
                        {
                            string key = $"{cand.Transport}:{cand.Address}";
                            try
                            {
                                var link = factory.Create(cand);
                                if (link.Open())
                                {
                                    link.SetBrightness(StandbyBrightnessPercent);
                                    string panel = (link as IDeviceIdentity)?.PanelName ?? "88inch";
                                    _openLinks[key] = (link, panel);
                                    _lastMinuteKey = string.Empty;
                                }
                            }
                            catch { }
                        }
                    }

                    if (_openLinks.Count > 0 && !string.Equals(_lastMinuteKey, minuteKey, StringComparison.Ordinal))
                    {
                        var culture = ResolveCulture(cfg.Language);
                        var dead = new List<string>();
                        foreach (var (id, entry) in _openLinks)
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
                                    entry.Link.SetBrightness(StandbyBrightnessPercent);
                            }
                            catch
                            {
                                dead.Add(id);
                            }
                        }
                        foreach (var id in dead)
                        {
                            if (_openLinks.Remove(id, out var d))
                            {
                                try { d.Link.Close(); } catch { }
                            }
                        }
                        if (dead.Count == 0) _lastMinuteKey = minuteKey;
                    }
                }
            }
            catch { }

            ct.WaitHandle.WaitOne(1000);
        }
    }

    private void CloseAllLinks()
    {
        lock (_usbGate) CloseAllLinksUnlocked();
    }

    private void CloseAllLinksUnlocked()
    {
        if (_openLinks.Count == 0) return;
        foreach (var entry in _openLinks.Values)
        {
            try { entry.Link.Close(); } catch { }
        }
        _openLinks.Clear();
        _lastMinuteKey = string.Empty;
    }

    private void PipeServerLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = CreateSecuredPipe(BootServiceProtocol.PipeName, BootServiceProtocol.PipeSddl);
                var wait = server.WaitForConnectionAsync(ct);
                wait.GetAwaiter().GetResult();
                HandleClient(server);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                ct.WaitHandle.WaitOne(200);
            }
            finally
            {
                try { server?.Dispose(); } catch { }
            }
        }
    }

    private void HandleClient(NamedPipeServerStream server)
    {
        using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        using var writer = new StreamWriter(server, new UTF8Encoding(false), bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
        string? line = reader.ReadLine();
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

        BootServiceResponse resp;
        bool triggerSelfUninstall = false;
        switch (req.Type.ToLowerInvariant())
        {
            case "claim":
                _state.Claim(req.Pid);
                // Synchronously close all USB links BEFORE replying OK so OpenTURZX.exe opens a free port.
                CloseAllLinks();
                if (!string.IsNullOrWhiteSpace(req.UserSid) && !string.IsNullOrWhiteSpace(req.AppPath))
                    _store.UpsertApp(req.UserSid, req.AppPath);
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
                if (req.AutostartEnabled == true && !string.IsNullOrWhiteSpace(req.UserSid) && !string.IsNullOrWhiteSpace(req.AppPath))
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

    // Creates a NamedPipeServerStream with explicit SDDL DACL (SY + BA + AU).
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor, uint stringSDRevision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafePipeHandle CreateNamedPipeW(
        string lpName, uint dwOpenMode, uint dwPipeMode, uint nMaxInstances,
        uint nOutBufferSize, uint nInBufferSize, uint nDefaultTimeOut, ref SecurityAttributes lpSecurityAttributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public bool InheritHandle;
    }

    private static NamedPipeServerStream CreateSecuredPipe(string pipeName, string sddl)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr sd, out _))
            throw new IOException("Failed to convert SDDL for BootService pipe.");
        try
        {
            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = sd, InheritHandle = false };
            const uint PipeAccessDuplex = 0x00000003u;
            const uint FileFlagOverlapped = 0x40000000u;
            const uint PipeTypeByte = 0x00000000u;
            const uint PipeRejectRemoteClients = 0x00000008u;
            var handle = CreateNamedPipeW(
                @"\\.\pipe\" + pipeName,
                PipeAccessDuplex | FileFlagOverlapped,
                PipeTypeByte | PipeRejectRemoteClients,
                4, 8192, 8192, 0, ref sa);
            if (handle.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new IOException($"CreateNamedPipeW failed ({err}).");
            }
            return new NamedPipeServerStream(PipeDirection.InOut, isAsync: true, isConnected: false, handle);
        }
        finally
        {
            LocalFree(sd);
        }
    }

    private sealed class ServiceThreadDelay : IDelay { public void Sleep(int ms) => Thread.Sleep(ms); }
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
