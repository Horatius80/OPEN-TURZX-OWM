// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S21 VM seam: sensor rows, model overrides, Fahrenheit, theme mode + delay pending until Save, commands.
public class SettingsS21ViewModelTests
{
    private sealed class Shell : IShellActions
    {
        public List<string> Calls { get; } = new();
        public void ImportOld() { }
        public void OpenSettingsFolder() { }
        public void RetryFpsHelper() { }
        public void CheckUpdateNow() { }
        public void OpenLogFolder() { }
        public void OpenWeather() => Calls.Add("weather");
        public void OpenProjectPage() { }
        public void DownloadLog() => Calls.Add("log");
    }

    private sealed class Sensors : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => controlId == "Set.Sensors.Gpu"
            ? new[] { "GPU #0: Intel(R) UHD Graphics 770", "GPU #1: NVIDIA GeForce RTX 4080 SUPER" }
            : new[] { "CPU Package", "GPU Core" };
    }

    private static SettingsViewModel Make(FakeAppSettingsStore s, Shell? shell = null, ISensorOptionsSource? o = null) =>
        new(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, shell, null, o);

    [Fact]
    public void SensorOptions_DefaultIsAutoOnly_SourceEntriesFollowAuto()
    {
        var s = new FakeAppSettingsStore();
        Assert.Equal(new[] { "auto" }, Make(s).SensorOptions("Set.Sensors.Gpu"));
        Assert.Equal(new[] { "auto", "GPU #0: Intel(R) UHD Graphics 770", "GPU #1: NVIDIA GeForce RTX 4080 SUPER" }, Make(s, null, new Sensors()).SensorOptions("Set.Sensors.Gpu"));
    }

    [Theory]
    [InlineData("Set.Sensors.Netcard", "telemetry.netcard")]
    [InlineData("Set.Sensors.CpuTemp", "telemetry.cpuTempSensor")]
    [InlineData("Set.Sensors.CpuUsage", "telemetry.cpuUsageSource")]
    [InlineData("Set.Sensors.CpuVolt", "telemetry.sensor.cpuVolt")]
    [InlineData("Set.Sensors.Gpu", "telemetry.sensor.gpu")]
    [InlineData("Set.Sensors.CpuFan", "telemetry.sensor.cpuFan")]
    [InlineData("Set.Sensors.Pump", "telemetry.sensor.pump")]
    [InlineData("Set.Sensors.CaseFan1", "telemetry.sensor.caseFan1")]
    [InlineData("Set.Sensors.CaseFan2", "telemetry.sensor.caseFan2")]
    public async Task SensorRow_DefaultsAuto_SelectionWritesKey(string id, string key)
    {
        var s = new FakeAppSettingsStore();
        var vm = Make(s);
        Assert.Equal("auto", vm.GetValue(id));
        Assert.True(vm.TrySet(id, "GPU Core").Accepted);
        await vm.FlushAsync();
        if (id == "Set.Sensors.Gpu")
        {
            // S37 (restart flow): gpu is save-gated; selection must not write, restart becomes pending.
            Assert.Null(s.Read(key));
            Assert.True(vm.HasPendingRestart);
        }
        else
        {
            Assert.Equal("GPU Core", s.Read(key));
        }
        Assert.False(vm.TrySet(id, "").Accepted);
    }

    [Fact]
    public async Task Fahrenheit_MapsDisplayUnits_Live()
    {
        var s = new FakeAppSettingsStore();
        var vm = Make(s);
        Assert.False(vm.Fahrenheit);
        vm.Fahrenheit = true;
        await vm.FlushAsync();
        Assert.Equal("imperial", s.Read("display.units"));
        Assert.True(Make(s).Fahrenheit);
        vm.Fahrenheit = false;
        await vm.FlushAsync();
        Assert.Equal("metric", s.Read("display.units"));
    }

    [Fact]
    public async Task Model_Override_AutoWhenEmpty_PendingUntilSave()
    {
        var s = new FakeAppSettingsStore();
        s.Write("telemetry.modelOverride.gpu", "RTX 4060");
        var vm = Make(s);
        Assert.True(vm.IsModelAuto("Set.Model.Cpu"));
        Assert.False(vm.IsModelAuto("Set.Model.Gpu"));
        Assert.Equal("RTX 4060", vm.GetValue("Set.Model.Gpu"));

        Assert.True(vm.SetPending("Set.Model.Cpu", "Ryzen 9").Accepted);
        Assert.Equal("Ryzen 9", vm.GetValue("Set.Model.Cpu"));
        Assert.Null(s.Read("telemetry.modelOverride.cpu"));
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Equal("Ryzen 9", s.Read("telemetry.modelOverride.cpu"));

        vm.SetPending("Set.Model.Cpu", "");
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.True(Make(s).IsModelAuto("Set.Model.Cpu"));
    }

    [Fact]
    public async Task ThemeMode_PendingUntilSave_InvalidRejected()
    {
        var s = new FakeAppSettingsStore();
        var vm = Make(s);
        Assert.Equal("system", vm.GetValue("Set.General.Theme"));
        Assert.False(vm.SetPending("Set.General.Theme", "neon").Accepted);
        Assert.True(vm.SetPending("Set.General.Theme", "dark").Accepted);
        Assert.Equal("dark", vm.GetValue("Set.General.Theme"));
        Assert.Null(s.Read("ui.theme"));
        var changed = 0;
        vm.UiThemeChanged += (_, _) => changed++;
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Equal("dark", s.Read("ui.theme"));
        Assert.Equal(1, changed);
        Assert.Equal("set.saved", vm.SaveMessage);
    }

    [Fact]
    public async Task Delay_AlwaysEnabled_AnyNonNegativeInt_ErrorKey_AppliedOnSave()
    {
        var s = new FakeAppSettingsStore();
        var vm = Make(s);
        Assert.True(vm.IsEnabled("Set.General.AutostartDelay"));
        foreach (var bad in new[] { "-1", "x", "", "1.5" })
        {
            var r = vm.SetPending("Set.General.AutostartDelay", bad);
            Assert.False(r.Accepted);
            Assert.Equal("set.error.range", r.ErrorKey);
        }
        Assert.True(vm.SetPending("Set.General.AutostartDelay", "301").Accepted);
        Assert.Null(s.Read("shell.autostartDelaySec"));
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Equal("301", s.Read("shell.autostartDelaySec"));
    }

    [Fact]
    public void Commands_RouteToShell_SafeWithoutShell()
    {
        var sh = new Shell();
        var vm = Make(new FakeAppSettingsStore(), sh);
        vm.LangWeatherCommand.Execute(null);
        vm.DownloadLogCommand.Execute(null);
        Assert.Equal(new[] { "weather", "log" }, sh.Calls);
        var none = Make(new FakeAppSettingsStore());
        none.LangWeatherCommand.Execute(null);
        none.DownloadLogCommand.Execute(null);
    }

    // S24 rule 4. Seam: optional 8th ctor arg Func<string controlId, string?> autoName = EFFECTIVE auto name
    // (App composes ModelNameResolver with info.shortNames; the VM never shortens). Auto on = read-only, IsEnabled false,
    // SetPending rejected. SetModelAuto(id, false) prefills the effective name; SetModelAuto(id, true) clears the override.
    private static SettingsViewModel MakeAuto(FakeAppSettingsStore s, Func<string, string?> autoName) =>
        new(s, new FakeFpsStatusSource(FpsState.Off), new FakeDialogService(), null, null, null, null, autoName);

    [Theory]
    [InlineData("Set.Model.Cpu", "telemetry.modelOverride.cpu", "AMD Ryzen 9 9950X")]
    [InlineData("Set.Model.Gpu", "telemetry.modelOverride.gpu", "NVIDIA RTX 4080 SUPER")]
    [InlineData("Set.Model.Ram", "telemetry.modelOverride.ram", "64G DDR5 3600")]
    public void S24_Rule4_AutoChecked_BoxShowsEffectiveAutoName_ReadOnly(string id, string key, string effective)
    {
        var s = new FakeAppSettingsStore();
        var vm = MakeAuto(s, _ => effective);
        Assert.True(vm.IsModelAuto(id));
        Assert.Equal(effective, vm.GetValue(id));
        Assert.False(vm.IsEnabled(id));
        Assert.False(vm.SetPending(id, "Typed").Accepted);
        Assert.Equal(effective, vm.GetValue(id));
        Assert.Null(s.Read(key));
    }

    [Theory]
    [InlineData("Set.Model.Cpu", "telemetry.modelOverride.cpu", "AMD Ryzen 9 9950X")]
    [InlineData("Set.Model.Gpu", "telemetry.modelOverride.gpu", "NVIDIA RTX 4080 SUPER")]
    [InlineData("Set.Model.Ram", "telemetry.modelOverride.ram", "64G DDR5 3600")]
    public async Task S24_Rule4_UncheckAuto_PrefillsEffectiveName_Editable(string id, string key, string effective)
    {
        var s = new FakeAppSettingsStore();
        var vm = MakeAuto(s, _ => effective);
        vm.SetModelAuto(id, false);
        Assert.False(vm.IsModelAuto(id));
        Assert.Equal(effective, vm.GetValue(id));
        Assert.True(vm.IsEnabled(id));
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Equal(effective, s.Read(key));
        Assert.True(vm.SetPending(id, "My Box").Accepted);
        Assert.Equal("My Box", vm.GetValue(id));
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public async Task Language_PendingUntilSave_AcceptsEveryKnownCode(string code)
    {
        var s = new FakeAppSettingsStore();
        var vm = Make(s);
        Assert.Equal("auto", vm.GetValue("Set.General.Language"));
        Assert.True(vm.SetPending("Set.General.Language", code).Accepted);
        Assert.Equal(code, vm.GetValue("Set.General.Language"));
        Assert.Null(s.Read("language"));
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Equal(code, s.Read("language"));
    }

    [Fact]
    public async Task Language_PendingSelectionEqualStored_WritesNothingWrong()
    {
        var s = new FakeAppSettingsStore();
        s.Write("language", "de");
        var vm = Make(s);
        Assert.Equal("de", vm.GetValue("Set.General.Language"));
        Assert.True(vm.SetPending("Set.General.Language", "de").Accepted);
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Equal("de", s.Read("language"));
    }

    [Theory]
    [InlineData("nl")]
    [InlineData("es")]
    [InlineData("")]
    [InlineData("DE")]
    public async Task Language_UnknownCode_RejectedWithChoice(string code)
    {
        var s = new FakeAppSettingsStore();
        var vm = Make(s);
        var r = vm.SetPending("Set.General.Language", code);
        Assert.False(r.Accepted);
        Assert.Equal("set.error.choice", r.ErrorKey);
        Assert.Equal("auto", vm.GetValue("Set.General.Language"));
        Assert.Null(s.Read("language"));
    }

    [Theory]
    [InlineData("Set.Model.Cpu", "telemetry.modelOverride.cpu", "AMD Ryzen 9 9950X")]
    [InlineData("Set.Model.Gpu", "telemetry.modelOverride.gpu", "NVIDIA RTX 4080 SUPER")]
    [InlineData("Set.Model.Ram", "telemetry.modelOverride.ram", "64G DDR5 3600")]
    public async Task S24_Rule4_RecheckAuto_ClearsOverrideToNull(string id, string key, string effective)
    {
        var s = new FakeAppSettingsStore();
        s.Write(key, "Custom Name");
        var vm = MakeAuto(s, _ => effective);
        Assert.False(vm.IsModelAuto(id));
        vm.SetModelAuto(id, true);
        Assert.True(vm.IsModelAuto(id));
        Assert.Equal(effective, vm.GetValue(id));
        vm.SaveCommand.Execute(null);
        await vm.FlushAsync();
        Assert.Null(s.Read(key));
        Assert.True(MakeAuto(s, _ => effective).IsModelAuto(id));
    }

    // T682: whitespace-only override = Auto (ModelNameResolver.Resolve uses IsNullOrWhiteSpace).
    [Theory]
    [InlineData("Set.Model.Cpu", "telemetry.modelOverride.cpu", "AMD Ryzen 9 9950X")]
    [InlineData("Set.Model.Gpu", "telemetry.modelOverride.gpu", "NVIDIA RTX 4080 SUPER")]
    [InlineData("Set.Model.Ram", "telemetry.modelOverride.ram", "64G DDR5 3600")]
    public void S24_Rule4_WhitespaceOverride_CountsAsAuto(string id, string key, string effective)
    {
        var s = new FakeAppSettingsStore();
        s.Write(key, "   ");
        var vm = MakeAuto(s, _ => effective);
        Assert.True(vm.IsModelAuto(id));
        Assert.Equal(effective, vm.GetValue(id));
    }
}
