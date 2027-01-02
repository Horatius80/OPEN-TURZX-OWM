// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S09 sec 4.1-4.6, 5, 7.4, acceptance A07-A11.
public class SettingsViewModelTests
{
    [Fact]
    public async Task A07_ValidSetting_WritesToStore_OnlyAfterDebounce()
    {
        var store = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        var result = vm.TrySet("Set.General.Theme", "dark");

        Assert.True(result.Accepted);
        Assert.Null(result.ErrorKey);
        Assert.Equal(0, store.WriteCount);
        await vm.FlushAsync();
        Assert.Equal("dark", store.Read("ui.theme"));
    }

    [Fact]
    public async Task A07_UpdateToggle_PersistsCheckEnabled()
    {
        var store = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        var result = vm.TrySet("Set.Update.Enabled", "true");
        await vm.FlushAsync();

        Assert.True(result.Accepted);
        Assert.Equal("true", store.Read("update.checkEnabled"));
    }

    [Theory]
    [InlineData("Set.General.AutostartDelay", "-1")]
    public async Task A07_OutOfRangeInput_IsRejectedWithError_AndNothingWritten(string controlId, string value)
    {
        var store = new FakeAppSettingsStore();
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

        var result = vm.TrySet(controlId, value);
        await vm.FlushAsync();

        Assert.False(result.Accepted);
        Assert.False(string.IsNullOrEmpty(result.ErrorKey));
        AssertErrorKeyInLang(result.ErrorKey);
        Assert.Equal(0, store.WriteCount);
    }

    [Theory]
    [InlineData(WeatherState.NoKey, "no-key")]
    [InlineData(WeatherState.NoLocation, "no-location")]
    [InlineData(WeatherState.InvalidKey, "invalid-key")]
    [InlineData(WeatherState.RateLimited, "rate-limited")]
    [InlineData(WeatherState.Offline, "offline")]
    [InlineData(WeatherState.BadResponse, "bad-response")]
    [InlineData(WeatherState.Stale, "stale")]
    [InlineData(WeatherState.Ok, "ok")]
    public void A10_EachWeatherState_RendersStatusKey(WeatherState state, string name)
    {
        var vm = new WeatherViewModel(new FakeWeatherStateSource(state), new FakeAppSettingsStore(), new FakeDialogService());

        Assert.Equal("wx.state." + name, vm.StatusKey);
    }

    [Fact]
    public void A10_WeatherStateChange_UpdatesStatus_WithoutOpeningDialog()
    {
        var weather = new FakeWeatherStateSource(WeatherState.Ok);
        var dialogs = new FakeDialogService();
        var vm = new WeatherViewModel(weather, new FakeAppSettingsStore(), dialogs);

        weather.Set(WeatherState.Offline);

        Assert.Equal("wx.state.offline", vm.StatusKey);
        Assert.Empty(dialogs.Requests);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(15, false)]
    [InlineData(16, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void A10_KeyLength_Validated_EmptyAccepted(int length, bool accepted)
    {
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());

        var result = vm.SetKeyInput(new string('a', length));

        Assert.Equal(accepted, result.Accepted);
        Assert.Equal(!accepted, result.ErrorKey != null);
    }

    [Fact]
    public void A10_StoredKey_NeverAppears_InKeyDisplay()
    {
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        const string key = "abcdefghijklmnop";
        Assert.Equal("none", vm.KeyDisplay);

        var result = vm.SetKeyInput(key);

        Assert.True(result.Accepted);
        Assert.Equal("set", vm.KeyDisplay);
        Assert.DoesNotContain(key, vm.KeyDisplay);
    }

    [Fact]
    public async Task A11_DeviceForget_OpensConfirm_CancelKeepsData()
    {
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService { Answer = false };
        var list = new DeviceListViewModel(devices, dialogs);

        var forgotten = await list.ForgetAsync(0);

        Assert.False(forgotten);
        AssertCancelConfirm(dialogs);
        Assert.Single(devices.Devices);
    }

    [Fact]
    public async Task A11_WeatherKeyClear_OpensConfirm_CancelKeepsKey()
    {
        var dialogs = new FakeDialogService { Answer = false };
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.Ok), new FakeAppSettingsStore(), dialogs);
        Assert.True(vm.SetKeyInput("abcdefghijklmnop").Accepted);

        var cleared = await vm.ClearKeyAsync();

