// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using OpenTurzx.Core.Service;

namespace OpenTurzx.BootService;

// Pure Win32 Windows Service Control Manager host (zero external NuGet packages).
// Handles Stop, Shutdown, PowerEvent (Suspend/Resume), SessionChange (Logon), and WTSSendMessageW orphan prompt.
internal sealed class WindowsServiceHost
{
    private const uint ServiceWin32OwnProcess = 0x00000010;
    private const uint ServiceStopped = 1;
    private const uint ServiceStartPending = 2;
    private const uint ServiceStopPending = 3;
    private const uint ServiceRunning = 4;

    private const uint AcceptStop = 0x00000001;
    private const uint AcceptShutdown = 0x00000004;
    private const uint AcceptPowerEvent = 0x00000040;
    private const uint AcceptSessionChange = 0x00000080;

    private const uint ControlStop = 1;
    private const uint ControlInterrogate = 4;
    private const uint ControlShutdown = 5;
    private const uint ControlPowerEvent = 13;
    private const uint ControlSessionChange = 14;

    private const uint PbtApmSuspend = 4;
    private const uint PbtApmResumeAutomatic = 18;
    private const uint PbtApmResumeSuspend = 7;
    private const uint WtsSessionLogon = 5;

    private const uint NoError = 0;
    private const uint ErrorCallNotImplemented = 120;

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceTableEntry
    {
        public IntPtr ServiceName;
        public IntPtr ServiceProc;
    }

    private delegate void ServiceMainDelegate(uint argc, IntPtr argv);
    private delegate uint HandlerExDelegate(uint control, uint eventType, IntPtr eventData, IntPtr context);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartServiceCtrlDispatcherW(ServiceTableEntry[] table);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterServiceCtrlHandlerExW(string serviceName, HandlerExDelegate handler, IntPtr context);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool SetServiceStatus(IntPtr statusHandle, ref ServiceStatus status);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSSendMessageW(
        IntPtr hServer,
        uint sessionId,
        string pTitle,
        int titleLength,
        string pMessage,
        int messageLength,
        uint style,
        int timeout,
        out int pResponse,
        bool bWait);

    private static WindowsServiceHost? _active;
    private readonly BootServiceApp _app;
    private readonly CancellationTokenSource _cts = new();
    private IntPtr _statusHandle;
    private ServiceMainDelegate? _mainDelegate;
    private HandlerExDelegate? _handlerDelegate;

    public WindowsServiceHost(BootServiceApp app) => _app = app;

    public bool TryRunAsService()
    {
        _active = this;
        _mainDelegate = ServiceMain;
        IntPtr namePtr = Marshal.StringToHGlobalUni(BootServiceProtocol.ServiceName);
        try
        {
            var table = new ServiceTableEntry[]
            {
                new() { ServiceName = namePtr, ServiceProc = Marshal.GetFunctionPointerForDelegate(_mainDelegate) },
                new() { ServiceName = IntPtr.Zero, ServiceProc = IntPtr.Zero },
            };
            return StartServiceCtrlDispatcherW(table);
        }
        finally
        {
            Marshal.FreeHGlobal(namePtr);
        }
    }

    private void ServiceMain(uint argc, IntPtr argv)
    {
        _handlerDelegate = OnControl;
        _statusHandle = RegisterServiceCtrlHandlerExW(BootServiceProtocol.ServiceName, _handlerDelegate, IntPtr.Zero);
        if (_statusHandle == IntPtr.Zero) return;

        Report(ServiceStartPending, 0);
        try
        {
            Report(ServiceRunning, AcceptStop | AcceptShutdown | AcceptPowerEvent | AcceptSessionChange);
            _app.Run(_cts.Token);
        }
        finally
        {
            Report(ServiceStopped, 0);
        }
    }

    private uint OnControl(uint control, uint eventType, IntPtr eventData, IntPtr context)
    {
        switch (control)
        {
            case ControlStop:
            case ControlShutdown:
                Report(ServiceStopPending, 0);
                _cts.Cancel();
                return NoError;
            case ControlInterrogate:
                return NoError;
            case ControlPowerEvent:
                if (eventType == PbtApmSuspend) _app.OnSuspend();
                else if (eventType is PbtApmResumeAutomatic or PbtApmResumeSuspend) _app.OnResume();
                return NoError;
            case ControlSessionChange:
                if (eventType == WtsSessionLogon) _app.OnUserLogon();
                return NoError;
            default:
                return ErrorCallNotImplemented;
        }
    }

