// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Windows.Forms;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T672: tray icon opens on a single left click. Pure decision seam, no icon and no OS input.
public sealed class TrayClickTests
{
    private sealed class FakeCommands : ITrayCommands
    {
        public int Shows;
        public int Others;
        public void Show() => Shows++;
        public void TurnOnScreen() => Others++;
        public void Exit() => Others++;
        public void ExitAndTurnOff() => Others++;
    }

    private sealed class NoBalloons : IBalloonSink
    {
        public void Show(string kind, string text) { }
    }

    private static (TrayHost Host, FakeCommands Commands) Create()
    {
        var commands = new FakeCommands();
        return (new TrayHost(new TrayMenuViewModel(k => k, "1.0", commands, new NoBalloons())), commands);
    }

    // NotifyIcon reports MouseClick with a click count of 0; 1 is the ordinary single click.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SingleLeftClick_InvokesShowOnce(int clicks)
    {
        var (host, commands) = Create();
        host.HandleClick(MouseButtons.Left, clicks);
        Assert.Equal(1, commands.Shows);
        Assert.Equal(0, commands.Others);
    }

    [Theory]
    [InlineData(MouseButtons.Right)]
    [InlineData(MouseButtons.Middle)]
    public void OtherButtons_DoNotInvokeShow(MouseButtons button)
    {
        var (host, commands) = Create();
        host.HandleClick(button, 1);
        Assert.Equal(0, commands.Shows);
        Assert.Equal(0, commands.Others);
    }

    [Fact]
    public void DoubleClick_InvokesShowOnlyOnce()
    {
        var (host, commands) = Create();
        host.HandleClick(MouseButtons.Left, 1);
        host.HandleClick(MouseButtons.Left, 2);
        Assert.Equal(1, commands.Shows);
    }

    [Fact]
    public void DoubleClickEvent_LeftButton_InvokesShow()
    {
        var (host, commands) = Create();
        host.HandleDoubleClick(MouseButtons.Left);
        host.HandleDoubleClick(MouseButtons.Right);
        Assert.Equal(1, commands.Shows);
    }

    [Fact]
    public void ClickFollowedByDoubleClick_InvokesShowOnlyOnce()
    {
        var (host, commands) = Create();
        host.HandleClick(MouseButtons.Left, 1);
        host.HandleDoubleClick(MouseButtons.Left);
        Assert.Equal(1, commands.Shows);
    }
}