        Assert.False(cleared);
        AssertCancelConfirm(dialogs);
        Assert.Equal("set", vm.KeyDisplay);
    }

    [Fact]
    public async Task A11_FirmwareApply_OpensConfirm_CancelAppliesNothing()
    {
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService { Answer = false };
        var list = new DeviceListViewModel(devices, dialogs);
        list.Select(0);
        var detail = list.Detail;
        Assert.NotNull(detail);

        var applied = await detail.ApplyFirmwareAsync("fw.bin");

        Assert.False(applied);
        AssertCancelConfirm(dialogs);
    }

    // S09 sec 4.1-4.7: value binding (GetValue), gating (IsEnabled), button actions (ExecuteAction).
    [Theory]
    [InlineData("Set.Display.Units", "display.units", "imperial")]
    [InlineData("Set.General.AutostartDelay", "shell.autostartDelaySec", "120")]
    [InlineData("Set.General.Theme", "ui.theme", "dark")]
    public void S09_GetValue_ReturnsStoredValue_ForKeyedControl(string controlId, string key, string stored)
    {
        var store = new FakeAppSettingsStore();
        store.Write(key, stored);
        var vm = CreateVm(store);

        var value = vm.GetValue(controlId);

        Assert.NotNull(value);
        Assert.Equal(stored, value);
    }

    [Theory]
    [InlineData("Set.Update.Enabled", "false")]
    public void S09_GetValue_ReturnsSpecDefault_WhenNothingStored(string controlId, string expected)
    {
        var vm = CreateVm(new FakeAppSettingsStore());

        var value = vm.GetValue(controlId);

        Assert.NotNull(value);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("Set.General.AutostartDelay", "120")]
    [InlineData("Set.General.Theme", "dark")]
    [InlineData("Set.Display.Units", "metric")]
    public void S09_GetValue_ReflectsAcceptedTrySet_BeforeFlush(string controlId, string value)
    {
        var vm = CreateVm(new FakeAppSettingsStore());

        var result = vm.TrySet(controlId, value);

        Assert.True(result.Accepted);
        Assert.Equal(value, vm.GetValue(controlId));
    }

    // S09 SC2/SC3: Set.Display.Units (metric|imperial) persists display.units only; it must not touch ui.theme.
    [Fact]
    public async Task S09_SelectImperial_PersistsDisplayUnits_AndLeavesUiThemeUntouched()
    {
        var store = new FakeAppSettingsStore();
        var vm = CreateVm(store);

        var result = vm.TrySet("Set.Display.Units", "imperial");
        await vm.FlushAsync();

        Assert.True(result.Accepted);
        Assert.Null(result.ErrorKey);
        Assert.Equal("imperial", store.Read("display.units"));
        Assert.Equal("imperial", vm.GetValue("Set.Display.Units"));
        Assert.Null(store.Read("ui.theme"));
    }

    [Fact]
    public void S21_AutostartDelay_AlwaysEnabled()
    {
        var vm = CreateVm(new FakeAppSettingsStore());
        Assert.True(vm.IsEnabled("Set.General.AutostartDelay"));

        var on = vm.TrySet("Set.General.Autostart", "true");
        Assert.True(on.Accepted);
        Assert.True(vm.IsEnabled("Set.General.AutostartDelay"));

        var off = vm.TrySet("Set.General.Autostart", "false");
        Assert.True(off.Accepted);
        Assert.True(vm.IsEnabled("Set.General.AutostartDelay"));
    }

    [Theory]
    [InlineData("Set.General.Autostart", "true", "Set.General.AutostartDelay")]
    public void S09_DependencyChange_RaisesPropertyChanged_ForGatedControl(string sourceId, string value, string gatedId)
    {
        var vm = CreateVm(new FakeAppSettingsStore());
        var names = new List<string?>();
        vm.PropertyChanged += (_, e) => names.Add(e.PropertyName);

        var result = vm.TrySet(sourceId, value);

        Assert.True(result.Accepted);
        Assert.NotEmpty(names);
        var indexerName = $"Item[{gatedId}]";
        Assert.Contains(names, n => string.IsNullOrEmpty(n) || n == "Item[]" || n == indexerName || n == gatedId);
    }

    // S08 sec 3.2 / S09 sec 4.1 / R6, A-095: autostart is applied on Save; failure reverts.
    [Fact]
    public void S08_AutostartToggleOn_CallsApplyOnce_WithCurrentDelay_AndGetValueTrue()
    {
        var autostart = new FakeAutostartController(AutostartApplyResult.Success);
        var vm = CreateVm(new FakeAppSettingsStore(), autostart);

        var result = vm.TrySet("Set.General.Autostart", "true");
        Assert.Empty(autostart.Calls);
        vm.SaveCommand.Execute(null);

        Assert.True(result.Accepted);
        Assert.Equal(new[] { (true, 0) }, autostart.Calls);
        Assert.Equal("true", vm.GetValue("Set.General.Autostart"));
    }

    [Fact]
    public async Task S08_AutostartApplyFails_RevertsToggle_SetsErrorKey_AndLeavesStoreUnchanged()
    {
        var store = new FakeAppSettingsStore();
        var autostart = new FakeAutostartController(AutostartApplyResult.Failure("access denied"));
        var vm = CreateVm(store, autostart);

        Assert.True(vm.TrySet("Set.General.Autostart", "true").Accepted);
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();

        Assert.Equal("set.error.autostart", vm.SaveMessage);
        AssertErrorKeyInLang(vm.SaveMessage);
        Assert.Single(autostart.Calls);
        Assert.Equal("false", vm.GetValue("Set.General.Autostart"));
        Assert.Null(store.Read("shell.autostart"));
        Assert.Equal(0, store.WriteCount);
    }

    [Fact]
    public void S08_AutostartDelayChanged_WhileOn_ReappliesWithNewDelay()
    {
        var autostart = new FakeAutostartController(AutostartApplyResult.Success);
        var vm = CreateVm(new FakeAppSettingsStore(), autostart);
        Assert.True(vm.TrySet("Set.General.Autostart", "true").Accepted);
        vm.SaveCommand.Execute(null);
        autostart.Calls.Clear();

        var result = vm.TrySet("Set.General.AutostartDelay", "45");
        Assert.Empty(autostart.Calls);
        vm.SaveCommand.Execute(null);

        Assert.True(result.Accepted);
        Assert.Equal(new[] { (true, 45) }, autostart.Calls);
    }

    [Fact]
    public void S08_AutostartDelayChanged_WhileOff_DoesNotCallApply()
    {
        var autostart = new FakeAutostartController(AutostartApplyResult.Success);
        var vm = CreateVm(new FakeAppSettingsStore(), autostart);

        var result = vm.TrySet("Set.General.AutostartDelay", "45");
        vm.SaveCommand.Execute(null);

        Assert.True(result.Accepted);
        Assert.Empty(autostart.Calls);
    }

    // S09 R6: ErrorKey is always a lang key from lang/en.json (set.error.*).
    private static void AssertErrorKeyInLang(string? errorKey, [CallerFilePath] string sourcePath = "")
    {
        Assert.False(string.IsNullOrEmpty(errorKey));
        var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "..", "..", ".."));
        var enPath = Path.Combine(repoRoot, "lang", "en.json");
        Assert.True(File.Exists(enPath), $"lang file missing: {enPath}");
        using var doc = JsonDocument.Parse(File.ReadAllText(enPath));
        Assert.True(doc.RootElement.TryGetProperty(errorKey!, out _), $"ErrorKey '{errorKey}' not in lang/en.json");
    }

    private static SettingsViewModel CreateVm(FakeAppSettingsStore store, IAutostartController autostart) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, autostart);

    private static SettingsViewModel CreateVm(FakeAppSettingsStore store) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());

    private sealed class UnsavedStore : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _values = new() { ["telemetry.sensor.gpu"] = "auto" };

        public bool SaveOk { get; set; }

        public int WriteCount { get; private set; }

        public string? Read(string key) => _values.GetValueOrDefault(key);

        public void Write(string key, string value)
        {
            _values[key] = value;
            WriteCount++;
        }

        public bool SaveIfPending() => SaveOk;
    }

    private sealed class CountingRestarter : IAppRestarter
    {
        public int Calls { get; private set; }

        public Task RestartAsync()
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private static SettingsViewModel CreateVm(UnsavedStore store, FakeDialogService dialogs, CountingRestarter restarter) =>
        new(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, null, null, restarter);

    [Fact]
    public void Save_StoreNotSaved_ShowsSaveError()
    {
        var store = new UnsavedStore();
        var vm = CreateVm(store, new FakeDialogService(), new CountingRestarter());
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.TrySet("Set.General.Theme", "dark");

        vm.SaveCommand.Execute(null);

        Assert.Equal("set.error.save", vm.SaveMessage);
        Assert.Contains(nameof(vm.SaveMessage), raised);
    }

    [Fact]
    public async Task Save_StoreNotSaved_KeepsPendingCityUnsaved_NoDialog()
    {
        var dialogs = new FakeDialogService { Answer = true };
        var restarter = new CountingRestarter();
        var vm = CreateVm(new UnsavedStore(), dialogs, restarter);
        vm.AttachCitySearch(new OneCitySearch(), new UnusedCitySink(), () => "en");
        vm.CitySearchText = "Praha";
        await vm.SearchCityAsync();
        vm.SelectedCity = Assert.Single(vm.CityResults);

        vm.SaveCommand.Execute(null);

        Assert.Equal("set.error.save", vm.SaveMessage);
        Assert.Empty(dialogs.Requests);
        Assert.Equal(0, restarter.Calls);
        Assert.True(vm.HasUnsaved);
    }

    private sealed class OneCitySearch : ICitySearch
    {
        public Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct) =>
            Task.FromResult(new CitySearchOutcome(CitySearchStatus.Found, new[] { new CityResult("Praha, CZ", 50.0755, 14.4378) }));
    }

    private sealed class UnusedCitySink : IWeatherSettingsSink
    {
        public bool HasKey => true;

        public void SaveKey(string apiKey) => throw new InvalidOperationException("SaveKey not expected.");

        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) =>
            throw new InvalidOperationException("the city must not be saved after a failed save.");
    }

    [Fact]
    public async Task ConfirmExit_StoreNotSaved_ShowsSaveError()
    {
        var vm = CreateVm(new UnsavedStore(), new FakeDialogService { Answer = true }, new CountingRestarter());
        vm.SetPending("Set.General.Theme", "dark");

        Assert.True(await vm.ConfirmExitAsync());

        Assert.Equal("set.error.save", vm.SaveMessage);
    }

    private sealed class FakeShellActions : IShellActions
    {
        public List<string> Calls { get; } = new();

        public void ImportOld() => Calls.Add(nameof(ImportOld));
        public void OpenSettingsFolder() => Calls.Add(nameof(OpenSettingsFolder));
        public void RetryFpsHelper() => Calls.Add(nameof(RetryFpsHelper));
        public void CheckUpdateNow() => Calls.Add(nameof(CheckUpdateNow));
        public void OpenLogFolder() => Calls.Add(nameof(OpenLogFolder));
        public void OpenWeather() => Calls.Add(nameof(OpenWeather));
        public void OpenProjectPage() { }
    }

    private static void AssertCancelConfirm(FakeDialogService dialogs)
    {
        Assert.Single(dialogs.Requests);
        Assert.Equal("Dlg.Confirm", dialogs.Requests[0].DialogId);
        Assert.Equal(DialogButton.Cancel, dialogs.Requests[0].DefaultButton);
    }
}

