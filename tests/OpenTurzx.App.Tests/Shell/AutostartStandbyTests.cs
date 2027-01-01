// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Shell;
using Xunit;
using AutostartApplyResult = OpenTurzx.App.ViewModels.AutostartApplyResult;

namespace OpenTurzx.App.Tests.Shell;

// T1260: a failed standby service install is reported; autostart stays on. Fakes only.
public class AutostartStandbyTests
{
    private const string Toggle = "Set.General.Autostart";
    private const string Error = "set.error.standby";

    private static readonly AutostartApplyResult NotInstalled = new(true, SettingsViewModel.StandbyNotInstalledReason);

    [Theory]
    [InlineData(true, false, SettingsViewModel.StandbyNotInstalledReason)]
    [InlineData(true, true, null)]
    [InlineData(false, false, null)]
    public void Controller_ReportsOnlyFailedInstallOnEnable(bool enabled, bool installed, string? reason)
    {
        var calls = new List<bool>();
        var controller = new AutostartController(new FakeScheduler(), @"C:\x\app.exe", null, on => { calls.Add(on); return installed; });

        var result = controller.Apply(enabled, 0);

        Assert.True(result.Succeeded);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(new[] { enabled }, calls);
    }

    [Fact]
    public void Controller_FailedTask_DoesNotSyncStandby()
    {
        var calls = 0;
        var controller = new AutostartController(new FakeScheduler { Throw = true }, @"C:\x\app.exe", null, _ => { calls++; return false; });

        var result = controller.Apply(true, 0);

        Assert.False(result.Succeeded);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Controller_FakeSchedulerWithoutDelegate_Succeeds() =>
        Assert.Equal(AutostartApplyResult.Success.Reason, new AutostartController(new FakeScheduler(), @"C:\x\app.exe", null).Apply(true, 0).Reason);

    [Fact]
    public void Save_ToggleOn_InstallFailed_ShowsOneError_AndKeepsAutostartOn()
    {
        var store = new FakeAppSettingsStore();
        var dialogs = new FakeDialogService();
        var vm = CreateVm(store, dialogs, new FakeAutostartController(NotInstalled));

        vm.TrySet(Toggle, "true");
        vm.SaveCommand.Execute(null);

        Assert.Equal(Error, Assert.Single(dialogs.Requests).Message);
        Assert.Equal("true", vm.GetValue(Toggle));
        Assert.Equal("true", store.Read("shell.autostart"));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void Save_InstalledOrSwitchedOff_ShowsNothing(string value, bool success)
    {
        var dialogs = new FakeDialogService();
        var autostart = new FakeAutostartController(success ? AutostartApplyResult.Success : NotInstalled);
        var vm = CreateVm(new FakeAppSettingsStore(), dialogs, autostart);

        vm.TrySet(Toggle, value);
        vm.SaveCommand.Execute(null);

        Assert.Single(autostart.Calls);
        Assert.Empty(dialogs.Requests);
    }

    [Fact]
    public void Save_DelayChangeOnly_ShowsNothing()
    {
        var store = new FakeAppSettingsStore();
        store.Write("shell.autostart", "true");
        var dialogs = new FakeDialogService();
        var autostart = new FakeAutostartController(NotInstalled);
        var vm = CreateVm(store, dialogs, autostart);

        Assert.True(vm.TrySet("Set.General.AutostartDelay", "5").Accepted);
        vm.SaveCommand.Execute(null);

        Assert.Single(autostart.Calls);
        Assert.Empty(dialogs.Requests);
    }

    [Fact]
    public void Save_TaskFailed_KeepsPresentError_WithoutDialog()
    {
        var dialogs = new FakeDialogService();
        var vm = CreateVm(new FakeAppSettingsStore(), dialogs, new FakeAutostartController(AutostartApplyResult.Failure("denied")));

        vm.TrySet(Toggle, "true");
        vm.SaveCommand.Execute(null);

        Assert.Equal("set.error.autostart", vm.SaveMessage);
        Assert.Empty(dialogs.Requests);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task ExitPrompt_InstallFailed_ShowsErrorOnlyOnYes(bool answer, int errors)
    {
        var dialogs = new FakeDialogService { Answer = answer };
        var autostart = new FakeAutostartController(NotInstalled);
        var vm = CreateVm(new FakeAppSettingsStore(), dialogs, autostart);
        vm.TrySet(Toggle, "true");

        Assert.True(await vm.ConfirmExitAsync());

        Assert.Equal(errors, autostart.Calls.Count);
        Assert.Equal(1 + errors, dialogs.Requests.Count);
        Assert.Equal(errors, dialogs.Requests.Count(r => r.Message == Error));
    }

    private static SettingsViewModel CreateVm(FakeAppSettingsStore store, FakeDialogService dialogs, IAutostartController autostart) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, autostart);

    private sealed class FakeScheduler : ITaskSchedulerService
    {
        private string? _stored;
        public bool Throw;

        public void Create(string xml)
        {
            if (Throw) throw new InvalidOperationException("denied");
            _stored = xml;
        }

        public void Delete() => _stored = null;

        public string? QueryXml() => _stored;
    }
}
