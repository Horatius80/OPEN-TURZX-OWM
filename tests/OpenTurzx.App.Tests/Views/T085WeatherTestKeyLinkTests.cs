// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T085 RED: weather Test-key command (typed else saved) + free-key link (openUrl seam).

using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using CoreWeather = OpenTurzx.Core.Weather;

namespace OpenTurzx.App.Tests.Views;

[Collection("Views")]
public class T085WeatherTestKeyLinkTests
{
    private const string WindowTypeName = "OpenTurzx.App.Views.WeatherWindow";

    private sealed class FakeSink : IWeatherSettingsSink
    {
        public string Saved { get; set; } = "";
        public bool HasKey => Saved.Length != 0;
        public string LoadKey() => Saved; // NEW API on IWeatherSettingsSink (default impl returns "")
        public void SaveKey(string apiKey) { Saved = apiKey; }
        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) { }
    }

    private sealed class FakeTester
    {
        public List<string> Keys { get; } = new();
        public CoreWeather.KeyTestResult Result { get; set; } = CoreWeather.KeyTestResult.Valid;
        public Task<CoreWeather.KeyTestResult> Test(string key, CancellationToken ct) { Keys.Add(key); return Task.FromResult(Result); }
    }

    private static WeatherViewModel NewVm(FakeSink sink, FakeTester t, List<string> urls) =>
        new(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService(), sink, t.Test, urls.Add);

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new FileNotFoundException("lang/en.json");
    }

    private static LocalizationService Loc() => new(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });

    private static FrameworkElement? ById(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return root as FrameworkElement;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static (Window W, UiSession Ui) Open(WeatherViewModel vm)
    {
        var ui = new UiSession();
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, WindowTypeName + " must exist.");
        var w = ui.ShowOffscreen(() => (Window)Activator.CreateInstance(type!, vm, Loc())!);
        return (w, ui);
    }

    private static void Click(UiSession ui, FrameworkElement e) =>
        ui.Invoke(() => { e.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return 0; });   // synchronous (peer Invoke is dispatched async)

    [Fact]
    public async Task TestKey_TypedKeyNonEmpty_TestsTypedKey()
    {
        var t = new FakeTester();
        var vm = NewVm(new FakeSink { Saved = "saved" }, t, new());
        await vm.TestKeyAsync("typed");
        Assert.Equal(new[] { "typed" }, t.Keys);
    }

    [Fact]
    public async Task TestKey_TypedEmpty_TestsSavedKey()
    {
        var t = new FakeTester();
        var vm = NewVm(new FakeSink { Saved = "saved" }, t, new());
        await vm.TestKeyAsync("");
        Assert.Equal(new[] { "saved" }, t.Keys);
    }

    [Theory]
    [InlineData(CoreWeather.KeyTestResult.Valid, "wx.key.test.ok")]
    [InlineData(CoreWeather.KeyTestResult.Invalid, "wx.key.test.invalid")]
    [InlineData(CoreWeather.KeyTestResult.CouldNotVerify, "wx.key.test.unverified")]
    public async Task TestKey_Result_SetsStatusTextToLocKey(CoreWeather.KeyTestResult r, string locKey)
    {
        var t = new FakeTester { Result = r };
        var vm = NewVm(new FakeSink { Saved = "saved" }, t, new());
        await vm.TestKeyAsync("k");
        Assert.Equal(locKey, vm.StatusText); // StatusText holds the loc key; the window shows loc.Get(StatusText)
    }

    [Fact]
    public void Window_ClickTest_RunsTesterAndShowsLocalizedStatus()
    {
        var t = new FakeTester { Result = CoreWeather.KeyTestResult.Invalid };
        var (w, ui) = Open(NewVm(new FakeSink(), t, new()));
        try
        {
            var kb = (PasswordBox)ui.Invoke(() => ById(w, "Wx.Key"))!;
            var btn = ui.Invoke(() => ById(w, "Wx.Key.Test"))!;
            ui.Invoke(() => { kb.Password = "typedkey"; return 0; });
            Click(ui, btn);
            var expected = Loc().Get("wx.key.test.invalid");
            Assert.True(SpinWait.SpinUntil(() => ui.Invoke(() => ((TextBlock)ById(w, "Wx.Status")!).Text) == expected, 5000));
            Assert.NotEqual("wx.key.test.invalid", expected);
            Assert.Equal(new[] { "typedkey" }, t.Keys);
        }
        finally { ui.Invoke(() => { w.Close(); return 0; }); }
    }

    [Fact]
    public void Window_KeyLink_ShowsLocText_AndOpensAppidUrlOnce()
    {
        var urls = new List<string>();
        var (w, ui) = Open(NewVm(new FakeSink(), new FakeTester(), urls));
        try
        {
            var link = ui.Invoke(() => ById(w, "Wx.KeyLink"));
            Assert.NotNull(link);
            Assert.Equal(Loc().Get("wx.key.link"), ui.Invoke(() => (link as ContentControl)?.Content as string ?? (link as TextBlock)?.Text));
            Click(ui, link!);
            Assert.Equal(new[] { "https://openweathermap.org/appid" }, urls);
        }
        finally { ui.Invoke(() => { w.Close(); return 0; }); }
    }
}
