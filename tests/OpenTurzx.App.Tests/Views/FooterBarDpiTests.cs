// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T1616: the longest footer message of all languages at 100/125/150 % (DPI of this window only, never the Windows setting).
[Collection("Views")]
public sealed class FooterBarDpiTests
{
    private static readonly string[] Languages =
        { "cs", "de", "en", "fr", "hu", "it", "ja", "ko", "pl", "sk", "ua", "zh-Hans", "zh-Hant" };

    private const string LinkKey = "update.available.link";
    private const string Version = "99.0.1";

    private static readonly (string Kind, string Key)[] Plain =
    {
        ("SettingsCorrupt", "banner.settings.corrupt.msg"), ("UpdateFailed", "banner.update.failed.msg"),
        ("Updated", "banner.updated.msg"), ("CheckLatest", "banner.update.latest"), ("CheckFailed", "banner.update.checkFailed"),
    };

    private static LocalizationService Localization(string language)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = language });
    }

    // Widest rendered text, not the most characters (CJK glyphs are wider).
    private static (string Language, string Kind, string Key) Longest((string Kind, string Key)[] rows)
    {
        var font = new Typeface(SystemFonts.MessageFontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return (from language in Languages
                let loc = Localization(language)
                from row in rows
                let text = loc.Get(row.Key).Replace("{version}", Version, StringComparison.Ordinal)
                orderby new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 14, Brushes.Black, 1).Width descending
                select (language, row.Kind, row.Key)).First();
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in All<T>(child)) yield return nested;
        }
    }

    [Theory]
    [InlineData(1.0, true)]
    [InlineData(1.25, true)]
    [InlineData(1.5, true)]
    [InlineData(1.0, false)]
    [InlineData(1.25, false)]
    [InlineData(1.5, false)]
    public void LongestMessage_FitsAndIsCentred(double scale, bool link)
    {
        var (language, kind, key) = Longest(link ? new[] { ("NewVersion", LinkKey) } : Plain);
        var loc = Localization(language);
        var expected = loc.Get(key).Replace("{version}", Version, StringComparison.Ordinal);
        Assert.False(expected.StartsWith("[!", StringComparison.Ordinal), expected);
        var banners = new BannerViewModel(new NoBalloons(), () => DateTimeOffset.UnixEpoch);
        var devices = Array.Empty<DeviceInfo>();
        using var ui = new UiSession();
        var window = (MainWindow)ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
                banners, loc);
            ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Dark, w.Resources);
            return w;
        });

        ui.Invoke(() =>
        {
            VisualTreeHelper.SetRootDpi(window, new DpiScale(scale, scale));
            if (link) ((ShellModel)window.DataContext).SetAvailableVersion(Version);
            else banners.Post(kind, key, Version);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            Assert.Equal(scale, VisualTreeHelper.GetDpi(window).DpiScaleX);

            FrameworkElement Find(string id) =>
                All<FrameworkElement>(window).Single(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == id);
            var root = (FrameworkElement)window.Content;
            Rect In(FrameworkElement e) => e.TransformToAncestor(root).TransformBounds(new Rect(e.RenderSize));

            var bar = In(Find("Banner." + kind));
            var text = Assert.Single(All<TextBlock>(Find("Banner." + kind)), t => t.IsVisible && t.Text == expected);
            var box = In(text);
            var close = In(Find("Banner." + kind + ".Dismiss"));
            var rail = In(All<RailView>(window).Single());
            var at = $"{language} {key} x{scale}: text {box}, bar {bar}, close {close}, rail {rail}";

            Assert.True(bar.Contains(box), "text outside the bar: " + at);
            Assert.True(LayoutInformation.GetLayoutClip(text) is null, "text clipped: " + at);
            Assert.True(box.Right <= close.Left + 0.5, "text under the close button: " + at);
            Assert.True(bar.Left >= rail.Right - 0.5, "bar over the version rail: " + at);
            // Approved look (T1609): the bar spans the right column only, so the text is centred on the bar,
            // half a rail width right of the window centre.
            Assert.InRange(bar.Right - root.ActualWidth, -1, 1);
            Assert.InRange((box.Left + box.Right) / 2 - (bar.Left + bar.Right) / 2, -1, 1);
            Assert.InRange((box.Left + box.Right) / 2 - (rail.Right + root.ActualWidth) / 2, -1, 1);

            if (link)
            {
                var open = In(Find("Banner." + kind + ".Open"));
                Assert.True(bar.Contains(open), "link outside the bar: " + at);
                Assert.True(open.Right <= close.Left + 0.5, "link under the close button: " + at);
            }
            else
            {
                Assert.DoesNotContain(All<Button>(window), b => b.IsVisible && AutomationProperties.GetAutomationId(b) == "Banner." + kind + ".Open");
            }

            return true;
        });
    }

    private sealed class NoBalloons : IBalloonSink
    {
        public void Show(string kind, string text) { }
    }
}
