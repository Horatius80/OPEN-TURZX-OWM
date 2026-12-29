// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Fps.Windows;

namespace OpenTurzx.Core.Helper.Windows;

// S08 sec 2.2.1 HLP5 (named-pipe server: single instance, RejectRemoteClients, ACL from PipeSecurityFactory),
// HLP9 (parent-pid wait handle). HLP-I3c. Pattern: Shell/Windows/InstallerAdapters.cs.

// Real IHelperPipeFactory: NamedPipeServerStream, maxInstances 1, PipeOptions.Asynchronous. Remote clients are refused
// (the .NET Windows pipe server always creates the pipe with PIPE_REJECT_REMOTE_CLIENTS). PipeSecurity comes from
// PipeSecurityFactory.CreateSddl(userSid); AcceptAsync returns the connected server stream.
public sealed partial class NamedPipeHelperPipeFactory : IHelperPipeFactory
{
    private readonly int? _expectedClientPid;

    // expectedClientPid = --parent-pid (HLP6); null disables the client pid check. Compile-only seam (RED stub).
    public NamedPipeHelperPipeFactory(int? expectedClientPid = null)
    {
        _expectedClientPid = expectedClientPid;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    public async Task<Stream> AcceptAsync(string pipeName, CancellationToken cancellationToken)
    {
        var userSid = new WindowsTokenIdentity().GetUserSid();
        var security = new PipeSecurity();
        security.SetSecurityDescriptorSddlForm(PipeSecurityFactory.CreateSddl(userSid));
        var server = NamedPipeServerStreamAcl.Create(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        try
        {
            await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
            if (_expectedClientPid is int expected)
            {
                if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out var clientPid) || clientPid != (uint)expected)
                {
                    try
                    {
                        server.Disconnect();
                    }
                    catch
                    {
                        // best effort
                    }

                    throw new UnauthorizedAccessException("pipe client pid does not match --parent-pid");
                }
            }

            return server;
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }
}

// Real IHelperTokenIdentity: user SID of this process token.
public sealed class WindowsTokenIdentity : IHelperTokenIdentity
{
    public string GetUserSid() => WindowsIdentity.GetCurrent().User!.Value;
}

// Real IHelperPipeFirstInstance: existence probe on \\.\pipe\. The real factory itself uses maxInstances 1, which
// makes .NET create the pipe with FILE_FLAG_FIRST_PIPE_INSTANCE (create fails if the name is already taken).
public sealed class PipeNameProbe : IHelperPipeFirstInstance
{
    public bool PipeExists(string pipeName) => File.Exists(@"\\.\pipe\" + pipeName);
}

// Real IParentProcessProbe: process alive and its image file name (QueryFullProcessImageName) equals the image name; any failure -> false.
public sealed class ProcessImageProbe : IParentProcessProbe
{
    public bool IsRunningWithImage(int pid, string imageName)
    {
        try
        {
            var info = new WindowsProcessInfo();
            return info.IsAlive(pid) && string.Equals(info.ExeName(pid), imageName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

// Real IParentProcessMonitor: waits on the parent process (Process wait handle), completes at once when no process
// with pid exists. No direct OpenProcess import (S13 C01 posture).
public sealed class ProcessParentMonitor : IParentProcessMonitor
{
    public async Task WaitForExitAsync(int pid, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return;
        }

        using (process)
        {
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