internal sealed class FakeFpsStatusSource : IFpsStatusSource
{
    public FakeFpsStatusSource(FpsState state)
    {
        State = state;
    }

    public FpsState State { get; private set; }

    public event EventHandler? Changed;

    public void Set(FpsState state)
    {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeWeatherStateSource : IWeatherStateSource
{
    public FakeWeatherStateSource(WeatherState state)
    {
        State = state;
    }

    public WeatherState State { get; private set; }

    public event EventHandler? Changed;

    public void Set(WeatherState state)
    {
        State = state;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

internal sealed class FakeSensorHelperLauncher : ISensorHelperLauncher
{
    private ElevationOutcome _outcome;

    public FakeSensorHelperLauncher(ElevationOutcome outcome)
    {
        _outcome = outcome;
    }

    public int LaunchCount { get; private set; }
    public ElevationOutcome Outcome { set => _outcome = value; }

    public Task<ElevationOutcome> RequestElevationAsync()
    {
        LaunchCount++;
        return Task.FromResult(_outcome);
    }
}

internal sealed class FakeAutostartController : IAutostartController
{
    private readonly AutostartApplyResult _result;

    public FakeAutostartController(AutostartApplyResult result)
    {
        _result = result;
    }

    public List<(bool Enabled, int DelaySec)> Calls { get; } = new();

    public AutostartApplyResult Apply(bool enabled, int delaySec)
    {
        Calls.Add((enabled, delaySec));
        return _result;
    }
}