    private void Report(uint state, uint accepted)
    {
        if (_statusHandle == IntPtr.Zero) return;
        var st = new ServiceStatus
        {
            ServiceType = ServiceWin32OwnProcess,
            CurrentState = state,
            ControlsAccepted = accepted,
            Win32ExitCode = 0,
            WaitHint = state is ServiceStartPending or ServiceStopPending ? 5000u : 0u,
        };
        SetServiceStatus(_statusHandle, ref st);
    }

    // Shows a localized Yes/No prompt directly on the active Session 1 desktop from Session 0.
    // Returns true when the user clicks Yes (IDYES = 6).
    public static bool PromptOrphanRemoval(string language, string missingExamplePath)
    {
        uint sid = WTSGetActiveConsoleSessionId();
        if (sid == 0xFFFFFFFFu) return false;
        (string title, string msg) = BuildOrphanPromptText(language, missingExamplePath);
        const uint MbYesNo = 0x00000004u;
        const uint MbIconQuestion = 0x00000020u;
        const int IdYes = 6;
        if (!WTSSendMessageW(IntPtr.Zero, sid, title, title.Length * 2, msg, msg.Length * 2, MbYesNo | MbIconQuestion, 60, out int resp, true))
            return false;
        return resp == IdYes;
    }

    private static (string Title, string Message) BuildOrphanPromptText(string lang, string path)
    {
        string l = (lang ?? "en").ToLowerInvariant();
        if (l.StartsWith("cs"))
            return ("Open-TURZX-OWM — Předpřihlašovací služba",
                $"Aplikace Open-TURZX-OWM nebyla nalezena na původním umístění:\n{path}\n\nChcete odebrat předpřihlašovací službu (OpenTURZX Boot Service)?");
        if (l.StartsWith("sk"))
            return ("Open-TURZX-OWM — Predprihlasovacia služba",
                $"Aplikácia Open-TURZX-OWM sa nenašla na pôvodnom mieste:\n{path}\n\nChcete odstrániť predprihlasovaciu službu (OpenTURZX Boot Service)?");
        if (l.StartsWith("de"))
            return ("Open-TURZX-OWM — Startdienst",
                $"Open-TURZX-OWM wurde am ursprünglichen Speicherort nicht gefunden:\n{path}\n\nMöchten Sie den Boot-Anzeigedienst (OpenTURZX Boot Service) entfernen?");
        return ("Open-TURZX-OWM — Boot Display Service",
            $"Open-TURZX-OWM was not found at its registered location:\n{path}\n\nDo you want to remove the pre-logon boot service (OpenTURZX Boot Service)?");
    }

    // Deletes the Windows service and schedules cleanup of %PROGRAMDATA%\OpenTURZX\BootService after process exit.
    public static void SelfUninstall()
    {
        string svcDir = Path.GetDirectoryName(BootDisplayConfigStore.DefaultServiceExePath()) ?? "";
        Environment.Exit(RemoveSelf(svcDir, RunScForExit, StartDetachedCmd, line => Program.AppendInstallLog(svcDir, line)));
    }

    // Returns the exit code: 0 when the service is deleted and the folder cleanup is started.
    // A failed delete keeps the folder, so the service and install.log stay.
    internal static int RemoveSelf(string svcDir, Func<string, int> sc, Action<string> startCleanup, Action<string> log)
    {
        int code;
        try { code = sc($"delete {BootServiceProtocol.ServiceName}"); }
        catch (Exception ex)
        {
            log($"sc delete failed: {ex.GetType().Name}");
            return 1;
        }
        if (code is not (0 or 1060 or 1072))
        {
            log($"sc delete failed (exit {code})");
            return code;
        }
        if (string.IsNullOrEmpty(svcDir) || !Directory.Exists(svcDir)) return 0;
        try
        {
            // Spawn detached cmd to delete the service folder 2 s after this exe exits.
            startCleanup($"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{svcDir}\""
                + $" & if exist \"{svcDir}\" echo Cannot delete the service folder>>\"{Path.Combine(svcDir, "install.log")}\"");
        }
        catch (Exception ex)
        {
            log($"Cannot delete the service folder: {ex.GetType().Name}");
            return 1;
        }
        return 0;
    }

    private static int RunScForExit(string arguments)
    {
        using var sc = Process.Start(new ProcessStartInfo("sc.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        return sc is not null && sc.WaitForExit(5000) ? sc.ExitCode : -1;
    }

    private static void StartDetachedCmd(string arguments)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        });
    }
}
