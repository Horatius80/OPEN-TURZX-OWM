// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T084 RED: refresh-every sink adapter + Wx.Refresh.Every combo (dark + light, off-screen).

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using CoreWeather = OpenTurzx.Core.Weather;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using ThemeManager = OpenTurzx.App.Shell.ThemeManager;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public class T084WeatherRefreshEveryTests
{
    private const string WindowTypeName = "OpenTurzx.App.Views.WeatherWindow";

    private sealed class FakeSink : IWeatherSettingsSink
    {
        public int RefreshMinutes { get; set; } = 30;
        public List<int> Saved { get; } = new();
        public void SaveKey(string apiKey) { }
        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) { }
        public void SaveRefreshMinutes(int minutes) => Saved.Add(minutes);
    }

    private sealed class XorProtector : CoreWeather.ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] cipher) => cipher.Select(b => (byte)(b ^ 0x5A)).ToArray();
    }

    private static (Window W, UiSession Ui) Open(ThemeMode mode, FakeSink sink)
    {
        var ui = new UiSession();
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, WindowTypeName + " must exist.");
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService(), sink);
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        var w = ui.ShowOffscreen(() => (Window)Activator.CreateInstance(type!, vm, loc)!);
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        return (w, ui);
    }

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

    private static double Top(Window w, FrameworkElement e) =>
        e.TransformToAncestor(w).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight)).Top;

    public static TheoryData<ThemeMode> Modes => new() { ThemeMode.Dark, ThemeMode.Light };

    [Fact]
    public void SinkAdapter_RefreshMinutes_ReturnsStored_AndSavePersists60()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ot-t084", Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new CoreWeather.WeatherStorage(dir, new XorProtector());
            storage.SaveSettings(storage.LoadSettings() with { RefreshMinutes = 120 });
            IWeatherSettingsSink sink = new WeatherStorageSettingsSink(storage, null);
            Assert.Equal(120, sink.RefreshMinutes);
            sink.SaveRefreshMinutes(60);
            Assert.Equal(60, new CoreWeather.WeatherStorage(dir, new XorProtector()).LoadSettings().RefreshMinutes);
            Assert.Equal(60, sink.RefreshMinutes);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Theory, MemberData(nameof(Modes))]
    public void Window_HasRefreshEveryCombo_InOldCardRowOrder(ThemeMode mode)
    {
        var (w, ui) = Open(mode, new FakeSink());
        using (ui)
        {
            var r = ui.Invoke(() =>
            {
                var combo = ById(w, "Wx.Refresh.Every") as ComboBox;
                var test = ById(w, "Wx.Key.Test");
                var refresh = ById(w, "Wx.Refresh");
                return (Combo: combo, Count: combo?.Items.Count ?? -1,
                    Style: combo?.Style == w.TryFindResource("S20.Combo"),
                    AfterTest: combo is not null && test is not null && Top(w, combo) > Top(w, test),
                    BeforeRefresh: combo is not null && refresh is not null && Top(w, combo) < Top(w, refresh));
            });
            Assert.NotNull(r.Combo);
            Assert.Equal(8, r.Count);
            Assert.True(r.Style, "combo must use S20.Combo");
            Assert.True(r.AfterTest, "below the key/Test rows");
            Assert.True(r.BeforeRefresh, "above refresh button");
        }
    }

    [Fact]
    public void SelectingSixty_InCombo_SavesToSink()
    {
        var sink = new FakeSink();
        var (w, ui) = Open(ThemeMode.Dark, sink);
        using (ui)
        {
            var found = ui.Invoke(() =>
            {
                if (ById(w, "Wx.Refresh.Every") is not ComboBox c || c.Items.Count != 8) return false;
                c.SelectedIndex = 3; // 10,15,30,60,...
                return true;
            });
            Assert.True(found, "Wx.Refresh.Every combo with 8 items must exist.");
            Assert.Equal(new[] { 60 }, sink.Saved.ToArray());
        }
    }
}
