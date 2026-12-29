// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public class WeatherTextModeWindowTests
{
    private sealed class FakeSink : IWeatherSettingsSink
    {
        public string? SavedMode { get; private set; }
        public string TextMode => SavedMode ?? "localized";
        public bool HasKey => false;
        public int RefreshMinutes => 30;
        public string LoadKey() => string.Empty;
        public void SaveKey(string apiKey) { }
        public void SaveRefreshMinutes(int minutes) { }
        public void SaveTextMode(string mode) => SavedMode = mode;
        public void ClearKey() { }
        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) { }
    }

    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return Path.Combine(d!.FullName, "lang");
    }

    private static DependencyObject? ById(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id) return root;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            if (ById(System.Windows.Media.VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    [Fact]
    public void TextModeComboRemoved_SaveAlwaysPersistsLocalized()
    {
        var sink = new FakeSink();
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService(), sink);
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "cs" });
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new OpenTurzx.App.Views.WeatherWindow(vm, loc));

        Assert.Null(ui.Invoke(() => ById(w, "Wx.TextMode")));
        ui.Invoke(() =>
        {
            var save = (Button)ById(w, "Wx.Save")!;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            return 0;
        });
        Assert.Equal("localized", sink.SavedMode);
    }
}
