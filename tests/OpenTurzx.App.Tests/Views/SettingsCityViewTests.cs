// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T697: city picker controls of the Settings page. Headless: off-screen window, UIA patterns, fakes only.
[Collection("Views")]
public class SettingsCityViewTests
{
    private const string Key = "0123456789abcdef0123456789abcdef";

    private static readonly CityResult Praha = new("Praha CZ", 50.0875, 14.4213);
    private static readonly CityResult Brno = new("Brno CZ", 49.1951, 16.6068);
    private static readonly CityResult Ostrava = new("Ostrava CZ", 49.8209, 18.2625);

    private sealed class FakeCitySearch : ICitySearch
    {
        public List<string> Calls { get; } = new();

        public CitySearchOutcome Answer { get; set; } = new(CitySearchStatus.Found, new[] { Praha, Brno, Ostrava });

        public Task<CitySearchOutcome> SearchAsync(string text, string uiLanguage, CancellationToken ct)
        {
            Calls.Add(text);
            return Task.FromResult(Answer);
        }
    }

    private sealed class FakeSink : IWeatherSettingsSink
    {
        public bool HasKey { get; set; } = true;

        public string SavedCityLabel { get; private set; } = "";

        public List<string> Saves { get; } = new();

        public void SaveKey(string apiKey) => throw new InvalidOperationException("not expected");

        public string LoadKey() => Key;

        public void SaveSettings(string apiKey, string units, double lat, double lon, string label)
        {
            Saves.Add(label);
            SavedCityLabel = label;
        }
    }

    private sealed class RecordingShell : IShellActions
    {
        public int WeatherOpens { get; private set; }
        public void ImportOld() { }
        public void OpenSettingsFolder() { }
        public void RetryFpsHelper() { }
        public void CheckUpdateNow() { }
        public void OpenLogFolder() { }
        public void OpenWeather() => WeatherOpens++;
        public void OpenProjectPage() { }
    }

    private sealed class ImmediateScheduler : IDebounceScheduler
    {
        public void Schedule(int delayMs, Action callback) => System.Threading.Tasks.Task.Run(callback);
    }

