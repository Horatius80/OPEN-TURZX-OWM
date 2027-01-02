// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S09 2.5 / 4.6 / A16 / A25: a posted background event shows Banner.<kind> in MainWindow,
// the banner exposes an alert-like (Assertive live) peer and a dismiss control, and the window never activates.
[Collection("Views")]
public class BannerViewTests
{
    private const string BannerId = "Banner.Update";
    private const string DismissId = "Banner.Update.Dismiss";
    private const string HintId = "Shell.AutoImportHint";

    [Fact]
    public void Post_UpdateFound_ShowsBannerUpdateElement()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        var banner = Assert.Single(nodes, n => n.AutomationId == BannerId);
        Assert.False(banner.IsOffscreen, "Banner.Update must be visible after a background update event (S09 2.5).");
    }

    [Fact]
    public void Post_UpdateFound_BannerExposesAssertiveLiveSettingAlertPeer()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var liveSetting = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var root = UIElementAutomationPeer.CreatePeerForElement(window);
            var peer = FindPeer(root, BannerId);
            Assert.NotNull(peer);
            return peer!.GetLiveSetting();
        });

        Assert.Equal(AutomationLiveSetting.Assertive, liveSetting);
    }

    [Fact]
    public void Post_UpdateFound_ShowsEnabledDismissControl()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var nodes = ui.Invoke(() => UiTree.Walk(window));

        var dismiss = Assert.Single(nodes, n => n.AutomationId == DismissId);
        Assert.True(dismiss.IsEnabled, "Banner dismiss control must be enabled (S09 2.5).");
        Assert.False(string.IsNullOrWhiteSpace(dismiss.Name), "Banner dismiss control must have an accessible name.");
    }

    [Fact]
    public void Post_UpdateFound_DoesNotActivateWindow()
    {
        using var ui = new UiSession();
        var banners = new BannerViewModel(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var isActive = ui.Invoke(() => window.IsActive);

        Assert.False(isActive, "A background banner event must never activate the main window (S09 2.5, A16).");
    }

    [Fact]
    public void BannerIds_RegisteredInUiIdRegistry()
    {
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);

        Assert.Contains(BannerId, registry);
        Assert.Contains(DismissId, registry);
    }

    // T1609: the message is one bar at the bottom of the right column, not a header element.
    [Fact]
    public void Message_IsAFooterBarRightOfTheRail_NothingInTheHeader()
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        PostOnUi(ui, banners, "banner.update.found");
        var (bar, content) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (RectOf(window, BannerId), (FrameworkElement)window.Content);
        });
        var size = ui.Invoke(() => new Size(content.ActualWidth, content.ActualHeight));

        Assert.Equal(size.Height - 2, bar.Bottom, 1.0);
        Assert.Equal(42, bar.Height, 1.0);
        Assert.Equal(246, bar.Left, 1.0);
        Assert.Equal(size.Width, bar.Right, 1.0);
    }

    // T1609: text 14, centred on the bar, clear of the button, for every message of every language.
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("it")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("pl")]
    [InlineData("sk")]
    [InlineData("ua")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void MessageText_Font14_Centred_NeverUnderTheButton(string language)
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners, language);
        var keys = File.ReadLines(Path.Combine(FindRepoLangDir(), "en.json"))
            .Select(l => l.Split('"')).Where(p => p.Length > 2 && p[1].StartsWith("banner.", StringComparison.Ordinal) && p[1] != "banner.dismiss.btn")
            .Select(p => p[1]).ToList();
        Assert.NotEmpty(keys);

        foreach (var key in keys)
        {
            ui.Invoke(() => { banners.Post("Update", key, "10.10.10.10"); return true; });
            ui.Invoke(() => AssertBarLayout(window, BannerId, DismissId, key));
        }

        foreach (var imported in new[] { 0, 128 })
        {
            ui.Invoke(() => { banners.Dismiss("Update"); ((ShellModel)window.DataContext).SetAutoImportHint(new AutoImportResult(imported, 0, 0, 0)); return true; });
            ui.Invoke(() => AssertBarLayout(window, HintId, HintId + ".Dismiss", "autoimport " + imported));
        }
    }

    // T1609: one bar at a time, error over warning over success; the import hint is a warning.
    [Fact]
    public void Messages_ShowOneAtATime_ErrorThenWarningThenSuccess()
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = ShowWindow(ui, banners);

        ui.Invoke(() =>
        {
            banners.Post("Updated", "banner.updated.msg", "1.0");
            banners.Post("SettingsCorrupt", "banner.settings.corrupt.msg", null);
            ((ShellModel)window.DataContext).SetAutoImportHint(new AutoImportResult(0, 0, 0, 0));
            banners.Post("UpdateFailed", "banner.update.failed.msg", null);
            return true;
        });

        string[] Shown() => ui.Invoke(() =>
        {
            window.UpdateLayout();
            return UiTree.Walk(window).Where(n => !n.IsOffscreen && (n.AutomationId == HintId || (n.AutomationId.StartsWith("Banner.", StringComparison.Ordinal) && !n.AutomationId.EndsWith(".Dismiss", StringComparison.Ordinal))))
                .Select(n => n.AutomationId).Distinct().ToArray();
        });
        void Do(Action action) => ui.Invoke(() => { action(); return true; });

        Assert.Equal(new[] { "Banner.UpdateFailed" }, Shown());
        Do(() => banners.Dismiss("UpdateFailed"));
        Assert.Equal(new[] { "Banner.SettingsCorrupt" }, Shown());
        Do(() => banners.Dismiss("SettingsCorrupt"));
        Assert.Equal(new[] { HintId }, Shown());
        Do(() => ((ShellModel)window.DataContext).DismissAutoImportHint());
        Assert.Equal(new[] { "Banner.Updated" }, Shown());
        Do(() => banners.Dismiss("Updated"));
        Assert.Empty(Shown());
    }

    // T1609: the bar covers neither the Device page buttons nor the end of the System list.
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Bar_LeavesDeviceButtonsAndSystemPageClear(int page)
    {
        using var ui = new UiSession();
        var banners = CreateBanners();
        var window = (MainWindow)ShowWindow(ui, banners, "en", new DeviceInfo("dev-1", "Turzx", DeviceConnectionState.Connected, 0));
        UiNavigation.InvokeControl(ui, window, page == 1 ? "Nav.Device" : "Nav.SysInfo");
        if (page == 1) ui.Invoke(() => { ((ShellModel)window.DataContext).Devices.Select(0); return true; });

        double PageBottom() => ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            if (page == 3) return Bounds(window, Find<SysInfoView>(window)!).Bottom;
            var buttons = All<Button>(window).Where(b => b.IsVisible && AutomationProperties.GetAutomationId(b).StartsWith("DevDetail.", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(buttons);
            return buttons.Max(b => Bounds(window, b).Bottom);
        });
        var free = PageBottom();

        PostOnUi(ui, banners, "banner.update.found");
        var covered = PageBottom();
        var barTop = ui.Invoke(() => RectOf(window, BannerId).Top);
        Assert.True(covered <= barTop + 0.5, $"page {page}: content ends at {covered}, the bar starts at {barTop}");

        ui.Invoke(() => { banners.Dismiss("Update"); return true; });
        Assert.Equal(free, PageBottom(), 0.5);
    }

    private static bool AssertBarLayout(Window window, string barId, string buttonId, string what)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        var bar = RectOf(window, barId);
        var button = RectOf(window, buttonId);
        var label = All<Label>(window).Single(l => l.IsVisible && AutomationProperties.GetAutomationId(l) == barId);
        var text = All<TextBlock>(label).First();
        var box = Bounds(window, text);

        Assert.Equal(14d, text.FontSize);
        Assert.True(Math.Abs((box.Left + box.Right) / 2 - (bar.Left + bar.Right) / 2) <= 1, $"{what}: text not centred on the bar");
        Assert.True(box.Right <= button.Left + 0.5, $"{what}: text under the button");
        Assert.True(bar.Height <= 42.5, $"{what}: bar height {bar.Height}");
        Assert.True(box.Top >= bar.Top - 0.5 && box.Bottom <= bar.Bottom + 0.5, $"{what}: text clipped");
        // A margin-free copy at the same width: the height the words need, whatever limits the shown TextBlock.
        var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, FontStyle = text.FontStyle, TextWrapping = TextWrapping.Wrap };
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
        probe.Measure(new Size(text.ActualWidth + 0.5, double.PositiveInfinity)); // layout rounding may round ActualWidth down
        Assert.True(probe.DesiredSize.Height <= text.ActualHeight + 0.5, $"{what}: text cut off");
        return true;
    }

    private static Rect Bounds(Window window, FrameworkElement element) =>
        element.TransformToAncestor((Visual)window.Content).TransformBounds(new Rect(element.RenderSize));

    private static Rect RectOf(Window window, string automationId) =>
        Bounds(window, All<FrameworkElement>(window).First(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == automationId));

    private static T? Find<T>(DependencyObject root) where T : DependencyObject => All<T>(root).FirstOrDefault();

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in All<T>(child)) yield return nested;
        }
    }

    private static BannerViewModel CreateBanners() =>
        new(new SilentBalloonSink(), () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));

    private static void PostOnUi(UiSession ui, BannerViewModel banners, string textKey) =>
        ui.Invoke(() =>
        {
            banners.Post("Update", textKey, null);
            return true;
        });

    private static Window ShowWindow(UiSession ui, BannerViewModel banners, string language = "en", params DeviceInfo[] devices)
    {
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
            banners,
            new LocalizationService(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = language })));
    }

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    private static AutomationPeer? FindPeer(AutomationPeer? peer, string automationId)
    {
        if (peer is null)
        {
            return null;
        }

        if (peer.GetAutomationId() == automationId)
        {
            return peer;
        }

        foreach (var child in peer.GetChildren() ?? new List<AutomationPeer>())
        {
            var found = FindPeer(child, automationId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class SilentBalloonSink : IBalloonSink
    {
        public void Show(string kind, string text)
        {
        }
    }
}
