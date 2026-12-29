// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// T066 (user request 2026-12-03). Window coordinates at 1140x800, dark + light.
[Collection("Views")]
public class T066SettingsBottomRowTests
{
    private const double WinW = 1140;
    private const double WinH = 800;

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T066_ClearCache_InRightColumnBottomRow_NextToDownloadLog(ThemeMode theme)
    {
        WithPage(theme, w =>
        {
            var cc = Box(w, "Set.ClearCache");
            var log = Box(w, "Set.DownloadLog");
            var save = Box(w, "Set.Save");
            Near(892, cc.Left, "ClearCache left");
            Near(719, cc.Top, "ClearCache top");
            Near(111, cc.Width, "ClearCache width");
            Near(29, cc.Height, "ClearCache height");
            Near(1012, log.Left, "DownloadLog left");
            Near(log.Top, cc.Top, "ClearCache top vs DownloadLog top");
            Near(log.Height, cc.Height, "ClearCache height vs DownloadLog height");
            Near(9, log.Left - cc.Right, "gap ClearCache->DownloadLog");
            Assert.True(cc.Left > save.Right, $"ClearCache left {cc.Left} not right of Save right {save.Right}");
            Assert.True(cc.Left >= 753 + 130, $"ClearCache left {cc.Left} intrudes into left of the right column");
        });
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T066_Save_Unchanged(ThemeMode theme)
    {
        WithPage(theme, w =>
        {
            var save = Box(w, "Set.Save");
            Near(504, save.Left, "Save left");
            Near(647, save.Top, "Save top");
        });
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T620_UpdateEnabled_Checkbox_AboveButtonRow_RightColumn(ThemeMode theme)
    {
        WithPage(theme, w =>
        {
            var checkbox = Box(w, "Set.Update.Enabled");
            var editorBtn = Box(w, "Set.EditorShortcut");
            var clearCacheBtn = Box(w, "Set.ClearCache");
            var downloadLogBtn = Box(w, "Set.DownloadLog");

            Assert.True(checkbox.Height > 0, $"Set.Update.Enabled checkbox has zero height");

            Assert.True(checkbox.Left >= 600, $"Set.Update.Enabled left {checkbox.Left} not in right column (expected >= 600)");

            var buttonRowTop = Math.Min(editorBtn.Top, Math.Min(clearCacheBtn.Top, downloadLogBtn.Top));
            Assert.True(checkbox.Bottom <= buttonRowTop,
                $"Set.Update.Enabled bottom {checkbox.Bottom} overlaps button row top {buttonRowTop}");

            Assert.True(checkbox.Right <= downloadLogBtn.Right + 10,
                $"Set.Update.Enabled right {checkbox.Right} extends beyond button row right {downloadLogBtn.Right}");
        });
    }

    private static void WithPage(ThemeMode theme, Action<Window> body)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = WinW, Height = WinH };
            ThemeManager.Apply(theme, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            return 0;
        });
        ui.Invoke(() => { body(window); return 0; });
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return c;
    }

    private static Rect Box(Window w, string id)
    {
        var e = Walk(w).OfType<FrameworkElement>().FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetAutomationId(x) == id);
        Assert.NotNull(e);
        var p = e!.TransformToAncestor(w).Transform(new Point(0, 0));
        return new Rect(p.X, p.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void Near(double expected, double actual, string what) =>
        Assert.True(Math.Abs(expected - actual) <= 1.0, $"{what}: expected {expected} +-1, actual {actual}");
}
