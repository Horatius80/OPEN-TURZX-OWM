// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.ViewModels;

// S08 2.5: tray menu order, texts, visibility, commands.
public class TrayMenuViewModelTests
{
    private sealed class FakeCommands : ITrayCommands
    {
        public List<string> Calls { get; } = new();
        public void Show() => Calls.Add("Show");
        public void TurnOnScreen() => Calls.Add("TurnOnScreen");
        public void Exit() => Calls.Add("Exit");
        public void ExitAndTurnOff() => Calls.Add("ExitAndTurnOff");
    }

    private sealed class FakeBalloons : IBalloonSink
    {
        public List<(string Kind, string Text)> Shown { get; } = new();
        public void Show(string kind, string text) => Shown.Add((kind, text));
    }

    private static readonly Dictionary<string, string> En = new()
    {
        ["tray.tooltip.label"] = "OpenTURZX",
        ["tray.show.label"] = "Show",
        ["tray.turnon.label"] = "Turn on screen",
        ["tray.exit.label"] = "Exit",
        ["tray.exitoff.label"] = "Exit and turn off screen",
    };

    private static TrayMenuViewModel Create(
        Dictionary<string, string> texts,
        FakeCommands cmds,
        FakeBalloons balloons,
        string version = "1.2.3") =>
        new(k => texts[k], version, cmds, balloons);

    [Fact]
    public void Items_AreInFixedOrder_WithLocalizedTexts()
    {
        var vm = Create(new(En), new FakeCommands(), new FakeBalloons());

        Assert.Equal(
            new[] { "Tray.Show", "Tray.TurnOn", "Tray.Exit", "Tray.ExitOff" },
            vm.Items.Select(i => i.Id).ToArray());
        Assert.Equal(
            new[] { "Show", "Turn on screen", "Exit", "Exit and turn off screen" },
            vm.Items.Select(i => i.Text).ToArray());
    }

    [Fact]
    public void Tooltip_ContainsProductLabelAndVersion()
    {
        var vm = Create(new(En), new FakeCommands(), new FakeBalloons(), version: "9.8.7");

        Assert.Contains("OpenTURZX", vm.Tooltip);
        Assert.Contains("9.8.7", vm.Tooltip);
    }

    [Fact]
    public void TurnOnItem_AlwaysVisible()
    {
        var vm = Create(new(En), new FakeCommands(), new FakeBalloons());

        Assert.True(vm.Items.Single(i => i.Id == "Tray.TurnOn").Visible);

        vm.SetScreenOff(true);
        Assert.True(vm.Items.Single(i => i.Id == "Tray.TurnOn").Visible);

        vm.SetScreenOff(false);
        Assert.True(vm.Items.Single(i => i.Id == "Tray.TurnOn").Visible);
    }

    [Fact]
    public void Invoke_Show_CallsShowOnce()
    {
        var cmds = new FakeCommands();
        var vm = Create(new(En), cmds, new FakeBalloons());

        vm.Invoke("Tray.Show");

        Assert.Equal(new[] { "Show" }, cmds.Calls);
    }

    [Fact]
    public void Invoke_TurnOn_CallsTurnOnScreenOnce()
    {
        var cmds = new FakeCommands();
        var vm = Create(new(En), cmds, new FakeBalloons());
        vm.SetScreenOff(true);

        vm.Invoke("Tray.TurnOn");

        Assert.Equal(new[] { "TurnOnScreen" }, cmds.Calls);
    }

    [Fact]
    public void Invoke_Exit_CallsExitOnce()
    {
        var cmds = new FakeCommands();
        var vm = Create(new(En), cmds, new FakeBalloons());

        vm.Invoke("Tray.Exit");

        Assert.Equal(new[] { "Exit" }, cmds.Calls);
    }

    [Fact]
    public void Invoke_ExitOff_CallsExitAndTurnOffOnce()
    {
        var cmds = new FakeCommands();
        var vm = Create(new(En), cmds, new FakeBalloons());

        vm.Invoke("Tray.ExitOff");

        Assert.Equal(new[] { "ExitAndTurnOff" }, cmds.Calls);
    }

    [Fact]
    public void RefreshTexts_UpdatesItemsAndTooltip_AfterLanguageSwitch()
    {
        var texts = new Dictionary<string, string>(En);
        var vm = Create(texts, new FakeCommands(), new FakeBalloons());

        texts["tray.show.label"] = "Anzeigen";
        texts["tray.exit.label"] = "Beenden";
        texts["tray.tooltip.label"] = "OpenTURZX DE";
        vm.RefreshTexts();

        Assert.Equal("Anzeigen", vm.Items.Single(i => i.Id == "Tray.Show").Text);
        Assert.Equal("Beenden", vm.Items.Single(i => i.Id == "Tray.Exit").Text);
        Assert.Contains("OpenTURZX DE", vm.Tooltip);
    }

    // T12b2 RED: TrayMenuViewModel.NotifyBoot(bool) is bound at runtime (no compile coupling).
    private static readonly Dictionary<string, string> BootTexts = new(En)
    {
        ["tray.boot.msg"] = "Open TURZX is running. Display: {status}",
        ["tray.boot.connected"] = "connected",
        ["tray.boot.disconnected"] = "disconnected",
    };

    private static void CallNotifyBoot(TrayMenuViewModel vm, bool connected)
    {
        var m = typeof(TrayMenuViewModel).GetMethod("NotifyBoot", new[] { typeof(bool) });
        Assert.True(m is not null, "seam missing: TrayMenuViewModel.NotifyBoot(bool)");
        m!.Invoke(vm, new object[] { connected });
    }

    [Fact]
    public void NotifyBoot_Connected_ShowsBootBalloon_WithConnectedStatus_NoRawPlaceholder()
    {
        var balloons = new FakeBalloons();
        var vm = Create(new(BootTexts), new FakeCommands(), balloons);

        CallNotifyBoot(vm, true);

        var shown = Assert.Single(balloons.Shown);
        Assert.Equal("boot", shown.Kind);
        Assert.Equal("Open TURZX is running. Display: connected", shown.Text);
        Assert.DoesNotContain("{status}", shown.Text);
    }

    [Fact]
    public void NotifyBoot_Disconnected_ShowsBootBalloon_WithDisconnectedStatus_NoRawPlaceholder()
    {
        var balloons = new FakeBalloons();
        var vm = Create(new(BootTexts), new FakeCommands(), balloons);

        CallNotifyBoot(vm, false);

        var shown = Assert.Single(balloons.Shown);
        Assert.Equal("boot", shown.Kind);
        Assert.Equal("Open TURZX is running. Display: disconnected", shown.Text);
        Assert.DoesNotContain("{status}", shown.Text);
    }
}
