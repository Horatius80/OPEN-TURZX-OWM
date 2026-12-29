// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S24 rule 4 (OWM look step 6): Settings CPU/GPU boxes under Auto show the effective name composed by the App.
// Headless: UiSession.ShowOffscreen (off-screen, non-activating). UIA Toggle pattern only, fakes only, no input emulation.
[Collection("Views")]
public class S24SettingsAutoBoxesTests
{
    private const string CpuName = "Ryzen 9 9950X";
    private const string GpuName = "GeForce RTX 4080 SUPER";
    private const string RamName = "64G DDR5 3600";

    private sealed class RecordingShell : IShellActions
    {
        public void ImportOld() { }
        public void OpenSettingsFolder() { }
        public void RetryFpsHelper() { }
        public void CheckUpdateNow() { }
        public void OpenLogFolder() { }
        public void OpenWeather() { }
        public void OpenProjectPage() { }
    }

    private sealed record Rig(UiSession Ui, Window Win, SettingsViewModel Vm) : IDisposable
    {
        public void Dispose() => Ui.Dispose();
    }

    private static string? AutoName(string id) => id switch
    {
        "Set.Model.Cpu" => CpuName,
        "Set.Model.Gpu" => GpuName,
        "Set.Model.Ram" => RamName,
        _ => null,
    };

    private static Rig Open()
    {
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, new RecordingShell(), null, null, AutoName);
        var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            vm,
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            Loc()) { Width = 1140, Height = 800 });
        UiNavigation.InvokeControl(ui, win, "Nav.Settings");
        Flush(ui, win);
        return new Rig(ui, win, vm);
    }

    private static LocalizationService Loc()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
    }

    private static void Flush(UiSession ui, Window win) =>
        ui.Invoke(() => { win.UpdateLayout(); win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement fe && System.Windows.Automation.AutomationProperties.GetAutomationId(fe) == id) return fe;
            if (Find(c, id) is { } r) return r;
        }
        return null;
    }

    // Must run on the UI thread (called inside ui.Invoke).
    private static T Need<T>(Window w, string id) where T : FrameworkElement
    {
        var el = Find(w, id) as T;
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    private static void Toggle(Rig r, string id) =>
        r.Ui.Invoke(() =>
        {
            ((IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(Need<CheckBox>(r.Win, id)).GetPattern(PatternInterface.Toggle)).Toggle();
            return true;
        });

    public static TheoryData<string, string> ModelBoxes => new()
    {
        { "Set.Model.Cpu", CpuName },
        { "Set.Model.Gpu", GpuName },
        { "Set.Model.Ram", RamName },
    };

    [Theory]
    [MemberData(nameof(ModelBoxes))]
    public void Auto_OnLoad_BoxShowsEffectiveName_AndIsDisabled(string id, string expected)
    {
        using var r = Open();

        var (text, enabled, auto) = r.Ui.Invoke(() =>
        {
            var box = Need<TextBox>(r.Win, id);
            return (box.Text, box.IsEnabled, Need<CheckBox>(r.Win, id + ".Auto").IsChecked == true);
        });

        Assert.True(auto, $"{id}.Auto must be checked when no override is stored");
        Assert.False(enabled, $"{id} must be disabled while Auto is on");
        Assert.Equal(expected, text);
    }

    [Theory]
    [MemberData(nameof(ModelBoxes))]
    public void Auto_Uncheck_EnablesBox_KeepsEffectiveName_AndSetsOverride(string id, string expected)
    {
        using var r = Open();

        Toggle(r, id + ".Auto");
        Flush(r.Ui, r.Win);

        var (text, enabled) = r.Ui.Invoke(() =>
        {
            var box = Need<TextBox>(r.Win, id);
            return (box.Text, box.IsEnabled);
        });

        Assert.True(enabled, $"{id} must be enabled after Auto is unchecked");
        Assert.Equal(expected, text);
        Assert.False(r.Vm.IsModelAuto(id), $"{id}: unchecking Auto must store the override");
        Assert.Equal(expected, r.Vm.GetValue(id));
    }

    [Theory]
    [MemberData(nameof(ModelBoxes))]
    public void Auto_Recheck_DisablesBox_ShowsEffectiveName_AndClearsOverride(string id, string expected)
    {
        using var r = Open();

        Toggle(r, id + ".Auto");
        Flush(r.Ui, r.Win);
        Toggle(r, id + ".Auto");
        Flush(r.Ui, r.Win);

        var (text, enabled, auto) = r.Ui.Invoke(() =>
        {
            var box = Need<TextBox>(r.Win, id);
            return (box.Text, box.IsEnabled, Need<CheckBox>(r.Win, id + ".Auto").IsChecked == true);
        });

        Assert.True(auto, $"{id}.Auto must be checked again");
        Assert.False(enabled, $"{id} must be disabled again while Auto is on");
        Assert.Equal(expected, text);
        Assert.True(r.Vm.IsModelAuto(id), $"{id}: re-checking Auto must clear the override (IsModelAuto true)");
    }
}
