// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S37 T14a/T14b RED: saving a restart-needed key (telemetry.sensor.gpu, Set.Sensors.Gpu) asks Yes/No.
// Yes = key saved + IAppRestarter.RestartAsync once. No = key NOT stored, HasPendingRestart true, live keys saved.
// New seams are looked up at runtime (no compile-RED): IAppRestarter, SettingsViewModel ctor param, HasPendingRestart.
// Fakes only: no real restart, no real dialog.
public class S37RestartTests
{
    private const string GpuId = "Set.Sensors.Gpu";
    private const string GpuKey = "telemetry.sensor.gpu";
    private const string NewGpu = "GPU #2: Test Card";

    private static Type RestarterType() =>
        typeof(SettingsViewModel).Assembly.GetType("OpenTurzx.App.ViewModels.IAppRestarter")
        ?? throw new Xunit.Sdk.XunitException("seam missing: interface OpenTurzx.App.ViewModels.IAppRestarter { Task RestartAsync(); } (Contracts.cs)");

    // Runtime proxy for IAppRestarter (type does not exist yet at compile time).
    public class RestarterProxy : DispatchProxy
    {
        public int Calls;
        public Exception? Throw;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            return Task.CompletedTask;
        }
    }

    private static RestarterProxy NewRestarter(Exception? toThrow = null)
    {
        var create = typeof(DispatchProxy).GetMethods().First(m => m.Name == "Create" && m.GetGenericArguments().Length == 2);
        var proxy = (RestarterProxy)create.MakeGenericMethod(RestarterType(), typeof(RestarterProxy)).Invoke(null, null)!;
        proxy.Throw = toThrow;
        return proxy;
    }

    private static SettingsViewModel Make(IAppSettingsStore store, IDialogService dialogs, RestarterProxy? restarter)
    {
        var rt = RestarterType();
        var ctor = typeof(SettingsViewModel).GetConstructors()
            .FirstOrDefault(c => c.GetParameters().Any(p => p.ParameterType == rt))
            ?? throw new Xunit.Sdk.XunitException("seam missing: SettingsViewModel ctor with trailing IAppRestarter? restarter = null");
        var ps = ctor.GetParameters();
        var args = new object?[ps.Length];
        for (var i = 0; i < ps.Length; i++)
        {
            args[i] = ps[i].ParameterType == typeof(IAppSettingsStore) ? store
                : ps[i].ParameterType == typeof(IFpsStatusSource) ? new FakeFpsStatusSource(FpsState.Off)
                : ps[i].ParameterType == typeof(IDialogService) ? dialogs
                : ps[i].ParameterType == rt ? restarter
                : null;
        }
        return (SettingsViewModel)ctor.Invoke(args);
    }

    private static bool Pending(SettingsViewModel vm)
    {
        var p = typeof(SettingsViewModel).GetProperty("HasPendingRestart")
            ?? throw new Xunit.Sdk.XunitException("seam missing: public bool SettingsViewModel.HasPendingRestart");
        return (bool)p.GetValue(vm)!;
    }

    private static async Task Save(SettingsViewModel vm, Func<bool> done)
    {
        vm.SaveCommand.Execute(null);
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        await vm.FlushAsync();
    }

    private static void StageGpu(SettingsViewModel vm, string value = NewGpu) =>
        Assert.True(vm.SetPending(GpuId, value).Accepted, "Set.Sensors.Gpu must be staged in the form (SetPending accepts it) until Save");

    private static FakeAppSettingsStore StoreWithGpuAuto()
    {
        var s = new FakeAppSettingsStore();
        s.Write(GpuKey, "auto");
        return s;
    }

    [Fact]
    public void Seams_Exist_IAppRestarter_CtorParam_HasPendingRestart()
    {
        Assert.NotNull(RestarterType());
        Assert.NotNull(typeof(SettingsViewModel).GetProperty("HasPendingRestart"));
        Assert.Contains(typeof(SettingsViewModel).GetConstructors(), c => c.GetParameters().Any(p => p.ParameterType == RestarterType()));
    }

    [Fact]
    public async Task T14d2_RestartConfirm_UsesYesNoLabelKeys()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        await Save(vm, () => rs.Calls > 0);

        var req = Assert.Single(dlg.Requests);
        Assert.Equal("Dlg.RestartConfirm", req.DialogId);
        var ok = typeof(ConfirmRequest).GetProperty("OkLabelKey");
        var cancel = typeof(ConfirmRequest).GetProperty("CancelLabelKey");
        Assert.NotNull(ok);
        Assert.NotNull(cancel);
        Assert.Equal("dlg.btn.yes", ok!.GetValue(req));
        Assert.Equal("dlg.btn.no", cancel!.GetValue(req));
    }

    [Fact]
    public async Task Gpu_Yes_StoresKey_RestartsOnce_AsksWithRestartConfirmId()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        await Save(vm, () => rs.Calls > 0);

        Assert.Equal(NewGpu, store.Read(GpuKey));
        Assert.Equal(1, rs.Calls);
        Assert.Single(dlg.Requests);
        Assert.Equal("Dlg.RestartConfirm", dlg.Requests[0].DialogId);
        Assert.Equal("set.saved", vm.SaveMessage);
    }

    [Fact]
    public async Task NonRestartOnlySave_NoDialog_NoRestart()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        Assert.True(vm.SetPending("Set.General.Theme", "dark").Accepted);

        await Save(vm, () => dlg.Requests.Count > 0);
        await Task.Delay(50);

        Assert.Equal("dark", store.Read("ui.theme"));
        Assert.Empty(dlg.Requests);
        Assert.Equal(0, rs.Calls);
    }

    [Fact]
    public async Task GpuEqualsStored_NoDialog_NoRestart()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm, "auto");

        await Save(vm, () => dlg.Requests.Count > 0);
        await Task.Delay(50);

        Assert.Empty(dlg.Requests);
        Assert.Equal(0, rs.Calls);
        Assert.False(Pending(vm));
    }

    [Fact]
    public async Task Mixed_Yes_BothKeysStored_OneRestart()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        Assert.True(vm.SetPending("Set.General.Theme", "light").Accepted);
        StageGpu(vm);

        await Save(vm, () => rs.Calls > 0);

        Assert.Equal("light", store.Read("ui.theme"));
        Assert.Equal(NewGpu, store.Read(GpuKey));
        Assert.Equal(1, rs.Calls);
    }

    [Fact]
    public async Task Mixed_No_LiveKeySaved_GpuNotStored_RestartSkipped()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = false };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        Assert.True(vm.SetPending("Set.General.Theme", "light").Accepted);
        StageGpu(vm);

        await Save(vm, () => dlg.Requests.Count > 0);
        await Task.Delay(50);

        Assert.Equal("light", store.Read("ui.theme"));
        Assert.Equal("auto", store.Read(GpuKey));
        Assert.Equal(0, rs.Calls);
    }

    [Fact]
    public async Task Gpu_No_KeyNotStored_HasPendingRestart_ValueStaysInForm_PartialMessage()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = false };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        await Save(vm, () => dlg.Requests.Count > 0);
        await Task.Delay(50);

        Assert.Equal("auto", store.Read(GpuKey));
        Assert.True(Pending(vm));
        Assert.Equal(NewGpu, vm.GetValue(GpuId));
        Assert.Equal(0, rs.Calls);
        Assert.Equal("set.saved.partial", vm.SaveMessage);
    }

    [Fact]
    public async Task Gpu_No_ThenSaveAgain_AsksAgain()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = false };
        var vm = Make(store, dlg, NewRestarter());
        StageGpu(vm);

        await Save(vm, () => dlg.Requests.Count >= 1);
        await Task.Delay(50);
        await Save(vm, () => dlg.Requests.Count >= 2);

        Assert.Equal(2, dlg.Requests.Count);
    }

    [Fact]
    public async Task Gpu_No_ThenRevertToStored_NoPendingRestart()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = false };
        var vm = Make(store, dlg, NewRestarter());
        StageGpu(vm);
        await Save(vm, () => dlg.Requests.Count > 0);
        await Task.Delay(50);
        Assert.True(Pending(vm));

        StageGpu(vm, "auto");

        Assert.False(Pending(vm));
    }

    [Fact]
    public async Task DoubleSave_WhileDialogOpen_AsksOnce()
    {
        var store = StoreWithGpuAuto();
        var dlg = new GatedDialog();
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        vm.SaveCommand.Execute(null);
        for (var i = 0; i < 200 && dlg.Requests.Count == 0; i++) await Task.Delay(10);
        vm.SaveCommand.Execute(null);
        await Task.Delay(50);
        dlg.Gate.TrySetResult(true);
        for (var i = 0; i < 200 && rs.Calls == 0; i++) await Task.Delay(10);

        Assert.Single(dlg.Requests);
        Assert.Equal(1, rs.Calls);
    }

    [Fact]
    public async Task NullRestarter_Yes_SavesOnly_NoThrow()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var vm = Make(store, dlg, null);
        StageGpu(vm);

        await Save(vm, () => dlg.Requests.Count > 0);
        await Task.Delay(50);

        Assert.Equal(NewGpu, store.Read(GpuKey));
    }

    [Fact]
    public async Task RestarterThrows_KeyStaysStored_ErrorMessage()
    {
        var store = StoreWithGpuAuto();
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter(new InvalidOperationException("boom"));
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        await Save(vm, () => rs.Calls > 0);
        await Task.Delay(50);

        Assert.Equal(NewGpu, store.Read(GpuKey));
        Assert.Equal("set.error.restart", vm.SaveMessage);
    }

    [Fact]
    public async Task FlushIoError_Yes_NoRestart_SaveError()
    {
        var store = new ThrowingStore();
        store.Seed(GpuKey, "auto");
        var dlg = new FakeDialogService { Answer = true };
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        await Save(vm, () => dlg.Requests.Count > 0).ContinueWith(_ => { });
        await Task.Delay(50);

        Assert.Equal(0, rs.Calls);
        Assert.Equal("set.error.save", vm.SaveMessage);
    }

    [Fact]
    public async Task GatedDialog_RepickWhileOpen_Yes_StoresLatestValue_NothingStaged()
    {
        const string Other = "GPU #3: Other Card";
        var store = StoreWithGpuAuto();
        var dlg = new GatedDialog();
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        vm.SaveCommand.Execute(null);
        for (var i = 0; i < 200 && dlg.Requests.Count == 0; i++) await Task.Delay(10);
        Assert.Single(dlg.Requests);
        StageGpu(vm, Other);
        dlg.Gate.TrySetResult(true);
        for (var i = 0; i < 200 && rs.Calls == 0; i++) await Task.Delay(10);
        await Task.Delay(50);

        Assert.Equal(Other, store.Read(GpuKey));
        Assert.Equal(1, rs.Calls);
        Assert.False(Pending(vm), "nothing staged must be left after Yes");
    }

    [Fact]
    public async Task GatedDialog_RepickBackToStored_Yes_NoWrite_NoPending()
    {
        var store = StoreWithGpuAuto();
        var dlg = new GatedDialog();
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        vm.SaveCommand.Execute(null);
        for (var i = 0; i < 200 && dlg.Requests.Count == 0; i++) await Task.Delay(10);
        Assert.Single(dlg.Requests);
        StageGpu(vm, "auto");
        dlg.Gate.TrySetResult(true);
        await Task.Delay(150);

        Assert.Equal("auto", store.Read(GpuKey));
        Assert.False(Pending(vm));
        Assert.Equal(0, rs.Calls);
    }

    [Fact]
    public async Task ConfirmThrowsNonIo_SaveErrorMessage_NoRestart()
    {
        var store = StoreWithGpuAuto();
        var dlg = new ThrowingDialog();
        var rs = NewRestarter();
        var vm = Make(store, dlg, rs);
        StageGpu(vm);

        vm.SaveCommand.Execute(null);
        for (var i = 0; i < 200 && dlg.Requests == 0; i++) await Task.Delay(10);
        await Task.Delay(100);

        Assert.Equal("set.error.save", vm.SaveMessage);
        Assert.Equal(0, rs.Calls);
        Assert.Equal("auto", store.Read(GpuKey));
    }

    [Fact]
    public void SetPending_Gpu_RaisesPropertyChanged_HasPendingRestart_OnChangeAndRevert()
    {
        var vm = Make(StoreWithGpuAuto(), new FakeDialogService(), NewRestarter());
        var names = new List<string?>();
        ((System.ComponentModel.INotifyPropertyChanged)vm).PropertyChanged += (_, e) => names.Add(e.PropertyName);

        StageGpu(vm);
        Assert.Contains("HasPendingRestart", names);

        names.Clear();
        StageGpu(vm, "auto");
        Assert.Contains("HasPendingRestart", names);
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

    private sealed class ThrowingDialog : IDialogService
    {
        public int Requests;

        public Task<bool> ConfirmAsync(ConfirmRequest request)
        {
            Requests++;
            throw new InvalidOperationException("dialog host gone");
        }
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
        public void Seed(string k, string v) => _v[k] = v;
        public string? Read(string key) => _v.TryGetValue(key, out var x) ? x : null;
        public int WriteCount => 0;
        public void Write(string key, string value) => throw new IOException("disk full");
    }
}
