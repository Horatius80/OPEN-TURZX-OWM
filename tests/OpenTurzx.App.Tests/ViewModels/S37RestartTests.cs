// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// T1611: Set.Sensors.Gpu (telemetry.sensor.gpu) applies and saves like the other sensor combos: no dialog, no restart.
// T14d3: exit with unsaved form changes asks once.
// Fakes only: no real restart, no real dialog.
public class S37RestartTests
{
    private const string GpuId = "Set.Sensors.Gpu";
    private const string GpuKey = "telemetry.sensor.gpu";
    private const string NewGpu = "GPU #2: Test Card";

    private sealed class CountingRestarter : IAppRestarter
    {
        public int Calls;
        public Task RestartAsync() { Calls++; return Task.CompletedTask; }
    }

    private static SettingsViewModel Make(IAppSettingsStore store, IDialogService dialogs, IAppRestarter? restarter) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, null, null, restarter);

    private static FakeAppSettingsStore StoreWithGpuAuto()
    {
        var s = new FakeAppSettingsStore();
        s.Write(GpuKey, "auto");
        return s;
    }

    [Fact]
    public async Task Gpu_Selection_IsStored_NoDialog_NoRestart_NothingUnsaved()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = new CountingRestarter();
        var vm = Make(store, dlg, rs);

        Assert.True(vm.TrySet(GpuId, NewGpu).Accepted);
        await vm.FlushAsync();

        Assert.Equal(NewGpu, store.Read(GpuKey));
        Assert.Equal(NewGpu, vm.GetValue(GpuId));
        Assert.False(vm.HasUnsaved);
        Assert.True(await vm.ConfirmExitAsync());
        Assert.Empty(dlg.Requests);
        Assert.Equal(0, rs.Calls);
    }

    [Fact]
    public async Task Save_AfterGpuSelection_AsksNothing()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = new CountingRestarter();
        var vm = Make(store, dlg, rs);
        Assert.True(vm.TrySet(GpuId, NewGpu).Accepted);

        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();

        Assert.Equal(NewGpu, store.Read(GpuKey));
        Assert.Equal("set.saved", vm.SaveMessage);
        Assert.Empty(dlg.Requests);
        Assert.Equal(0, rs.Calls);
    }

    // T14d3a RED: exit with unsaved form changes (Yes = save, No = drop). Seams looked up at runtime.
    private const string ThemeId = "Set.General.Theme";
    private const string ThemeKey = "ui.theme";

    private static bool HasUnsaved(SettingsViewModel vm)
    {
        var p = typeof(SettingsViewModel).GetProperty("HasUnsaved")
            ?? throw new Xunit.Sdk.XunitException("seam missing: public bool SettingsViewModel.HasUnsaved");
        return (bool)p.GetValue(vm)!;
    }

    private static Task<bool> ConfirmExit(SettingsViewModel vm)
    {
        var m = typeof(SettingsViewModel).GetMethod("ConfirmExitAsync", Type.EmptyTypes)
            ?? throw new Xunit.Sdk.XunitException("seam missing: public Task<bool> SettingsViewModel.ConfirmExitAsync()");
        return (Task<bool>)m.Invoke(vm, null)!;
    }

    [Fact]
    public void T14d3_Seams_Exist_HasUnsaved_ConfirmExitAsync()
    {
        Assert.NotNull(typeof(SettingsViewModel).GetProperty("HasUnsaved"));
        Assert.NotNull(typeof(SettingsViewModel).GetMethod("ConfirmExitAsync", Type.EmptyTypes));
    }

    [Fact]
    public async Task T14d3_EmptyForm_ExitsWithoutDialog()
    {
        var dlg = new FakeDialogService { Answer = true };
        var vm = Make(new FakeAppSettingsStore(), dlg, null);

        Assert.False(HasUnsaved(vm));
        Assert.True(await ConfirmExit(vm));
        Assert.Empty(dlg.Requests);
    }

    [Fact]
    public async Task T14d3_PendingYes_SavesKey_AsksOnce_WithExitUnsavedIdAndYesNoKeys()
    {
        var store = new FakeAppSettingsStore();
        var dlg = new FakeDialogService { Answer = true };
        var vm = Make(store, dlg, null);
        Assert.True(vm.SetPending(ThemeId, "dark").Accepted);
        Assert.True(HasUnsaved(vm));

        Assert.True(await ConfirmExit(vm));

        Assert.Equal("dark", store.Read(ThemeKey));
        var req = Assert.Single(dlg.Requests);
        Assert.Equal("Dlg.ExitUnsaved", req.DialogId);
        Assert.Equal("dlg.btn.yes", typeof(ConfirmRequest).GetProperty("OkLabelKey")?.GetValue(req));
        Assert.Equal("dlg.btn.no", typeof(ConfirmRequest).GetProperty("CancelLabelKey")?.GetValue(req));
    }

    [Fact]
    public async Task T14d3_PendingNo_DropsForm_StoreUnchanged_ExitProceeds()
    {
        var store = new FakeAppSettingsStore();
        var dlg = new FakeDialogService { Answer = false };
        var vm = Make(store, dlg, null);
        Assert.True(vm.SetPending(ThemeId, "dark").Accepted);

        Assert.True(await ConfirmExit(vm));

        Assert.Null(store.Read(ThemeKey));
        Assert.Equal(0, store.WriteCount);
        Assert.Single(dlg.Requests);
        Assert.False(HasUnsaved(vm));
    }

    [Fact]
    public async Task T14d3_ConcurrentConfirmExit_ShowsOneDialog()
    {
        var store = new FakeAppSettingsStore();
        var dlg = new GatedDialog();
        var vm = Make(store, dlg, null);
        Assert.True(vm.SetPending(ThemeId, "dark").Accepted);

        var first = ConfirmExit(vm);
        var second = ConfirmExit(vm);
        dlg.Gate.SetResult(true);
        await Task.WhenAll(first, second);

        Assert.Single(dlg.Requests);
    }

    [Fact]
    public async Task T14d3_PendingYes_StoreIoError_StillExits_ShowsSaveError()
    {
        var store = new ThrowingStore();
        var dlg = new FakeDialogService { Answer = true };
        var vm = Make(store, dlg, null);
        Assert.True(vm.SetPending(ThemeId, "dark").Accepted);

        Assert.True(await ConfirmExit(vm));

        Assert.Single(dlg.Requests);
        Assert.Equal("set.error.save", vm.SaveMessage);
    }

    [Fact]
    public async Task T14d3b1_SecondExit_AwaitsInFlightConfirm_NotImmediateTrue()
    {
        var store = new FakeAppSettingsStore();
        var dlg = new GatedDialog();
        var vm = Make(store, dlg, null);
        Assert.True(vm.SetPending(ThemeId, "dark").Accepted);

        var first = ConfirmExit(vm);
        var second = ConfirmExit(vm);
        await Task.Delay(100);

        Assert.False(first.IsCompleted);
        Assert.False(second.IsCompleted, "2nd exit must await the in-flight confirm, not return true while the dialog is open");

        dlg.Gate.SetResult(true);
        var results = await Task.WhenAll(first, second);

        Assert.All(results, Assert.True);
        Assert.Single(dlg.Requests);
        Assert.Equal("dark", store.Read("ui.theme"));
    }

    private sealed class GatedDialog : IDialogService
    {
        public List<ConfirmRequest> Requests { get; } = new();
        public TaskCompletionSource<bool> Gate { get; } = new();

        public Task<bool> ConfirmAsync(ConfirmRequest request)
        {
            Requests.Add(request);
            return Gate.Task;
        }
    }

    private sealed class ThrowingStore : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _v = new();
        public string? Read(string key) => _v.TryGetValue(key, out var x) ? x : null;
        public int WriteCount => 0;
        public void Write(string key, string value) => throw new IOException("disk full");
    }
}
