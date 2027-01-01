// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace OpenTurzx.Core.Service;

// Variant 2 (Pre-Logon / Lock-Screen Standby Service) IPC contract.
// Only fixed verbs (claim, release, update, status) are accepted; no arbitrary execution.
public static class BootServiceProtocol
{
    public const string ServiceName = "OpenTURZX.BootService";
    public const string PipeName = "OpenTURZX.BootService.Control";

    // SYSTEM + Administrators full control, Authenticated Users read/write without create-instance (0x4); no Everyone, no Anonymous.
    public const string PipeSddl = "D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;0x12019b;;;AU)";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Only "X:\..." on a non-network drive. UNC, device and relative paths are rejected, as SYSTEM probes the path.
    public static bool IsLocalAppPathAllowed(string? path, Func<string, bool>? isNetworkDrive = null)
    {
        if (path is null || path.Length < 3) return false;
        if (!char.IsAsciiLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/')) return false;
        return isNetworkDrive is null || !isNetworkDrive(path[..2] + "\\");
    }

    // One pipe instance with an explicit DACL. firstInstance fails when the name already exists.
    public static NamedPipeServerStream CreateSecuredPipe(string pipeName, string sddl, bool firstInstance)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr sd, out _))
            throw new IOException("Failed to convert SDDL for BootService pipe.");
        try
        {
            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), SecurityDescriptor = sd, InheritHandle = false };
            const uint PipeAccessDuplex = 0x00000003u;
            const uint FileFlagOverlapped = 0x40000000u;
            const uint FileFlagFirstPipeInstance = 0x00080000u;
            const uint PipeTypeByte = 0x00000000u;
            const uint PipeRejectRemoteClients = 0x00000008u;
            var handle = CreateNamedPipeW(
                @"\\.\pipe\" + pipeName,
                PipeAccessDuplex | FileFlagOverlapped | (firstInstance ? FileFlagFirstPipeInstance : 0u),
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

    // Serves one client at a time until cancelled. The next instance exists before the previous one closes.
    public static void ServePipe(string pipeName, string sddl, Action<NamedPipeServerStream> handle, CancellationToken ct)
    {
        NamedPipeServerStream? server = null;
        bool first = true;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? next = null;
            try
            {
                server ??= CreateSecuredPipe(pipeName, sddl, first);
                first = false;
                server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
                handle(server);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                ct.WaitHandle.WaitOne(200);
            }
            try { if (server is not null) next = CreateSecuredPipe(pipeName, sddl, firstInstance: false); } catch { }
            try { server?.Dispose(); } catch { }
            server = next;
        }
        try { server?.Dispose(); } catch { }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(
        string stringSecurityDescriptor, uint stringSDRevision, out IntPtr securityDescriptor, out uint securityDescriptorSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafePipeHandle CreateNamedPipeW(
        string lpName, uint dwOpenMode, uint dwPipeMode, uint nMaxInstances,
        uint nOutBufferSize, uint nInBufferSize, uint nDefaultTimeOut, ref SecurityAttributes lpSecurityAttributes);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr SecurityDescriptor;
        public bool InheritHandle;
    }

    // Reads one line. Null when it is longer than maxBytes, not complete in time, or the stream ends first.
    public static string? ReadLineLimited(Stream stream, int maxBytes, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        using var cts = new CancellationTokenSource(timeout);
        using var line = new MemoryStream();
        var buffer = new byte[1024];
        try
        {
            while (true)
            {
                int read = stream.ReadAsync(buffer.AsMemory(), cts.Token).AsTask().GetAwaiter().GetResult();
                if (read == 0) return null;
                for (int i = 0; i < read; i++)
                {
                    if (buffer[i] == '\n')
                    {
                        var text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
                        if (text.EndsWith('\r')) text = text[..^1];
                        else if (line.Length > maxBytes) return null;
                        return text.TrimStart('\uFEFF');
                    }
                    // One extra byte is allowed only for the '\r' of "\r\n".
                    if (line.Length > maxBytes || (line.Length == maxBytes && buffer[i] != '\r')) return null;
                    line.WriteByte(buffer[i]);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    public static string Serialize<T>(T msg) => JsonSerializer.Serialize(msg, JsonOpts);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOpts);
}

public sealed record BootServiceRequest(
    string Type,
    int Pid = 0,
    string? Mode = null,
    string? UserSid = null,
    string? AppPath = null,
    int? RotationDegrees = null,
    int? Brightness = null,
    string? Language = null,
    bool? Use12Hour = null,
    bool? AutostartEnabled = null);

public sealed record BootServiceResponse(
    bool Ok,
    string State = "standby",
    int? OwnerPid = null,
    int RegisteredCount = 0,
    bool ShouldUninstall = false,
    string? Error = null);

public enum BootDisplayMode
{
    Standby,
    Claimed,
    Off,
}

// The process on the other end of the pipe, as determined by the service itself.
// null Sid / pid <= 0 = caller could not be determined (deny everything except status).
public sealed record BootServiceCaller(string? Sid, int Pid);

// Pure caller-authorization decision (R1-A20). No state change, no Windows APIs.
public static class BootServiceAuthorization
{
    private static bool SidEquals(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool IsOwner(BootServiceRequest req, BootServiceCaller caller, int ownerPid, string? ownerSid) =>
        (ownerPid > 0 && ownerPid == caller.Pid) || SidEquals(req.UserSid, ownerSid);

    private static bool IsRegistered(BootServiceRequest req, BootServiceCaller caller, IReadOnlyList<BootRegisteredApp>? apps)
    {
        if (apps is null) return false;
        foreach (var app in apps)
        {
            if (SidEquals(app.UserSid, caller.Sid)) return true;
            if (!string.IsNullOrWhiteSpace(req.UserSid) && SidEquals(app.UserSid, req.UserSid)) return true;
        }
        return false;
    }

    // Returns the exact response HandleClient must send. statusReply builds the Ok reply for "status"
    // (HandleClient passes () => BuildResponse(true)); when null a plain Ok response is used.
    public static BootServiceResponse AuthorizeRequest(
        BootServiceRequest req,
        BootServiceCaller caller,
        int ownerPid,
        string? ownerSid,
        IReadOnlyList<BootRegisteredApp>? registeredApps,
        Func<BootServiceRequest, BootServiceResponse>? statusReply = null)
    {
        ArgumentNullException.ThrowIfNull(req);
        ArgumentNullException.ThrowIfNull(caller);

        string type = req.Type.Trim().ToLowerInvariant();
        bool callerKnown = !string.IsNullOrWhiteSpace(caller.Sid) || caller.Pid > 0;

        // Unknown caller: only status is allowed.
        if (!callerKnown)
            return type == "status"
                ? (statusReply?.Invoke(req) ?? new BootServiceResponse(true))
                : new BootServiceResponse(false, Error: "denied");

        switch (type)
        {
            case "status":
                return statusReply?.Invoke(req) ?? new BootServiceResponse(true);

            // Claim: the sender must prove its own pid; a sent sid must be the caller's sid.
            case "claim":
                if (req.Pid > 0 && req.Pid == caller.Pid &&
                    (string.IsNullOrWhiteSpace(req.UserSid) || SidEquals(req.UserSid, caller.Sid)))
                    return statusReply?.Invoke(req) ?? new BootServiceResponse(true);
                return new BootServiceResponse(false, Error: "denied");

            // Release: own pid and owner or registered user.
            case "release":
                // A sent sid must be the caller's sid.
                if (req.Pid > 0 && req.Pid == caller.Pid &&
                    (string.IsNullOrWhiteSpace(req.UserSid) || SidEquals(req.UserSid, caller.Sid)) &&
                    (IsOwner(req, caller, ownerPid, ownerSid) || IsRegistered(req, caller, registeredApps)))
                    return statusReply?.Invoke(req) ?? new BootServiceResponse(true);
                return new BootServiceResponse(false, Error: "denied");

            case "update":
                // A sent sid must be the caller's sid.
                if (!string.IsNullOrWhiteSpace(req.UserSid) && !SidEquals(req.UserSid, caller.Sid))
                    return new BootServiceResponse(false, Error: "denied");

                bool ownerOrRegistered = IsOwner(req, caller, ownerPid, ownerSid) || IsRegistered(req, caller, registeredApps);
                bool selfRegister = req.AutostartEnabled == true && !string.IsNullOrWhiteSpace(caller.Sid);

                if (ownerOrRegistered || selfRegister)
                    return statusReply?.Invoke(req) ?? new BootServiceResponse(true);

                // Display-settings-only sync (no sid, no autostart): the sender proves its own pid.
                if (string.IsNullOrWhiteSpace(req.UserSid) && req.AutostartEnabled is null &&
                    req.Pid > 0 && req.Pid == caller.Pid)
                    return statusReply?.Invoke(req) ?? new BootServiceResponse(true);

                return new BootServiceResponse(false, Error: "denied");

            default:
                // Unknown type: let HandleClient keep its own unknown-type reply.
                return new BootServiceResponse(true);
        }
    }
}

// Pure state machine for USB display ownership handoff between OpenTURZX.BootService (Session 0)
// and per-user OpenTURZX.exe instances (Session 1+).
public sealed class BootOwnershipStateMachine
{
    private readonly object _gate = new();
    private BootDisplayMode _mode = BootDisplayMode.Standby;
    private int? _ownerPid;
    private bool _suspended;

    public BootDisplayMode Mode { get { lock (_gate) return _mode; } }
    public int? OwnerPid { get { lock (_gate) return _ownerPid; } }
    public bool ShouldHoldDisplay { get { lock (_gate) return !_suspended && _mode == BootDisplayMode.Standby; } }

    // Session 1 client claims the display before opening USB/Serial/HID.
    public BootDisplayMode Claim(int pid)
    {
        if (pid <= 0) return Mode;
        lock (_gate)
        {
            _ownerPid = pid;
            _mode = BootDisplayMode.Claimed;
            return _mode;
        }
    }

    // Session 1 client releases the display (mode: "standby" on lock/logoff/switch, "off" on explicit Exit).
    public BootDisplayMode Release(int pid, string? mode)
    {
        lock (_gate)
        {
            if (_ownerPid is int cur && pid > 0 && cur != pid)
                return _mode; // Ignore stale release from an older/other session's client.
            _ownerPid = null;
            _mode = string.Equals(mode, "off", StringComparison.OrdinalIgnoreCase)
                ? BootDisplayMode.Off
                : BootDisplayMode.Standby;
            return _mode;
        }
    }

    // Reclaims the display into Standby if the claiming Session 1 process crashed without sending RELEASE.
    public bool ReapDeadOwner(Func<int, bool> isAlive)
    {
        ArgumentNullException.ThrowIfNull(isAlive);
        lock (_gate)
        {
            if (_mode != BootDisplayMode.Claimed || _ownerPid is not int pid) return false;
            if (isAlive(pid)) return false;
            _ownerPid = null;
            _mode = BootDisplayMode.Standby;
            return true;
        }
    }

    public void OnSuspend()
    {
        lock (_gate) { _suspended = true; }
    }

    public void OnResume(Func<int, bool>? isAlive = null)
    {
        lock (_gate)
        {
            _suspended = false;
            if (_mode == BootDisplayMode.Claimed && _ownerPid is int pid && isAlive is not null && !isAlive(pid))
            {
                _ownerPid = null;
                _mode = BootDisplayMode.Standby;
            }
            else if (_mode == BootDisplayMode.Off)
            {
                // Wake to lock screen restores Standby if no user holds CLAIM.
                _mode = BootDisplayMode.Standby;
            }
        }
    }
}
