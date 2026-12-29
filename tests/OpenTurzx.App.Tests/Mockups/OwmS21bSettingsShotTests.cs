// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S21b mock-up: Settings page checkbox block in two columns, normal window 1140x800, light theme.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS21bSettingsShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";

    [Fact]
    public void Render_S21b_Settings_Light_Cs_1140x800() => Shoot("s21b-settings-cs-v1.png", "cs");

    [Fact]
    public void Render_S21b_Settings_Light_De_1140x800() => Shoot("s21b-settings-de-v1.png", "de");

    [Fact]
    public void Render_S21h_Settings_Light_Cs_1140x800() => Shoot("s21h-settings-cs-v1.png", "cs");

    [Fact]
    public void Render_S21h_Settings_Light_De_1140x800() => Shoot("s21h-settings-de-v1.png", "de");

    [Fact]
    public void Render_S21h_Settings_Light_Cs_1140x800_V2() => Shoot("s21h-settings-cs-v2.png", "cs");

    [Fact]
    public void Render_S21h_Settings_Light_De_1140x800_V2() => Shoot("s21h-settings-de-v2.png", "de");

    [Fact]
    public void Render_S21e_Settings_Light_Cs_1140x800() => Shoot("s21e-settings-cs-v1.png", "cs");

    [Fact]
    public void Render_S21e_Settings_Light_De_1140x800() => Shoot("s21e-settings-de-v1.png", "de");

    [Fact]
    public void Render_S21d_Settings_Light_Cs_1140x800() => Shoot("s21d-settings-cs-v3.png", "cs");

    [Fact]
    public void Render_S21d_Settings_Light_De_1140x800() => Shoot("s21d-settings-de-v3.png", "de");

    [Fact]
    public void Render_S21d_Settings_Light_En_1140x800() => Shoot("s21d-settings-en-v2.png", "en");

    [Theory]
    [InlineData("T1118-cs-light-closed.png", "cs", ThemeMode.Light, "closed")]
    [InlineData("T1118-cs-light-popup.png", "cs", ThemeMode.Light, "popup")]
    [InlineData("T1118-cs-light-list.png", "cs", ThemeMode.Light, "list")]
    [InlineData("T1118-cs-dark-closed.png", "cs", ThemeMode.Dark, "closed")]
    [InlineData("T1118-cs-dark-popup.png", "cs", ThemeMode.Dark, "popup")]
    [InlineData("T1118-de-light-popup.png", "de", ThemeMode.Light, "popup")]
    [InlineData("T1118-ja-light-popup.png", "ja", ThemeMode.Light, "popup")]
    public void Render_T1118_NetUnitInfo(string file, string lang, ThemeMode theme, string state)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, file);

        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(theme, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });
        ui.Invoke(() =>
        {
            var root = (FrameworkElement)window.Content;
            if (state == "popup")
            {
                var btn = FindById(window, "Set.Net.Unit.Info") as System.Windows.Controls.Button;
                Assert.NotNull(btn);
                ((System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(btn!)
                    .GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)!).Invoke();
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }
            else if (state == "list")
            {
                var combo = FindById(window, "Set.Net.Unit") as System.Windows.Controls.ComboBox;
                Assert.NotNull(combo);
                combo!.IsDropDownOpen = true;
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }

            int wPx = (int)Math.Ceiling(root.ActualWidth);
            int hPx = (int)Math.Ceiling(root.ActualHeight);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                if (state == "popup")
                {
                    var popup = FindById(window, "Set.Net.Unit.Popup") as System.Windows.Controls.Primitives.Popup;
                    var btn = FindById(window, "Set.Net.Unit.Info") as FrameworkElement;
                    if (popup is { IsOpen: true, Child: FrameworkElement child } && btn is not null)
                    {
                        child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        child.Arrange(new Rect(child.DesiredSize));
                        var pos = btn.TransformToAncestor(root).Transform(new Point(popup.HorizontalOffset, popup.VerticalOffset));
                        dc.DrawRectangle(new VisualBrush(child), null, new Rect(pos.X, pos.Y, child.ActualWidth, child.ActualHeight));
                    }
                }
                else if (state == "list")
                {
                    var combo = FindById(window, "Set.Net.Unit") as System.Windows.Controls.ComboBox;
                    if (combo is { IsDropDownOpen: true } && combo.Template?.FindName("DropDownBorder", combo) is FrameworkElement drop)
                    {
                        var pos = combo.TransformToAncestor(root).Transform(new Point(0, combo.ActualHeight));
                        dc.DrawRectangle(new VisualBrush(drop), null, new Rect(pos.X, pos.Y, drop.ActualWidth, drop.ActualHeight));
                    }
                }
            }
            var rtb = new RenderTargetBitmap(wPx, hPx, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });
    }

    [Theory]
    [InlineData("T962-cs-light.png", "cs", ThemeMode.Light)]
    [InlineData("T962-cs-dark.png", "cs", ThemeMode.Dark)]
    [InlineData("T962-ja-light.png", "ja", ThemeMode.Light)]
    [InlineData("T962-ja-dark.png", "ja", ThemeMode.Dark)]
    public void Render_T962_Settings(string file, string lang, ThemeMode theme) =>
        Render_T1118_NetUnitInfo(file, lang, theme, "closed");

    private static DependencyObject? FindById(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return root;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var found = FindById(VisualTreeHelper.GetChild(root, i), id);
            if (found is not null) return found;
        }
        return null;
    }

    private static void Shoot(string file, string lang)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, file);

        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });
        ui.Invoke(() =>
        {
            var root = (FrameworkElement)window.Content;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });
    }
}
