// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class BootServicePipeSecurityTests
{
    private const int CreatePipeInstance = 0x4;

    [Fact]
    public void PipeSddl_AuthenticatedUsers_HasNoCreateInstanceRight()
    {
        var au = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var ace = new RawSecurityDescriptor(BootServiceProtocol.PipeSddl).DiscretionaryAcl!
            .Cast<CommonAce>().Single(a => a.SecurityIdentifier == au);

        Assert.Equal(0, ace.AccessMask & CreatePipeInstance);
        Assert.Equal(0x12019b, ace.AccessMask);
    }

    [Fact]
    public void FirstInstance_Fails_WhenTheNameExists()
    {
        string name = NewName();
        using var owner = BootServiceProtocol.CreateSecuredPipe(name, BootServiceProtocol.PipeSddl, firstInstance: true);

        var ex = Assert.Throws<IOException>(
            () => BootServiceProtocol.CreateSecuredPipe(name, BootServiceProtocol.PipeSddl, firstInstance: true));
        Assert.Contains("(5)", ex.Message); // ERROR_ACCESS_DENIED
    }

    [Fact]
    public async Task ReadWriteClient_TwoRequestsInARow_AndTheNameStaysTaken()
    {
        string name = NewName();
        // The test user is the server here, so it needs the create-instance right that SYSTEM has.
        string sddl = BootServiceProtocol.PipeSddl + $"(A;;GA;;;{WindowsIdentity.GetCurrent().User!.Value})";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var loop = Task.Run(() => BootServiceProtocol.ServePipe(name, sddl, Echo, cts.Token));

        for (int i = 0; i < 2; i++)
        {
            using var client = Connect(name);
            Assert.Equal("ping" + i, Exchange(client, "ping" + i));
            Assert.Throws<IOException>(() => BootServiceProtocol.CreateSecuredPipe(name, sddl, firstInstance: true));
        }

        cts.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(5));
        BootServiceProtocol.CreateSecuredPipe(name, sddl, firstInstance: true).Dispose();
    }

    [Fact]
    public async Task ReadWriteClient_CanSendAndReceive_WithTheServiceSddl()
    {
        string name = NewName();
        using var server = BootServiceProtocol.CreateSecuredPipe(name, BootServiceProtocol.PipeSddl, firstInstance: true);
        var serve = Task.Run(async () =>
        {
            await server.WaitForConnectionAsync();
            Echo(server);
        });

        using var client = Connect(name);
        Assert.Equal("hello", Exchange(client, "hello"));
        await serve.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static string NewName() => "OpenTurzx.BootService.Test." + Guid.NewGuid().ToString("N");

    private static void Echo(NamedPipeServerStream server)
    {
        string? line = BootServiceProtocol.ReadLineLimited(server, 256, TimeSpan.FromSeconds(2));
        using var writer = new StreamWriter(server, leaveOpen: true) { AutoFlush = true };
        writer.WriteLine(line);
    }

    private static NamedPipeClientStream Connect(string name)
    {
        var client = new NamedPipeClientStream(".", name, PipeAccessRights.ReadWrite, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Impersonation, HandleInheritability.None);
        client.Connect(5000);
        return client;
    }

    private static string? Exchange(NamedPipeClientStream client, string line)
    {
        using var writer = new StreamWriter(client, leaveOpen: true) { AutoFlush = true };
        writer.WriteLine(line);
        return BootServiceProtocol.ReadLineLimited(client, 256, TimeSpan.FromSeconds(5));
    }
}
