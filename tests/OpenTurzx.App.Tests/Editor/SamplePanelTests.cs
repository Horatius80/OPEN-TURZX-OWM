// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OpenTurzx.App;
using OpenTurzx.App.Editor;
using OpenTurzx.Core.Localization;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 P8 RED: sample-data panel (spec S15-editor-themestudio.md sec 1 "Sample-data panel", P8 line 77;
// S15-gap-analysis.md line 67). Original constants come from the owner-attested B1 file
// MainViewModel.Sample.cs (rows, ranges, units, decimals, defaults). Values are read through UIA
// (UIElementAutomationPeer.CreatePeerForElement(...).GetName()/controls) and through the sample source
// the window renders from (TelemetrySampleSource, EditorWindow._telemetry). No SendInput, mouse_event,
// SetCursorPos, keyboard state or screen capture. Proposed ids: Edt.Sample.Panel, Edt.Sample.Slider.<KEY>,
// Edt.Sample.Value.<KEY>, Edt.Sample.Text.<KEY>, Edt.Sample.ResetAll, Edt.Sample.Clock, Edt.Sample.Us12h,
// Edt.Sample.TimeMode, Edt.Sample.ClockPreview.
[Collection("Views")]
public class SamplePanelTests
{
    private const string ToggleId = "Edt.Tb.Data.SamplePanel"; // T52: panel button split from the data toggle
    private const string PanelId = "Edt.Sample.Panel";
    private const string SettingsId = "Edt.Settings";
    private const string SettingsGearId = "Edt.Status.Settings";
    private const string ResetId = "Edt.Sample.ResetAll";
    private const string ClockId = "Edt.Sample.Clock";
    private const string Us12hId = "Edt.Sample.Us12h";
    private const string TimeModeId = "Edt.Sample.TimeMode";
    private const string ClockPreviewId = "Edt.Sample.ClockPreview";
    private const string SliderPrefix = "Edt.Sample.Slider.";
    private const string DegC = "°C";
    private const string DegF = "°F";

    // Original numeric rows (B1 MainViewModel.Sample.cs, picker order): key, min, max, default display text
    // (default value + decimals + unit). 34 numeric keys; text rows (CPUMODEL, GPUMODEL, RAMMODEL, Weather) are separate.
    public static IEnumerable<object[]> NumericRows()
    {
        yield return Row("CPUTEMP", 0, 110, "55 " + DegC);
        yield return Row("CPUCLOCK", 0, 6000, "4200 MHz");
        yield return Row("CPUCLOCK_G", 0, 6, "4.2 GHz");
        yield return Row("CPULOAD", 0, 100, "37 %");
        yield return Row("CPUPWR", 0, 500, "65 W");
        yield return Row("CPUFAN", 0, 5000, "1450 rpm");
        yield return Row("CPUVOLTAGE", 0, 2, "1.20 V");
        yield return Row("WATERPUMP", 0, 8000, "2500 rpm");
        yield return Row("CASEFAN1", 0, 8000, "900 rpm");
        yield return Row("CASEFAN2", 0, 8000, "850 rpm");
        yield return Row("GPUTEMP", 0, 110, "61 " + DegC);
        yield return Row("GPUCLOCK", 0, 3000, "1800 MHz");
        yield return Row("GPUCLOCK_G", 0, 3, "1.8 GHz");
        yield return Row("GPULOAD", 0, 100, "42 %");
        yield return Row("GPUPWR", 0, 500, "120 W");
        yield return Row("GPUFAN", 0, 8000, "1200 rpm");
        yield return Row("GPUVOLTAGE", 0, 2, "0.90 V");
        yield return Row("GPURAM", 0, 24576, "2867 MiB");
        yield return Row("GPURAMLOAD", 0, 100, "35 %");
        yield return Row("GPURAMTOTAL", 0, 24576, "8192 MiB");
        yield return Row("FPS", 0, 240, "60 fps");
        yield return Row("RAMLOAD", 0, 100, "48 %");
        yield return Row("RAM", 0, 65536, "15729 MiB");
        yield return Row("RAMVALID", 0, 65536, "17039 MiB");
        yield return Row("RAMTOTAL", 0, 65536, "32768 MiB");
        yield return Row("RAM_GB", 0, 64, "15.4 GiB");
        yield return Row("RAMVALID_GB", 0, 64, "16.6 GiB");
        yield return Row("RAMTOTAL_GB", 0, 64, "32.0 GiB");
        yield return Row("DRVLOAD", 0, 100, "23 %");
        yield return Row("HDDTEMP", 0, 110, "38 " + DegC);
        yield return Row("HDDUSED", 0, 100, "56 %");
        yield return Row("UPSPEED", 0, 1000, "512 KiB/s");
        yield return Row("DOWNDSPEED", 0, 1000, "850 KiB/s");
        yield return Row("Volume", 0, 100, "50 %");
    }

    private static object[] Row(string key, double min, double max, string text) => new object[] { key, min, max, text };

    // ---- panel open / layout --------------------------------------------------------------------

    [Fact]
    public void Toggle_OpensFloatingPanel_300pxTopRight()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);

        Click(ui, window, ToggleId);

        var panel = ui.Invoke(() => Find(window, PanelId));
        Assert.NotNull(panel);
        Assert.Equal(300d, ui.Invoke(() => panel!.Width));
        Assert.Equal(HorizontalAlignment.Right, ui.Invoke(() => panel!.HorizontalAlignment));
        Assert.Equal(VerticalAlignment.Top, ui.Invoke(() => panel!.VerticalAlignment));
        Assert.Equal(Visibility.Visible, ui.Invoke(() => panel!.Visibility));
        Assert.True(ui.Invoke(() => IsInside(panel!, window)));
    }

    // ---- slider rows ----------------------------------------------------------------------------

    [Fact]
    public void SliderRows_OneSliderPerNumericKey()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);

        int count = ui.Invoke(() => CollectElements(window)
            .Count(e => e is Slider && (AutomationProperties.GetAutomationId(e) ?? "").StartsWith(SliderPrefix, StringComparison.Ordinal)));

        Assert.Equal(47, count);
    }

    [Theory]
    [InlineData(OpenTurzx.Core.Telemetry.NetUnitMode.Bytes, "512 KiB/s", "850 KiB/s", "100 KiB/s")]
    [InlineData(OpenTurzx.Core.Telemetry.NetUnitMode.Bits, "4.2 Mb/s", "7.0 Mb/s", "819 Kb/s")]
    [InlineData(OpenTurzx.Core.Telemetry.NetUnitMode.Bits1024, "4.0 Mib/s", "6.6 Mib/s", "800 Kib/s")]
    [InlineData(OpenTurzx.Core.Telemetry.NetUnitMode.Bytes1000, "524 KB/s", "870 KB/s", "102 KB/s")]
    public void NetRows_FollowTheNetworkUnit(OpenTurzx.Core.Telemetry.NetUnitMode mode, string up, string down, string at100)
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        var source = Source(ui, window);
        Do(ui, () => ((OpenTurzx.App.Editor.Views.SamplePanel)window.FindName("SamplePanelHost")).Attach(source, () => false, () => mode));

        Assert.Equal(up, ReadText(ui, window, ValueId("UPSPEED")));
        Assert.Equal(down, ReadText(ui, window, ValueId("DOWNDSPEED")));

        var slider = SliderOf(ui, window, "UPSPEED");
        Do(ui, () => slider.Value = 100);
        Assert.Equal(at100, ReadText(ui, window, ValueId("UPSPEED")));
        Assert.Equal(100d, ui.Invoke(() => slider.Value));
    }

    [Fact]
    public void NetRows_TakeTheUnitFromTheEditorWindow_AndFollowItAfterReactivation()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var mode = OpenTurzx.Core.Telemetry.NetUnitMode.Bits;
        Do(ui, () => window.NetUnitSource = () => mode);
        Click(ui, window, ToggleId);
        Assert.Equal("4.2 Mb/s", ReadText(ui, window, ValueId("UPSPEED")));

        mode = OpenTurzx.Core.Telemetry.NetUnitMode.Bytes1000;
        // Raises the Activated event only; the window is not really activated.
        var activated = typeof(Window).GetMethod("OnActivated", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Do(ui, () => activated.Invoke(window, new object[] { EventArgs.Empty }));
        Assert.Equal("524 KB/s", ReadText(ui, window, ValueId("UPSPEED")));
    }

    [Theory]
    [MemberData(nameof(NumericRows))]
    public void NumericRow_ShowsRangeUnitDecimalsAndDefault(string key, double min, double max, string defaultText)
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);

        var slider = SliderOf(ui, window, key);
        Assert.Equal(min, ui.Invoke(() => slider.Minimum));
        Assert.Equal(max, ui.Invoke(() => slider.Maximum));
        Assert.Equal(defaultText, ReadText(ui, window, ValueId(key)));
    }

    [Fact]
    public void TextRows_CpuGpuRamModelAndWeather()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);

        Assert.Equal("I9 10900K", TextOf(ui, window, TextId("CPUMODEL")));
        Assert.Equal("RTX3080TI", TextOf(ui, window, TextId("GPUMODEL")));
        Assert.Equal("DDR4 3600", TextOf(ui, window, TextId("RAMMODEL")));
        // Weather default is localized (UI language); exact string pending the lang key.
        Assert.False(string.IsNullOrWhiteSpace(TextOf(ui, window, TextId("Weather"))));
    }

    // ---- T431: model boxes show the source text and stay non-overriding until edited ------------

    private static string? ModelSource(UiSession ui, EditorWindow window, string id) =>
        ui.Invoke(() => Source(ui, window).GetText(id));

    private static void SetModelBox(UiSession ui, EditorWindow window, string key, string text)
    {
        var tb = ui.Invoke(() => Find(window, TextId(key)) as TextBox);
        Assert.NotNull(tb);
        Do(ui, () => tb!.Text = text);
    }

    [Fact]
    public void Models_Untouched_BoxShowsSourceText()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        foreach (var (key, id) in new[] { ("CPUMODEL", "cpu.model"), ("GPUMODEL", "gpu.model"), ("RAMMODEL", "ram.model") })
        {
            Assert.Equal(ModelSource(ui, window, id), TextOf(ui, window, TextId(key)));
            Click(ui, window, ToggleId);
            Click(ui, window, ToggleId);
            Assert.Equal(ModelSource(ui, window, id), TextOf(ui, window, TextId(key)));
        }
        Assert.Equal("I9 10900K", TextOf(ui, window, TextId("CPUMODEL")));
    }

    [Fact]
    public void Models_ExplicitEdit_Overrides_ResetRestoresSourceText()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);

        SetModelBox(ui, window, "CPUMODEL", "X");
        Assert.Equal("X", ModelSource(ui, window, "cpu.model"));

        Click(ui, window, ResetId);
        Assert.Equal("I9 10900K", ModelSource(ui, window, "cpu.model"));
        Assert.Equal("I9 10900K", TextOf(ui, window, TextId("CPUMODEL")));
    }

    [Fact]
    public void Models_RetypeDefault_NotOverride()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);

        SetModelBox(ui, window, "GPUMODEL", "X");
        SetModelBox(ui, window, "GPUMODEL", "RTX3080TI");
        Assert.Equal("RTX3080TI", ModelSource(ui, window, "gpu.model"));
        SetModelBox(ui, window, "RAMMODEL", "DDR4 3600");
        Assert.Equal("DDR4 3600", ModelSource(ui, window, "ram.model"));
    }

    // ---- T429: weather text override must not hide the fixed source sample ------------------------

    private static string? WeatherSource(UiSession ui, EditorWindow window) =>
        ui.Invoke(() => Source(ui, window).GetText("weather.text"));

    private static void SetWeatherBox(UiSession ui, EditorWindow window, string text)
    {
        var tb = ui.Invoke(() => Find(window, TextId("Weather")) as TextBox);
        Assert.NotNull(tb);
        Do(ui, () => tb!.Text = text);
    }

    [Fact]
    public void Weather_Untouched_LeavesFixedSourceText()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        Assert.Contains("Sunny", WeatherSource(ui, window));

        Click(ui, window, ToggleId);
        Click(ui, window, ToggleId);
        Assert.Contains("Sunny", WeatherSource(ui, window));
    }

    [Fact]
    public void Weather_ExplicitEdit_Overrides_ThenResetRestoresSunny()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        string def = TextOf(ui, window, TextId("Weather"));

        SetWeatherBox(ui, window, "Rainy 5C");
        Assert.Equal("Rainy 5C", WeatherSource(ui, window));

        Click(ui, window, ToggleId);
        Click(ui, window, ToggleId);
        Assert.Equal("Rainy 5C", WeatherSource(ui, window));

        Click(ui, window, ResetId);
        Assert.Contains("Sunny", WeatherSource(ui, window));
        Assert.Equal(def, TextOf(ui, window, TextId("Weather")));
    }

    [Fact]
    public void Weather_Untouched_BoxTextEqualsSourceText()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);

        Assert.Equal(WeatherSource(ui, window), TextOf(ui, window, TextId("Weather")));
    }

    [Fact]
    public void ImperialUnits_WeatherBoxShowsFahrenheitVariantOfSource()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var store = new InMemoryAppSettingsStore();
        store.Write("display.units", "imperial");
        Assert.True(ui.Invoke(() => TrySetSeam(window, "SettingsStore", store)), "seam missing: EditorWindow.SettingsStore (IAppSettingsStore)");
        Click(ui, window, ToggleId);

        string src = WeatherSource(ui, window)!;
        string box = TextOf(ui, window, TextId("Weather"));
        Assert.NotNull(src);
        Assert.EndsWith(DegF, src);
        Assert.Equal(src, box);
    }

    [Fact]
    public void Weather_EmptyOrDefaultText_ClearsOverride()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        string def = TextOf(ui, window, TextId("Weather"));

        SetWeatherBox(ui, window, "Rainy 5C");
        SetWeatherBox(ui, window, "");
        Assert.Contains("Sunny", WeatherSource(ui, window));

        SetWeatherBox(ui, window, "Rainy 5C");
        SetWeatherBox(ui, window, def);
        Assert.Contains("Sunny", WeatherSource(ui, window));
    }

    // ---- override, reset, clock, units ----------------------------------------------------------

    [Fact]
    public void MovingSlider_OverridesKeyInSampleSource_AndPreviewShowsValue()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        var slider = SliderOf(ui, window, "CPUTEMP");

        Do(ui, () => slider.Value = 70);

        var source = Source(ui, window);
        var v = ui.Invoke(() => source.GetValue("CPUTEMP"));
        Assert.NotNull(v);
        Assert.Equal(70.0, v!.Value);
        Assert.Equal("70 " + DegC, ReadText(ui, window, ValueId("CPUTEMP")));
    }

    [Fact]
    public void ResetAll_RestoresDefaults()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        var cpu = SliderOf(ui, window, "CPUTEMP");
        Do(ui, () => cpu.Value = 70);
        Assert.Equal(1, ui.Invoke(() => Source(ui, window).OverrideCount));

        Click(ui, window, ResetId);

        Assert.Equal(55d, ui.Invoke(() => cpu.Value));
        Assert.Equal("55 " + DegC, ReadText(ui, window, ValueId("CPUTEMP")));
        Assert.Equal(0, ui.Invoke(() => Source(ui, window).OverrideCount));
    }

    [Fact]
    public void ClockBox_SetsSourceTime()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        var clock = ui.Invoke(() => Find(window, ClockId) as TextBox);
        Assert.NotNull(clock);

        Do(ui, () => clock!.Text = "2026-11-16 15:04:05");

        Assert.Equal(new DateTime(2026, 11, 16, 15, 4, 5), ui.Invoke(() => Source(ui, window).T.DateTime));
    }

    [Fact]
    public void Us12hSwitch_DrivesTimeModeAndAmPm()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        Click(ui, window, ToggleId);
        Assert.Equal("EU 24 h", ReadText(ui, window, TimeModeId));
        Assert.Contains("12:00", ReadText(ui, window, ClockPreviewId) ?? string.Empty);
        var us = ui.Invoke(() => Find(window, Us12hId) as ToggleButton);
        Assert.NotNull(us);

        Do(ui, () => us!.IsChecked = true);

        Assert.Equal("US 12 h AM/PM", ReadText(ui, window, TimeModeId));
        Assert.Contains("PM", ReadText(ui, window, ClockPreviewId) ?? string.Empty);
    }

    [Fact]
    public void ImperialUnits_ShowTemperatureSliderInFahrenheitOnly()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui, 1920, 480);
        var store = new InMemoryAppSettingsStore();
        store.Write("display.units", "imperial");
        Assert.True(ui.Invoke(() => TrySetSeam(window, "SettingsStore", store)), "seam missing: EditorWindow.SettingsStore (IAppSettingsStore)");
        Click(ui, window, ToggleId);

        Assert.Equal("131 " + DegF, ReadText(ui, window, ValueId("CPUTEMP")));
        Assert.Equal("141 " + DegF, ReadText(ui, window, ValueId("GPUTEMP")));
        Assert.Equal("37 %", ReadText(ui, window, ValueId("CPULOAD")));
        Assert.Equal(55d, ui.Invoke(() => SliderOf(ui, window, "CPUTEMP").Value));
    }

    // ---- helpers (same conventions as StatusBarTests) -------------------------------------------

    private static string ValueId(string key) => "Edt.Sample.Value." + key;
    private static string TextId(string key) => "Edt.Sample.Text." + key;

    private static Slider SliderOf(UiSession ui, EditorWindow window, string key)
    {
        var s = ui.Invoke(() => Find(window, SliderPrefix + key) as Slider);
        Assert.NotNull(s);
        return s!;
    }

    private static string TextOf(UiSession ui, EditorWindow window, string id)
    {
        var tb = ui.Invoke(() => Find(window, id) as TextBox);
        Assert.NotNull(tb);
        return ui.Invoke(() => tb!.Text);
    }

    // Sample source the window renders from (private field; the panel must write overrides into it).
    private static TelemetrySampleSource Source(UiSession ui, EditorWindow window)
    {
        var field = typeof(EditorWindow).GetField("_telemetry", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        return ui.Invoke(() => (TelemetrySampleSource)field!.GetValue(window)!);
    }

    // Settings seam: EditorWindow.SettingsStore (IAppSettingsStore, S15 6.8). Units come from global display.units.
    private static bool TrySetSeam(EditorWindow window, string name, object value)
    {
        var p = typeof(EditorWindow).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (p is null || !p.CanWrite) return false;
        p.SetValue(window, value);
        return true;
    }

    private sealed class InMemoryAppSettingsStore : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        public string? Read(string key) => _values.TryGetValue(key, out var v) ? v : null;
        public int WriteCount { get; private set; }
        public void Write(string key, string value) { _values[key] = value; WriteCount++; }
    }

    private static void Click(UiSession ui, EditorWindow window, string id)
    {
        var b = ui.Invoke(() => Find(window, id) as ButtonBase);
        Assert.NotNull(b);
        Do(ui, () => b!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
    }

    private static void Do(UiSession ui, Action work) => ui.Invoke(() => { work(); return true; });

    private static bool IsInside(DependencyObject child, DependencyObject ancestor)
    {
        for (DependencyObject? d = child; d is not null; d = LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, ancestor)) return true;
        return false;
    }

    private static string? ReadText(UiSession ui, EditorWindow window, string id) =>
        ui.Invoke(() =>
        {
            var el = Find(window, id);
            if (el is null) return null;
            return UIElementAutomationPeer.CreatePeerForElement(el)?.GetName();
        });

    private static FrameworkElement? Find(EditorWindow window, string id) =>
        CollectElements(window).FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static IEnumerable<FrameworkElement> CollectElements(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is FrameworkElement fe) yield return fe;
            foreach (var nested in CollectElements(child)) yield return nested;
        }
    }

    private static (EditorWindow Window, EditorDocument Document) OpenStudioWindow(UiSession ui, int width, int height)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(width, height), () => NewDocument(width, height), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        return (window, document!);
    }

    private static EditorDocument NewDocument(int width, int height) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }
}