    private sealed record Rig(UiSession Ui, Window Win, RecordingShell Shell, FakeCitySearch Search, FakeSink Sink, FakeDialogService Dialogs) : IDisposable
    {
        public void Dispose() => Ui.Dispose();
    }

    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return Path.Combine(d!.FullName, "lang");
    }

    private static Rig Open(bool hasKey = true, bool attach = true, string lang = "cs")
    {
        var store = new FakeAppSettingsStore();
        store.Write("display.units", "imperial");
        var shell = new RecordingShell();
        var dialogs = new FakeDialogService();
        var search = new FakeCitySearch();
        var sink = new FakeSink { HasKey = hasKey };
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var vm = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs, null, shell) { SaveScheduler = new ImmediateScheduler() };
        if (attach) vm.AttachCitySearch(search, sink, () => "cs");
        var ui = new UiSession();
        var win = ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(none, dialogs),
            new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
            vm,
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = lang })) { Width = 1140, Height = 800 });
        UiNavigation.InvokeControl(ui, win, "Nav.Settings");
        var rig = new Rig(ui, win, shell, search, sink, dialogs);
        Flush(rig);
        return rig;
    }

    private static void Flush(Rig r) =>
        r.Ui.Invoke(() => { r.Win.UpdateLayout(); r.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    // UI thread only.
    private static T Need<T>(Rig r, string id) where T : FrameworkElement
    {
        var el = Walk(r.Win).OfType<T>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    private static TextBlock NoKey(Rig r)
    {
        var el = Walk(r.Win).OfType<TextBlock>().FirstOrDefault(t => t.Name == "CityNoKey");
        Assert.True(el is not null, "missing CityNoKey");
        return el!;
    }

    private static Rect RectOf(Rig r, FrameworkElement e)
    {
        var o = e.PointToScreen(new Point(0, 0));
        var root = ((FrameworkElement)r.Win.Content).PointToScreen(new Point(0, 0));
        var far = e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight));
        return new Rect(new Point(o.X - root.X, o.Y - root.Y), new Point(far.X - root.X, far.Y - root.Y));
    }

    private static void Click(Rig r, string id)
    {
        r.Ui.Invoke(() =>
        {
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(Need<Button>(r, id)).GetPattern(PatternInterface.Invoke)).Invoke();
            return true;
        });
        Flush(r);
    }

    private static void Type(Rig r, string text)
    {
        r.Ui.Invoke(() =>
        {
            ((IValueProvider)UIElementAutomationPeer.CreatePeerForElement(Need<TextBox>(r, "Set.Weather.CityInput")).GetPattern(PatternInterface.Value)).SetValue(text);
            return true;
        });
        Flush(r);
    }

    private static bool WaitFor(Func<bool> cond, int limitMs = 3000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < limitMs)
        {
            if (cond()) return true;
            Thread.Sleep(20);
        }
        return cond();
    }

    private static string[] ComboTexts(Rig r) => r.Ui.Invoke(() =>
        Walk(Need<ComboBox>(r, "Set.Weather.CityList")).OfType<TextBlock>().Select(t => t.Text).ToArray());

    private static string CurrentText(Rig r) => r.Ui.Invoke(() => Need<TextBlock>(r, "Set.Weather.CityCurrent").Text);

    [Fact]
    public void TypingDoesNotSearch_ButtonSearchesOnceWithTypedText()
    {
        using var r = Open();
        Type(r, "Praha");
        Assert.Empty(r.Search.Calls);

        Click(r, "Set.Weather.CitySearch");

        Assert.Equal(new[] { "Praha" }, r.Search.Calls);
        Assert.Equal(0, r.Shell.WeatherOpens);
        Click(r, "Set.General.LangWeather");
        Assert.Equal(1, r.Shell.WeatherOpens);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankText_DoesNotSearch(string text)
    {
        using var r = Open();
        Type(r, text);
        Click(r, "Set.Weather.CitySearch");
        Assert.Empty(r.Search.Calls);
    }

    [Fact]
    public void SeveralResults_FillCombo_SaveStoresPickedCity()
    {
        using var r = Open();
        Type(r, "Praha");
        Click(r, "Set.Weather.CitySearch");
        r.Ui.Invoke(() =>
        {
            var combo = Need<ComboBox>(r, "Set.Weather.CityList");
            Assert.Equal(3, combo.Items.Count);
            Assert.Null(combo.SelectedItem);
            return true;
        });
        Click(r, "Set.Save");
        Thread.Sleep(100);
        Assert.Empty(r.Sink.Saves);

        r.Ui.Invoke(() => { Need<ComboBox>(r, "Set.Weather.CityList").SelectedIndex = 1; return true; });
        Flush(r);
        Assert.Contains("Brno CZ", ComboTexts(r));
        Click(r, "Set.Save");

        Assert.True(WaitFor(() => r.Sink.Saves.Count == 1), "city not saved");
        Assert.Equal("Brno CZ", r.Sink.Saves[0]);
        Assert.True(WaitFor(() => CurrentText(r) == "Brno CZ"), $"current city: '{CurrentText(r)}'");
        Assert.DoesNotContain(ComboTexts(r), t => t.Contains("CityResult {", StringComparison.Ordinal));
    }

    [Fact]
    public void SingleResult_IsAutoSelected_AndShownByLabel()
    {
        using var r = Open();
        r.Search.Answer = new(CitySearchStatus.Found, new[] { Brno });
        Type(r, "Brno");
        Click(r, "Set.Weather.CitySearch");

        Assert.Equal(0, r.Ui.Invoke(() => Need<ComboBox>(r, "Set.Weather.CityList").SelectedIndex));
        var texts = ComboTexts(r);
        Assert.Contains("Brno CZ", texts);
        Assert.DoesNotContain(texts, t => t.Contains("CityResult {", StringComparison.Ordinal));
    }

    [Fact]
    public void NotFound_ShowsOneCloseOnlyNotice()
    {
        using var r = Open();
        r.Search.Answer = new(CitySearchStatus.NotFound, Array.Empty<CityResult>());
        Type(r, "Xyz");
        Click(r, "Set.Weather.CitySearch");

        var request = Assert.Single(r.Dialogs.Requests);
        Assert.Equal(new ConfirmRequest("Dlg.Notice", "wx.title", "err.weather.city-not-found.msg", DialogButton.Ok, "common.close.btn"), request);
        Assert.Equal(0, r.Ui.Invoke(() => Need<ComboBox>(r, "Set.Weather.CityList").Items.Count));
    }

    [Fact]
    public void WithoutAttachedSearch_ClickDoesNothing()
    {
        using var r = Open(attach: false);
        Type(r, "Praha");
        Click(r, "Set.Weather.CitySearch");
        Assert.Empty(r.Search.Calls);
        Assert.Empty(r.Dialogs.Requests);
    }

    [Fact]
    public void MissingKeyWarning_FollowsStoredKey_AndCentresTheNoticesInTheBand()
    {
        using var r = Open(hasKey: false);
        var missing = r.Ui.Invoke(() =>
        {
            var warn = NoKey(r);
            Assert.True(warn.IsVisible);
            var w = RectOf(r, warn);
            var note = RectOf(r, Need<TextBlock>(r, "Set.RestartNote"));
            Assert.True(w.Bottom <= note.Top + 0.5, $"warning bottom {w.Bottom} over note top {note.Top}");
            foreach (var id in new[] { "Set.Save", "Set.DownloadLog" })
            {
                var button = RectOf(r, Need<Button>(r, id));
                Assert.True(w.Top >= button.Bottom - 0.5, $"warning top {w.Top} over {id} bottom {button.Bottom}");
            }
            // user decision 2026-12-25: the notices are centred together in the gray bottom band
            var (band, canvas) = Band(r);
            foreach (var n in new[] { w, note })
                Assert.True(n.Top >= band.Top - 0.5 && n.Bottom <= band.Bottom + 0.5, $"notice {n} outside band {band}");
            var above = w.Top - band.Top;
            var below = band.Bottom - note.Bottom;
            Assert.True(Math.Abs(above - below) <= 1, $"band {band}: gap above {above} != gap below {below}");
            return canvas;
        });

        r.Sink.HasKey = true;
        UiNavigation.InvokeControl(r.Ui, r.Win, "Nav.SysInfo");
        Flush(r);
        UiNavigation.InvokeControl(r.Ui, r.Win, "Nav.Settings");
        Flush(r);

        r.Ui.Invoke(() =>
        {
            Assert.Equal(Visibility.Collapsed, NoKey(r).Visibility);
            // user decision 2026-12-25: alone, the restart note is centred in the band (replaces "note does not move")
            var (band, canvas) = Band(r);
            var note = RectOf(r, Need<TextBlock>(r, "Set.RestartNote"));
            var above = note.Top - band.Top;
            var below = band.Bottom - note.Bottom;
            Assert.True(Math.Abs(above - below) <= 1, $"band {band}: note gap above {above} != gap below {below}");
            Assert.Equal(missing, canvas); // nothing above the band moves
            return true;
        });
    }

    // UI thread only. Gray band = from the bottom of the white canvas to the bottom of the page.
    private static (Rect Band, Rect Canvas) Band(Rig r)
    {
        var scroll = RectOf(r, Walk(r.Win).OfType<ScrollViewer>().First(s => s.Name == "PageScroll"));
        var canvas = RectOf(r, Walk(r.Win).OfType<Canvas>().First(c => c.Width == 894 && c.Height == 745));
        return (new Rect(scroll.Left, canvas.Bottom, scroll.Width, scroll.Bottom - canvas.Bottom), canvas);
    }

    public static IEnumerable<object[]> Languages() =>
        Directory.GetFiles(LangDir(), "*.json").Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    [Theory]
    [MemberData(nameof(Languages))]
    public void MissingKeyWarning_FitsOneLineInWindow(string lang)
    {
        using var r = Open(hasKey: false, lang: lang);
        r.Ui.Invoke(() =>
        {
            var warn = NoKey(r);
            Assert.True(warn.IsVisible);
            Assert.False(string.IsNullOrWhiteSpace(warn.Text));
            var rect = RectOf(r, warn);
            var probe = new TextBlock { Text = warn.Text, FontFamily = warn.FontFamily, FontSize = warn.FontSize };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(rect.Left >= 0 && rect.Right <= 1140, $"{lang}: {rect.Left}..{rect.Right}");
            Assert.True(probe.DesiredSize.Width <= rect.Width + 1, $"{lang}: clipped, needs {probe.DesiredSize.Width}, has {rect.Width}");
            Assert.True(probe.DesiredSize.Height <= 17, $"{lang}: height {probe.DesiredSize.Height}");
            return true;
        });
    }
}
