// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// S08 sec 2.1 single instance. Unique Guid names per test, no global mutex/pipe names.
public sealed class SingleInstanceTests : IDisposable
{
    private readonly List<IDisposable> _owned = new();
    private readonly List<string> _seen = new();

    public void Dispose()
    {
        foreach (var d in _owned) d.Dispose();
    }

    private static string NewId() => Guid.NewGuid().ToString("N");

    private SingleInstance Make(string id, TimeSpan? timeout = null)
    {
        var si = new SingleInstance(@"Local\OT.Test.Mutex." + id, "OT.Test.Pipe." + id, timeout);
        si.AllowForeground = _ => { }; // T348: tests never call the real foreground grant
        _owned.Add(si);
        return si;
    }

    private string Handle(string cmd)
    {
        _seen.Add(cmd);
        return cmd switch
        {
            "SHOW" or "PING" or "EXIT" => "OK",
            _ => "ERR",
        };
    }

    [Fact]
    public void FirstInstance_BecomesOwner()
    {
        var first = Make(NewId());
        Assert.True(first.TryAcquire());
    }

    [Fact]
    public void SecondInstance_SameMutex_IsNotOwner()
    {
        var id = NewId();
        var first = Make(id);
        var second = Make(id);
        Assert.True(first.TryAcquire());
        Assert.False(second.TryAcquire());
    }

    [Fact]
    public void Show_IsAnsweredOk_AndHandlerSeesShow()
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        owner.RunServer(Handle);

        var result = owner.Send("SHOW");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("OK", result.Reply);
        Assert.Contains("SHOW", _seen);
    }

    [Fact]
    public void Ping_IsAnsweredOk()
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        owner.RunServer(Handle);

        var result = owner.Send("PING");

        Assert.Equal("OK", result.Reply);
        Assert.Contains("PING", _seen);
    }

    [Fact]
    public void Exit_IsAnsweredOk_AndHandlerSeesExit()
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        owner.RunServer(Handle);

        var result = owner.Send("EXIT");

        Assert.Equal("OK", result.Reply);
        Assert.Contains("EXIT", _seen);
    }

    [Fact]
    public void UnknownCommand_IsAnsweredErr()
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        owner.RunServer(Handle);

        var result = owner.Send("BOGUS");

        Assert.Equal("ERR", result.Reply);
    }

    [Fact]
    public void HeldMutex_NoServerAnswer_ReturnsExitCode3()
    {
        var owner = Make(NewId(), TimeSpan.FromMilliseconds(200));
        Assert.True(owner.TryAcquire());

        var result = owner.Send("SHOW");

        Assert.Equal(3, result.ExitCode);
    }

    [Fact]
    public void DefaultResponseTimeout_IsTwoSeconds()
    {
        var si = Make(NewId());
        Assert.Equal(TimeSpan.FromSeconds(2), si.ResponseTimeout);
        Assert.Equal(TimeSpan.FromSeconds(2), SingleInstance.DefaultResponseTimeout);
    }

    [Fact]
    public void DefaultMutexName_IsSessionLocalOpenTurzx()
    {
        Assert.Equal(@"Local\OpenTURZX.SingleInstance", SingleInstance.DefaultMutexName);
    }

    [Fact]
    public void BuildPipeName_IsControlPipeForCurrentUserSid()
    {
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        Assert.Equal("OpenTURZX.Control." + sid, SingleInstance.BuildPipeName());
    }

    [Fact]
    public void PipeSecurity_GrantsCurrentUserOnly()
    {
        var sec = SingleInstance.BuildPipeSecurity();
        var rules = sec.GetAccessRules(true, false, typeof(SecurityIdentifier));

        Assert.Single(rules);
        var rule = Assert.IsType<PipeAccessRule>(rules[0]);
        Assert.NotNull(rule.IdentityReference);
        Assert.Equal(WindowsIdentity.GetCurrent().User!.Value, rule.IdentityReference!.Value);
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
    }

    [Fact]
    public void Dispose_ReleasesMutex()
    {
        var id = NewId();
        var first = Make(id);
        Assert.True(first.TryAcquire());
        first.Dispose();

        var again = Make(id);
        Assert.True(again.TryAcquire());
    }

    // T348: the second process holds the foreground right and grants it to the pipe owner before it sends.
    [Theory]
    [InlineData("SHOW")]
    [InlineData("EDITOR")]
    public void ShowCommands_GrantForegroundToTheServer_BeforeTheHandlerRuns(string command)
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        var order = new List<string>();
        owner.AllowForeground = pid => order.Add("grant:" + pid);
        owner.SuppressForegroundGrant = false;
        owner.RunServer(cmd => { order.Add(cmd); return "OK"; });

        var result = owner.Send(command);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(new[] { "grant:" + Environment.ProcessId, command }, order);
    }

    [Theory]
    [InlineData("PING")]
    [InlineData("EXIT")]
    [InlineData(null)]
    public void OtherCommands_NeverGrantForeground(string? command)
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        var grants = new List<int>();
        owner.AllowForeground = grants.Add;
        owner.SuppressForegroundGrant = false;
        owner.RunServer(Handle);

        var result = owner.Send(command!);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(grants);
    }

    [Theory]
    [InlineData("SHOW")]
    [InlineData("EDITOR")]
    public void SuppressedGrant_NeverGrants_ButStillGetsTheReply(string command)
    {
        var owner = Make(NewId());
        Assert.True(owner.TryAcquire());
        var grants = new List<int>();
        owner.AllowForeground = grants.Add;
        owner.SuppressForegroundGrant = true;
        owner.RunServer(_ => "OK");

        var result = owner.Send(command);

        Assert.Equal("OK", result.Reply);
        Assert.Empty(grants);
    }

    [Fact]
    public void NoServer_ExitCode3_AndNoGrant()
    {
        var owner = Make(NewId(), TimeSpan.FromMilliseconds(200));
        Assert.True(owner.TryAcquire());
        var grants = new List<int>();
        owner.AllowForeground = grants.Add;
        owner.SuppressForegroundGrant = false;

        var result = owner.Send("SHOW");

        Assert.Equal(3, result.ExitCode);
        Assert.Empty(grants);
    }
}
