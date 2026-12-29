// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// T078 RED (manifest T067b): Settings editor-shortcut button left of Clear cache, 1140x800, dark + light.
[Collection("Views")]
public class T078SettingsEditorShortcutButtonTests
{
    private sealed class CountingShell : IShellActions
    {
        public int Created;
        public void ImportOld() { }
        public void OpenSettingsFolder() { }
        public void RetryFpsHelper() { }
        public void CheckUpdateNow() { }
        public void OpenLogFolder() { }
        public void OpenWeather() { }
        public void OpenProjectPage() { }
        public void CreateEditorShortcut() => Created++;
    }

    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return Path.Combine(d!.FullName, "lang");
    }

    private static void Run(ThemeMode mode, string lang, Action<Window, CountingShell, OpenTurzx.Core.Localization.LocalizationService, UiSession> body)
    {
        using var ui = new UiSession();
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = LangDir(), Setting = lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var shell = new CountingShell();
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, shell, null, null);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return 0; });
        body(window, shell, loc, ui);
    }

    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { ThemeMode.Dark, "en" }, new object[] { ThemeMode.Light, "en" },
        new object[] { ThemeMode.Dark, "cs" }, new object[] { ThemeMode.Light, "cs" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void EditorShortcutButton_LayoutStyleLabel(ThemeMode mode, string lang)
    {
        Run(mode, lang, (window, _, loc, ui) => ui.Invoke(() =>
        {
            var btn = Find(window, "Set.EditorShortcut") as Button;
            Assert.True(btn != null, "button with AutomationId Set.EditorShortcut missing on Settings page");
            var clear = (Button)Find(window, "Set.ClearCache")!;
            var log = (Button)Find(window, "Set.DownloadLog")!;
            Assert.Equal(loc.Get("set.editorshortcut.label"), btn!.Content?.ToString());
            Rect b = Box(btn, window), c = Box(clear, window), l = Box(log, window);
            Assert.True(Math.Abs((c.Left - 9) - b.Right) <= 1, $"right edge {b.Right} must be ClearCache.Left-9 = {c.Left - 9}");
            Assert.True(Math.Abs(b.Top - l.Top) <= 0.5 && Math.Abs(b.Height - l.Height) <= 0.5, $"Top/Height {b.Top}/{b.Height} vs log {l.Top}/{l.Height}");
            var div = Walk(window).OfType<Rectangle>().FirstOrDefault(r => r.Width == 3 && r.Height == 700);
            Assert.True(div != null, "column divider (3x700 rectangle) not found");
            Assert.True(b.Left > Box(div!, window).Right, $"button left {b.Left} must be right of divider {Box(div!, window).Right}");
            Assert.Equal(log.FontSize, btn.FontSize);
            Assert.Equal(((SolidColorBrush)log.Background).Color, ((SolidColorBrush)btn.Background).Color);
            Assert.Equal(((SolidColorBrush)log.Foreground).Color, ((SolidColorBrush)btn.Foreground).Color);
            var tb = Walk(btn).OfType<TextBlock>().FirstOrDefault();
            Assert.True(tb != null, "no text visual in button");
            tb!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(tb.DesiredSize.Width <= btn.ActualWidth, $"label clipped ({lang}): text {tb.DesiredSize.Width} > button {btn.ActualWidth}");
            return 0;
        }));
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void EditorShortcutButton_Invoke_CallsShellOnce(ThemeMode mode)
    {
        Run(mode, "en", (window, shell, _, ui) =>
        {
            UiNavigation.InvokeControl(ui, window, "Set.EditorShortcut");
            Assert.Equal(1, shell.Created);
        });
    }

    private static FrameworkElement? Find(Window w, string id) => Walk(w).OfType<FrameworkElement>()
        .FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static Rect Box(FrameworkElement e, Window w) =>
        new(e.TransformToAncestor(w).Transform(new Point(0, 0)), new Size(e.ActualWidth, e.ActualHeight));

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(root, i))) yield return c;
    }
}
