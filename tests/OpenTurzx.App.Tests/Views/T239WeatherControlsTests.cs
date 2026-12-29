// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using ThemeManager = OpenTurzx.App.Shell.ThemeManager;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T239 RED (S35 approved values, UD 2026-12-13): control height 36, Save = palette primary, Clear/Refresh secondary (user decision 2026-12-25, was accent2).
[Collection("Views")]
public class T239WeatherControlsTests
{
    private const string WindowTypeName = "OpenTurzx.App.Views.WeatherWindow";

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new FileNotFoundException("lang/en.json");
    }

    private static FrameworkElement? ById(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return root as FrameworkElement;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static Color Col(Brush b) => b is SolidColorBrush sc ? sc.Color : throw new InvalidOperationException("not solid: " + b);

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Weather_Controls36_SavePrimary_SecondaryOff(ThemeMode mode)
    {
        var ui = new UiSession();
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, WindowTypeName + " must exist.");
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        var w = ui.ShowOffscreen(() => (Window)Activator.CreateInstance(type!, vm, loc)!);
        using (ui)
        {
            ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
            var heights = ui.Invoke(() => new[] { "Wx.Key", "Wx.Refresh.Every" }
                .Select(id => (id, h: ById(w, id)!.ActualHeight)).ToArray());
            foreach (var (id, h) in heights) Assert.True(h == 36, $"{id} height {h}");
            var (save, clear, refresh) = ui.Invoke(() => (
                Col(((Button)ById(w, "Wx.Save")!).Background),
                Col(((Button)ById(w, "Wx.Key.Clear")!).Background),
                Col(((Button)ById(w, "Wx.Refresh")!).Background)));
            // user decision 2026-12-25: main = S18.Br.BtnFill; Clear/Refresh = S18.Br.BtnOffFill with ink S18.Br.FF000000.
            var dark = mode == ThemeMode.Dark;
            Assert.Equal(dark ? Color.FromRgb(0x2A, 0x5F, 0xA8) : Color.FromRgb(0x17, 0x45, 0x80), save);
            var offFill = dark ? Color.FromRgb(0x2F, 0x4A, 0x68) : Color.FromRgb(0xD1, 0xDC, 0xE9);
            Assert.Equal(offFill, clear);
            Assert.Equal(offFill, refresh);
            var (clearInk, refreshInk) = ui.Invoke(() => (
                Col(((Button)ById(w, "Wx.Key.Clear")!).Foreground),
                Col(((Button)ById(w, "Wx.Refresh")!).Foreground)));
            var ink = dark ? Color.FromRgb(0xD6, 0xD6, 0xD6) : Color.FromRgb(0x00, 0x00, 0x00);
            Assert.Equal(ink, clearInk);
            Assert.Equal(ink, refreshInk);
        }
    }
}
