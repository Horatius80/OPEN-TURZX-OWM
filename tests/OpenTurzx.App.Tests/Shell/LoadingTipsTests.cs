// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Shell;

// T347 slice 1: loading box overlay (AutomationId Shell.Loading) driven by MainWindow.SetLoading.
// The seam is looked up by name so the RED failure is an assertion, not a compile error.
[Collection("Views")]
public class LoadingTipsTests
{
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Loading_box_covers_the_content_and_keeps_the_title_buttons_usable(ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowWindow(ui, mode);

        ui.Invoke(() =>
        {
            var root = (FrameworkElement)window.Content;
            window.UpdateLayout();
            var box = Descendants(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == "Shell.Loading");
            Assert.True(box is not null, "missing AutomationId Shell.Loading");
            Assert.Equal(Visibility.Collapsed, box!.Visibility);

            SetLoading(window, true);
            Assert.True(box.IsVisible);
            var bounds = box.TransformToAncestor(root).TransformBounds(new Rect(box.RenderSize));
            Assert.Equal(new Rect(0, 48, root.ActualWidth, root.ActualHeight - 48), bounds);

            var background = Assert.IsType<SolidColorBrush>(((Border)box).Background);
            Assert.Equal(((SolidColorBrush)window.FindResource("Tok.Surface.Window")).Color, background.Color);
            Assert.Equal(255, background.Color.A);

            Assert.Contains(Descendants(box).OfType<TextBlock>(), t => t.Text == "Open TURZX");
            Assert.Contains(Descendants(box).OfType<TextBlock>(), t => t.Text == "Loading..." && t.IsVisible);
            Assert.True(Descendants(box).OfType<ProgressBar>().Single().IsIndeterminate);

            // Everything below the caption row is blocked by the box (left rail included).
            Assert.True(HitsInside(root, new Point(20, 200), box), "rail is not covered");
            Assert.True(HitsInside(root, new Point(700, 500), box), "page is not covered");
            foreach (var name in new[] { "MinButton", "CloseButton" })
            {
                var button = (Button)window.FindName(name);
                var centre = button.TransformToAncestor(root).Transform(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                Assert.True(HitsInside(root, centre, button), name + " is covered");
            }

            Save(root, mode);

            SetLoading(window, false);
            Assert.Equal(Visibility.Collapsed, box.Visibility);
            return true;
        });
    }

    [Theory]
    [InlineData("cs", "Načítání…")]
    [InlineData("de", "Wird geladen…")]
    [InlineData("en", "Loading...")]
    [InlineData("fr", "Chargement…")]
    [InlineData("hu", "Betöltés…")]
    [InlineData("ja", "読み込み中…")]
    [InlineData("ko", "로딩 중…")]
    [InlineData("sk", "Načítava sa…")]
    [InlineData("zh-Hans", "正在加载…")]
    [InlineData("zh-Hant", "正在載入…")]
    public void Every_language_pack_has_the_loading_label(string tag, string expected)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "lang"))) dir = dir.Parent;
        using var pack = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "lang", tag + ".json")));
        Assert.True(pack.RootElement.TryGetProperty("shell.loading.label", out var value), tag + " misses shell.loading.label");
        Assert.Equal(expected, value.GetString());
    }

    private static readonly string[] EnglishTips =
    {
        "Looking for devices...",
        "Reading GPU data...",
        "Checking memory...",
        "Identifying the mainboard...",
        "Gathering hardware details...",
    };

    [Fact]
    public void Loading_tip_cycles_through_five_texts_only_while_loading()
    {
        using var ui = new UiSession();
        var window = ShowWindow(ui, ThemeMode.Light);

        ui.Invoke(() =>
        {
            var model = window.DataContext;
            var raised = 0;
            ((System.ComponentModel.INotifyPropertyChanged)model).PropertyChanged += (_, e) => { if (e.PropertyName == "LoadingTip") raised++; };

            var idle = Tip(model);
            Assert.Null(Timer(model));
            Advance(model);
            Assert.Equal(idle, Tip(model));
            Assert.Equal(0, raised);

            SetLoading(window, true);
            var timer = Timer(model);
            Assert.NotNull(timer);
            Assert.True(timer!.IsEnabled);
            Assert.Equal(TimeSpan.FromSeconds(3), timer.Interval);
            Assert.Equal(EnglishTips[0], Tip(model));
            Assert.Equal(1, raised);

            for (var i = 1; i <= 5; i++)
            {
                Advance(model);
                Assert.Equal(EnglishTips[i % 5], Tip(model));
                Assert.Equal(1 + i, raised);
            }

            // A repeated "loading" keeps the running timer and the current tip.
            Advance(model);
            SetLoading(window, true);
            Assert.Same(timer, Timer(model));
            Assert.Equal(EnglishTips[1], Tip(model));

            SetLoading(window, false);
            Assert.False(timer.IsEnabled);
            Assert.Null(Timer(model));
            SetLoading(window, false);
            Assert.Null(Timer(model));

            SetLoading(window, true);
            Assert.Equal(EnglishTips[0], Tip(model));
            SetLoading(window, false);
            return true;
        });
    }

    [Fact]
    public void Loading_tip_timer_tick_advances_the_tip()
    {
        using var ui = new UiSession();
        var window = ShowWindow(ui, ThemeMode.Light);
        ui.Invoke(() =>
        {
            SetLoading(window, true);
            var timer = Timer(window.DataContext);
            Assert.True(timer is not null, "no timer while loading");
            timer!.Interval = TimeSpan.FromMilliseconds(20);
            return true;
        });

        var advanced = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!advanced && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            System.Threading.Thread.Sleep(10);
            ui.Invoke(() =>
            {
                advanced = Tip(window.DataContext) != EnglishTips[0];
                return true;
            });
        }

        Assert.True(advanced, "tick did not advance the tip");
        ui.Invoke(() =>
        {
            SetLoading(window, false);
            return true;
        });
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void Every_language_pack_has_five_distinct_loading_tips(string tag)
    {
        using var pack = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(LangDir(), tag + ".json")));
        var tips = Enumerable.Range(1, 5)
            .Select(i => pack.RootElement.TryGetProperty("shell.loading.tip" + i, out var v) ? v.GetString() : null)
            .ToArray();
        Assert.All(tips, t => Assert.False(string.IsNullOrWhiteSpace(t), tag + " misses a loading tip"));
        Assert.Equal(5, tips.Distinct().Count());
        if (tag == "en") Assert.Equal(EnglishTips, tips);
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void Loading_box_shows_the_current_tip(ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowWindow(ui, mode);

        ui.Invoke(() =>
        {
            SetLoading(window, true);
            var root = (FrameworkElement)window.Content;
            var box = Descendants(root).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "Shell.Loading");
            Assert.Contains(Descendants(box).OfType<TextBlock>(), t => t.Text == EnglishTips[0] && t.IsVisible);

            Advance(window.DataContext);
            window.UpdateLayout();
            var tip = Assert.Single(Descendants(box).OfType<TextBlock>(), t => t.Text == EnglishTips[1] && t.IsVisible);
            Assert.Equal(((SolidColorBrush)window.FindResource("Tok.Text.Secondary")).Color, ((SolidColorBrush)tip.Foreground).Color);
            Save(root, mode);

            SetLoading(window, false);
            return true;
        });
    }

    private static string LangDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "lang"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "lang");
    }

    private static MainWindow ShowWindow(UiSession ui, ThemeMode mode)
    {
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource();
        return (MainWindow)ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs),
                new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
                loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
    }

    private static string? Tip(object model)
    {
        var property = model.GetType().GetProperty("LoadingTip");
        Assert.True(property is not null, "ShellModel.LoadingTip is missing");
        return (string?)property!.GetValue(model);
    }

    private static System.Windows.Threading.DispatcherTimer? Timer(object model)
    {
        var property = model.GetType().GetProperty("LoadingTipTimer", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(property is not null, "ShellModel.LoadingTipTimer is missing");
        return (System.Windows.Threading.DispatcherTimer?)property!.GetValue(model);
    }

    private static void Advance(object model)
    {
        var method = model.GetType().GetMethod("AdvanceLoadingTip", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(method is not null, "ShellModel.AdvanceLoadingTip() is missing");
        method!.Invoke(model, null);
    }

    private static void SetLoading(MainWindow window, bool loading)
    {
        var method = typeof(MainWindow).GetMethod("SetLoading", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(method is not null, "MainWindow.SetLoading(bool) is missing");
        method!.Invoke(window, new object[] { loading });
        window.UpdateLayout();
    }

    private static bool HitsInside(FrameworkElement root, Point point, DependencyObject expected)
    {
        for (var d = root.InputHitTest(point) as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (ReferenceEquals(d, expected)) return true;
        }

        return false;
    }

    private static System.Collections.Generic.IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            yield return child;
            foreach (var x in Descendants(child)) yield return x;
        }
    }

    // Review PNG next to the test binaries (shots\t347-loading-<theme>.png).
    private static void Save(FrameworkElement root, ThemeMode mode)
    {
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(rtb));
        var shots = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "shots"));
        using var file = File.Create(Path.Combine(shots.FullName, $"t347-loading-{mode.ToString().ToLowerInvariant()}.png"));
        png.Save(file);
    }
}
