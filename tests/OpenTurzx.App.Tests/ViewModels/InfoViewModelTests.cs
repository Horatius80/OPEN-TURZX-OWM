// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Globalization;
using System.IO;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests;

// S14 sec 2.4 (Info dashboard data), S06 ids / units / 2.3 formats, task U6.
// Pure VM: fake telemetry source + fake 1 Hz tick. Culture pinned to invariant for decimal formats.
public class InfoViewModelTests
{
    private const string Em = "—";

    [Fact]
    public void CpuFields_MapFromS06Ids_WithFormatAndBarFraction()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("Ryzen 7 5800X", vm.CpuModelText);
        Assert.Equal("42%", vm.CpuLoadText);
        AssertFraction(0.42, vm.CpuLoadFraction);
        Assert.Equal("55°", vm.CpuTempText);
        AssertFraction(0.55, vm.CpuTempFraction);
        Assert.Equal("4200M", vm.CpuClockText);
        AssertFraction(4200.0 / 6000.0, vm.CpuClockFraction);
        Assert.Equal("1200R", vm.CpuFanText);
        AssertFraction(1200.0 / 8000.0, vm.CpuFanFraction);
    }

    [Fact]
    public void GpuFields_MapFromS06Ids_WithFormatAndBarFraction()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("RTX 4070", vm.GpuModelText);
        Assert.Equal("30%", vm.GpuLoadText);
        AssertFraction(0.30, vm.GpuLoadFraction);
        Assert.Equal("60°", vm.GpuTempText);
        AssertFraction(0.60, vm.GpuTempFraction);
        Assert.Equal("2500M", vm.GpuClockText);
        AssertFraction(2500.0 / 5000.0, vm.GpuClockFraction);
        Assert.Equal("2000R", vm.GpuFanText);
        AssertFraction(2000.0 / 8000.0, vm.GpuFanFraction);
    }

    [Fact]
    public void RamFields_MapTotalLoadFreeUsed_WithFractionsOverRamTotalMb()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("16G", vm.RamTotalText);
        Assert.Equal("50%", vm.RamLoadText);
        AssertFraction(0.50, vm.RamLoadFraction);
        Assert.Equal("8192M", vm.RamFreeText);
        AssertFraction(8192.0 / 16384.0, vm.RamFreeFraction);
        Assert.Equal("8192M", vm.RamUsedText);
        AssertFraction(8192.0 / 16384.0, vm.RamUsedFraction);
    }

    // S24 RAM header design: ram.model (status Ok, non-blank) wins over the "<n>G" fallback.
    [Fact]
    public void RamTotalText_UsesRamModel_WhenModelIsPresent()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("ram.model", "64G DDR5 3600");
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("64G DDR5 3600", vm.RamTotalText);
    }

    // S24 RAM header design: without ram.model the header falls back to "<n>G" from ram.total.gb.
    [Fact]
    public void RamTotalText_FallsBackToTotalGb_WhenRamModelMissing()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("16G", vm.RamTotalText);
    }

    // T626 (UD:28, PM A-091): RAM card shows size + type + frequency on one line; no long/short toggle control.
    [Fact]
    public void RamTotalText_NoLineBreak_AndNoToggleControlInXaml()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("ram.model", "64G DDR5 3600");
        var (vm, tick) = Create(src);
        tick.Fire();

        // VM: the RAM header text must never contain a line break (one-line display).
        Assert.DoesNotContain("\n", vm.RamTotalText);
        Assert.DoesNotContain("\r", vm.RamTotalText);

        // View: InfoView.xaml must not contain a toggle/toggle-button/checkbox control on the RAM card.
        string appDir = FindAppDir();
        string xamlPath = Path.Combine(appDir, "Views", "InfoView.xaml");
        string xaml = File.ReadAllText(xamlPath);

        // Extract the whole RAM card (from <!-- RAM --> to its closing InfoCard tag; inner comments included).
        int ramStart = xaml.IndexOf("<!-- RAM -->", StringComparison.Ordinal);
        Assert.True(ramStart >= 0, "RAM section comment not found in InfoView.xaml.");
        int ramEnd = xaml.IndexOf("</local:InfoCard>", ramStart, StringComparison.Ordinal);
        Assert.True(ramEnd > ramStart, "RAM card closing tag not found in InfoView.xaml.");
        string ramSection = xaml[ramStart..ramEnd];
        Assert.Contains("Info.Ram.Used", ramSection, StringComparison.Ordinal);

        // No long/short toggle AutomationId on the RAM card.
        Assert.DoesNotMatch("AutomationId=\"Info\\.Ram\\.[^\"]*(Toggle|Long|Short)", ramSection);

        // No toggle controls allowed in the RAM card section.
        Assert.DoesNotContain("ToggleButton", ramSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CheckBox", ramSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ComboBox", ramSection, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RadioButton", ramSection, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RamFree_AtOrAbove10240Mb_StaysInMegabytesWithMSuffix()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("ram.free", 12288);
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("12288M", vm.RamFreeText);
        AssertFraction(12288.0 / 16384.0, vm.RamFreeFraction);
    }

    [Fact]
    public void NetRates_ShowKiBsUpToOneMiB_ThenMiBs()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("net.up", 512.0);
        src.Set("net.down", 2048.0);
        var (vm, tick) = Create(src);
        tick.Fire();
        Assert.Equal("512KiB/s", vm.NetUpText);
        Assert.Equal("2MiB/s", vm.NetDownText);

        src.Set("net.up", 1024.0);
        tick.Fire();
        Assert.Equal("1024KiB/s", vm.NetUpText);
    }

    [Fact]
    public void NetHistory_RequestsSixtySamples_AndKeepsOldestFirstOrder()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var down = Enumerable.Range(0, 60).Select(i => (object?)(double)i).ToArray();
        down[5] = null;
        src.Histories["net.down"] = down;
        src.Histories["net.up"] = Enumerable.Range(0, 60).Select(i => (object?)(double)(100 + i)).ToArray();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Contains(("net.down", "", 60), src.HistoryCalls);
        Assert.Contains(("net.up", "", 60), src.HistoryCalls);
        Assert.Equal(60, vm.NetDownHistory.Count);
        Assert.Equal(0.0, vm.NetDownHistory[0]);
        Assert.Equal(59.0, vm.NetDownHistory[59]);
        Assert.Null(vm.NetDownHistory[5]);
        Assert.Equal(60, vm.NetUpHistory.Count);
        Assert.Equal(100.0, vm.NetUpHistory[0]);
        Assert.Equal(159.0, vm.NetUpHistory[59]);
    }

    [Fact]
    public void DiskTemp_UsesSelectedTemperatureDisk_NullShowsDashes()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("disk.temp", 41, "2"); // OS disk 1 excluded by the selection; first accepted disk is 2
        src.TempDisk = 2;
        var (vm, tick) = Create(src);
        tick.Fire();
        Assert.Equal("41°", vm.DiskTempText);
        src.TempDisk = null;
        tick.Fire();
        Assert.Equal("—", vm.DiskTempText);
    }

    [Fact]
    public void DiskRings_FourFixedDrivesSortedByLetter_WithVolumeUsedPerDrive()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Drives.Clear();
        src.Drives.AddRange(new[] { "D", "C", "F", "E", "G" });
        src.Set("disk.volume.used", 10, "C");
        src.Set("disk.volume.used", 20, "D");
        src.Set("disk.volume.used", 30, "E");
        src.Set("disk.volume.used", 40, "F");
        src.Set("disk.volume.used", 50, "G");
        var (vm, tick) = Create(src);
        tick.Fire();

        var rings = vm.DiskRings;
        Assert.Equal(4, rings.Count);
        Assert.Equal(new[] { "C", "D", "E", "F" }, rings.Select(r => r.Drive).ToArray());
        Assert.Equal(new[] { "10%", "20%", "30%", "40%" }, rings.Select(r => r.UsedText).ToArray());
        AssertFraction(0.10, rings[0].UsedFraction);
        AssertFraction(0.40, rings[3].UsedFraction);
    }

    [Fact]
    public void DiskTempAndActivity_UseSubOne()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("35°", vm.DiskTempText);
        AssertFraction(0.35, vm.DiskTempFraction);
        Assert.Equal("12%", vm.DiskActivityText);
        AssertFraction(0.12, vm.DiskActivityFraction);
    }

    [Fact]
    public void DataCard_PowerAndVoltage_FormatWithUnits()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("95W", vm.CpuPowerText);
        Assert.Equal("1.25V", vm.CpuVoltageText);
        Assert.Equal("150W", vm.GpuPowerText);
        Assert.Equal("0.90V", vm.GpuVoltageText);
    }

    [Fact]
    public void NullValues_ShowEmDash_AndEmptyBar_NeverZero()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        var (vm, tick) = Create(src);
        tick.Fire();

        var texts = new[]
        {
            vm.CpuModelText, vm.CpuLoadText, vm.CpuTempText, vm.CpuClockText, vm.CpuFanText,
            vm.GpuModelText, vm.GpuLoadText, vm.GpuTempText, vm.GpuClockText, vm.GpuFanText,
            vm.RamTotalText, vm.RamLoadText, vm.RamFreeText, vm.RamUsedText,
            vm.NetUpText, vm.NetDownText, vm.DiskTempText, vm.DiskActivityText,
            vm.CpuPowerText, vm.CpuVoltageText, vm.GpuPowerText, vm.GpuVoltageText,
        };
        foreach (var t in texts)
        {
            Assert.Equal(Em, t);
            Assert.NotEqual("0", t);
            Assert.NotEqual("00", t);
        }

        var fractions = new[]
        {
            vm.CpuLoadFraction, vm.CpuTempFraction, vm.CpuClockFraction, vm.CpuFanFraction,
            vm.GpuLoadFraction, vm.GpuTempFraction, vm.GpuClockFraction, vm.GpuFanFraction,
            vm.RamLoadFraction, vm.RamFreeFraction, vm.RamUsedFraction,
            vm.DiskTempFraction, vm.DiskActivityFraction,
        };
        foreach (var f in fractions)
            Assert.True(f is null || f == 0.0, "null sample must give an empty bar (null or 0), never a value.");

        Assert.Empty(vm.DiskRings);
    }

    [Fact]
    public void SafeMode_On_ShowsEmDashForCpuPowerVoltageFan_AndLimitedCaption()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.SafeMode = true;
        // S06 3.3: these keys are null with status null-safe-mode in safe mode.
        src.Set("cpu.power", null);
        src.Set("cpu.voltage", null);
        src.Set("cpu.fan", null);
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal(Em, vm.CpuPowerText);
        Assert.Equal(Em, vm.CpuVoltageText);
        Assert.Equal(Em, vm.CpuFanText);
        Assert.Equal("150W", vm.GpuPowerText);
        Assert.True(vm.LimitedSensors, "Data card must show the 'limited sensors' caption in safe mode (S14 2.4).");
    }

    [Fact]
    public void SafeMode_Off_HidesLimitedCaption()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.SafeMode = false;
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.False(vm.LimitedSensors);
        Assert.Equal("1.25V", vm.CpuVoltageText);
    }

    [Fact]
    public void Fahrenheit_ConvertsTextOnly_FractionStaysOnCelsius()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Fahrenheit = true;
        src.Set("cpu.temp", 50);
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("122°", vm.CpuTempText);
        AssertFraction(0.50, vm.CpuTempFraction);
    }

    [Fact]
    public void Fractions_ClampToZeroOne()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("cpu.load", 150);
        src.Set("cpu.temp", 200);
        var (vm, tick) = Create(src);
        tick.Fire();

        AssertFraction(1.0, vm.CpuLoadFraction);
        AssertFraction(1.0, vm.CpuTempFraction);
    }

    [Fact]
    public void PropertyChanged_OnTick_FiresOnlyForChangedFields()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        var (vm, tick) = Create(src);
        tick.Fire();

        var changed = new List<string>();
        ((INotifyPropertyChanged)vm).PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);

        src.Set("cpu.load", 43);
        Assert.Empty(changed); // no event without a tick (1 Hz tick drives updates)

        tick.Fire();
        Assert.Equal(new[] { "CpuLoadFraction", "CpuLoadText" }, changed.OrderBy(s => s, StringComparer.Ordinal).ToArray());

        changed.Clear();
        tick.Fire();
        Assert.Empty(changed);
    }

    // S24 rules 1-3, 6: the telemetry engine resolves names once; the VM must not shorten a user override again.
    [Fact]
    public void ShortNames_CpuModelOverride_IsNotReShortened()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("cpu.model", "My Custom CPU Name");
        var (vm, tick) = Create(src);
        vm.ShortNames = true;
        tick.Fire();

        Assert.Equal("My Custom CPU Name", vm.CpuModelLines);
        Assert.DoesNotContain("\n", vm.CpuModelLines);
    }

    [Fact]
    public void ShortNames_GpuModelOverride_IsNotReShortened()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("gpu.model", "My Custom GPU Name");
        var (vm, tick) = Create(src);
        vm.ShortNames = true;
        tick.Fire();

        Assert.Equal("My Custom GPU Name", vm.GpuModelLines);
        Assert.DoesNotContain("\n", vm.GpuModelLines);
    }

    [Fact]
    public void LongNames_CpuAndGpu_KeepTwoLineSplit_WhenShortNamesOff()
    {
        using var _ = new CultureScope();
        var src = SampleSet();
        src.Set("cpu.model", "Intel Core i7-12700K");
        src.Set("gpu.model", "NVIDIA GeForce RTX 4080 Super");
        var (vm, tick) = Create(src);
        vm.ShortNames = false;
        tick.Fire();

        Assert.Equal("Intel Core i7\n12700K", vm.CpuModelLines);
        Assert.Equal("NVIDIA GeForce\nRTX 4080 Super", vm.GpuModelLines);
    }

    // ---- helpers ----

    private static (InfoViewModel vm, FakeTick tick) Create(FakeInfoSource src)
    {
        var tick = new FakeTick();
        return (new InfoViewModel(src, tick), tick);
    }

    private static void AssertFraction(double expected, double? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected, actual!.Value, 6);
    }

    // Set A: every id in the S14 2.4 table filled.
    private static FakeInfoSource SampleSet()
    {
        var s = new FakeInfoSource();
        s.Set("cpu.model", "Ryzen 7 5800X");
        s.Set("cpu.load", 42);
        s.Set("cpu.temp", 55);
        s.Set("cpu.clock", 4200);
        s.Set("cpu.fan", 1200);
        s.Set("cpu.power", 95);
        s.Set("cpu.voltage", 1.25);
        s.Set("gpu.model", "RTX 4070");
        s.Set("gpu.load", 30);
        s.Set("gpu.temp", 60);
        s.Set("gpu.clock", 2500);
        s.Set("gpu.fan", 2000);
        s.Set("gpu.power", 150);
        s.Set("gpu.voltage", 0.9);
        s.Set("ram.total.gb", 16);
        s.Set("ram.total", 16384);
        s.Set("ram.load", 50);
        s.Set("ram.free", 8192);
        s.Set("ram.used", 8192);
        s.Set("net.up", 100.0);
        s.Set("net.down", 200.0);
        s.Set("disk.temp", 35, "1");
        s.Set("disk.activity", 12, "1");
        s.Drives.AddRange(new[] { "C" });
        s.Set("disk.volume.used", 10, "C");
        return s;
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

        public CultureScope()
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _previous;
        }
    }

    // S08 SCOPE11 / S14 U7 gap (c): display.units imperial must reach the Info source. Pure VM, no window.
    [Fact]
    public void ImperialDisplayUnits_EngineInfoSource_ShowsCpuTempInFahrenheit()
    {
        using var _ = new CultureScope();
        var engine = new EngineInfoSource(null, () => true);
        Assert.True(engine.Fahrenheit);

        var src = SampleSet();
        src.Fahrenheit = engine.Fahrenheit;
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("131°", vm.CpuTempText);
    }

    // S24 Brief B (RED): hover tooltips carry the raw full names and the RAM module list + total.
    [Fact]
    public void CpuTipText_IsRawFullName_EvenWhenShortOrOverrideModelShown()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("cpu.model", "R7 5800X");
        src.Set("cpu.model.full", "AMD Ryzen 7 5800X 8-Core Processor");
        var (vm, tick) = Create(src);
        vm.ShortNames = true;
        tick.Fire();

        Assert.Equal("R7 5800X", vm.CpuModelText);
        Assert.Equal("AMD Ryzen 7 5800X 8-Core Processor", TipOf(vm, "CpuTipText"));
    }

    [Fact]
    public void GpuTipText_IsRawFullName_EvenWhenShortModelShown()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("gpu.model", "RTX 4080 S");
        src.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("RTX 4080 S", vm.GpuModelText);
        Assert.Equal("NVIDIA GeForce RTX 4080 SUPER", TipOf(vm, "GpuTipText"));
    }

    [Fact]
    public void RamTipText_IsModuleLines_Newline_TotalLine_En()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("ram.modules", "2 x 16 GB DDR5 6000\n2 x 16 GB DDR5 5600");
        src.Set("ram.total.gb", 64.0);
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Equal("2 x 16 GB DDR5 6000\n2 x 16 GB DDR5 5600\nTotal 64 GiB", TipOf(vm, "RamTipText"));
    }

    // S24 Brief B impl (RED): Core token " {rated:N}" renders as "(rated N)" in the RAM tooltip (English default).
    [Fact]
    public void RamTipText_RatedToken_RendersRatedSuffix_En()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");
        src.Set("ram.total.gb", 64.0);
        var (vm, tick) = Create(src);
        tick.Fire();

        var tip = TipOf(vm, "RamTipText");
        Assert.NotNull(tip);
        Assert.Equal("4× G.SKILL 16 GB DDR5 3600 (rated 6000)", tip!.Split('\n')[0]);
    }

    // S24 Brief B impl (RED): without the token the first tooltip line is unchanged.
    [Fact]
    public void RamTipText_WithoutRatedToken_FirstLineUnchanged_En()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600");
        src.Set("ram.total.gb", 64.0);
        var (vm, tick) = Create(src);
        tick.Fire();

        var tip = TipOf(vm, "RamTipText");
        Assert.NotNull(tip);
        Assert.Equal("4× G.SKILL 16 GB DDR5 3600", tip!.Split('\n')[0]);
        Assert.DoesNotContain("rated", tip);
    }

    [Fact]
    public void TipTexts_AreNull_WhenKeysAbsent()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("ram.total.gb", 64.0);
        var (vm, tick) = Create(src);
        tick.Fire();

        Assert.Null(TipOf(vm, "CpuTipText"));
        Assert.Null(TipOf(vm, "GpuTipText"));
        Assert.Null(TipOf(vm, "RamTipText"));
    }

    [Fact]
    public void TipTexts_UpdateLive_OnKeyChangeAndTick()
    {
        using var _ = new CultureScope();
        var src = new FakeInfoSource();
        src.Set("cpu.model.full", "First CPU");
        var (vm, tick) = Create(src);
        tick.Fire();
        Assert.Equal("First CPU", TipOf(vm, "CpuTipText"));

        src.Set("cpu.model.full", "Second CPU");
        tick.Fire();

        Assert.Equal("Second CPU", TipOf(vm, "CpuTipText"));
    }

    // Reads a tip via reflection so a missing property fails the assert (no compile break of the project).
    private static string? TipOf(InfoViewModel vm, string name)
    {
        System.Reflection.PropertyInfo? p = typeof(InfoViewModel).GetProperty(name);
        Assert.True(p is not null, "InfoViewModel." + name + " is missing");
        return (string?)p!.GetValue(vm);
    }

    // S24 Brief B (RED): production EngineInfoSource must poll the three tooltip keys (else never delivered).
    [Fact]
    public void EngineInfoSource_KeyList_DemandsTooltipKeys()
    {
        System.Reflection.FieldInfo? keys = typeof(EngineInfoSource).GetField(
            "Keys", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.True(keys is not null, "EngineInfoSource.Keys field not found");
        var list = (string[])keys!.GetValue(null)!;

        Assert.Contains("cpu.model.full", list);
        Assert.Contains("gpu.model.full", list);
        Assert.Contains("ram.modules", list);
    }

    private static string FindAppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var app = Path.Combine(dir.FullName, "src", "OpenTurzx.App");
            if (Directory.Exists(app) && File.Exists(Path.Combine(app, "Views", "InfoView.xaml"))) return app;
        }
        throw new FileNotFoundException("src/OpenTurzx.App not found above the test output folder.");
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }

    private sealed class FakeInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        public int? TempDisk { get; set; } = 1;
        int? IInfoTelemetrySource.TemperatureDiskNumber => TempDisk;
        public Dictionary<string, IReadOnlyList<object?>> Histories { get; } = new();
        public List<(string Key, string Sub, int N)> HistoryCalls { get; } = new();

        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n)
        {
            HistoryCalls.Add((key, sub, n));
            return Histories.TryGetValue(key, out var h) ? h : Array.Empty<object?>();
        }
    }
}
