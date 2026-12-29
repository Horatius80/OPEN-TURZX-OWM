// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T350 (A-094, A-095, A-102): delay is any int >= 0 (default 0); autostart and delay are applied only on Save
// (or Yes in the exit warning). Fakes only.
public class T350SettingsSaveTests
{
    private const string AutoId = "Set.General.Autostart";
    private const string DelayId = "Set.General.AutostartDelay";
    private const string AutoKey = "shell.autostart";
    private const string DelayKey = "shell.autostartDelaySec";

    private static SettingsViewModel Make(FakeAppSettingsStore store, FakeAutostartController autostart, FakeDialogService? dialogs = null) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), dialogs ?? new FakeDialogService(), null, null, autostart);

    private static FakeAutostartController Ok() => new(AutostartApplyResult.Success);

    [Theory]
    [InlineData("0")]
    [InlineData("7")]
    [InlineData("500")]
    [InlineData("2147483647")]
    public void Delay_AnyNonNegativeInt_IsHeld_AndWrittenOnSave(string value)
    {
        var store = new FakeAppSettingsStore();
        var vm = Make(store, Ok());

        Assert.True(vm.TrySet(DelayId, value).Accepted);
        Assert.True(vm.SetPending(DelayId, value).Accepted);
        Assert.Equal(0, store.WriteCount);

        vm.SaveCommand.Execute(null);

        Assert.Equal(value, store.Read(DelayKey));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(" 12 ")]
    [InlineData("12.5")]
    [InlineData("2147483648")]
    public void Delay_Invalid_IsRejected_AndNothingHeld(string value)
    {
        var vm = Make(new FakeAppSettingsStore(), Ok());

        foreach (var r in new[] { vm.TrySet(DelayId, value), vm.SetPending(DelayId, value) })
        {
            Assert.False(r.Accepted);
            Assert.Equal("set.error.range", r.ErrorKey);
        }

        Assert.False(vm.HasUnsaved);
    }

    [Fact]
    public void Delay_Default_IsZero()
    {
        Assert.Equal("0", Make(new FakeAppSettingsStore(), Ok()).GetValue(DelayId));
    }

    [Fact]
    public async Task AutostartAndDelay_Changed_NotAppliedOrWritten_UntilSave()
    {
        var store = new FakeAppSettingsStore();
        var autostart = Ok();
        var vm = Make(store, autostart);

        Assert.True(vm.TrySet(AutoId, "true").Accepted);
        Assert.True(vm.TrySet(DelayId, "500").Accepted);
        await vm.FlushAsync();

        Assert.Empty(autostart.Calls);
        Assert.Equal(0, store.WriteCount);
        Assert.Equal("true", vm.GetValue(AutoId));
        Assert.True(vm.HasUnsaved);

        vm.SaveCommand.Execute(null);

        Assert.Equal(new[] { (true, 500) }, autostart.Calls);
        Assert.Equal("true", store.Read(AutoKey));
        Assert.Equal("500", store.Read(DelayKey));
        Assert.Equal("set.saved", vm.SaveMessage);
        Assert.False(vm.HasUnsaved);
    }

    [Fact]
    public void Save_DelayOnly_WhileAutostartOn_ReappliesWithNewDelay()
    {
        var store = new FakeAppSettingsStore();
        store.Write(AutoKey, "true");
        var autostart = Ok();
        var vm = Make(store, autostart);

        Assert.True(vm.SetPending(DelayId, "45").Accepted);
        vm.SaveCommand.Execute(null);

        Assert.Equal(new[] { (true, 45) }, autostart.Calls);
    }

    [Fact]
    public void Save_ApplyFails_RevertsToggle_SetsError_AndWritesNothing()
    {
        var store = new FakeAppSettingsStore();
        var vm = Make(store, new FakeAutostartController(AutostartApplyResult.Failure("access denied")));
        Assert.True(vm.TrySet(AutoId, "true").Accepted);

        vm.SaveCommand.Execute(null);

        Assert.Equal("set.error.autostart", vm.SaveMessage);
        Assert.Equal("false", vm.GetValue(AutoId));
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void Save_NothingPending_DoesNotWriteOrApply()
    {
        var store = new FakeAppSettingsStore();
        var autostart = Ok();

        Make(store, autostart).SaveCommand.Execute(null);

        Assert.Empty(autostart.Calls);
        Assert.Equal(0, store.WriteCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExitWarning_AppliesAutostart_OnlyOnYes(bool yes)
    {
        var store = new FakeAppSettingsStore();
        var autostart = Ok();
        var dialogs = new FakeDialogService { Answer = yes };
        var vm = Make(store, autostart, dialogs);
        Assert.True(vm.TrySet(AutoId, "true").Accepted);
        Assert.True(vm.SetPending(DelayId, "9").Accepted);

        Assert.True(await vm.ConfirmExitAsync());

        Assert.Single(dialogs.Requests);
        Assert.Equal(yes ? new[] { (true, 9) } : Array.Empty<(bool, int)>(), autostart.Calls);
        Assert.Equal(yes ? "true" : null, store.Read(AutoKey));
    }
}
