// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Shell;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// Change history shown inside the More window, fed by docs/changelog.
[Collection("Views")]
public sealed class AboutHistoryTests
{
    private static readonly string[] Versions = { "0.2.0.2", "0.2.0.1", "0.2.0", "0.1.3.1", "0.1.3", "0.1.2", "0.1.1", "0.1.0" };

    private static string RepoDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "changelog", "v0.2.0.md"))) dir = dir.Parent;
        return dir!.FullName;
    }

    private static void With(string lang, Action<UiSession> body)
    {
        var previous = InfoLoc.Shared;
        try
        {
            InfoLoc.Shared = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(RepoDir(), "lang"), Setting = lang });
            using var ui = new UiSession();
            body(ui);
        }
        finally
        {
            InfoLoc.Shared = previous;
        }
    }

    private static void Idle(Window w)
    {
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
    }

    private const double BarWidth = 24;

    private static AboutWindow Open(UiSession ui, object? context = null) => (AboutWindow)ui.ShowOffscreen(() =>
    {
        var w = new AboutWindow { DataContext = context ?? Shell() };
        ThemeManager.Apply(ThemeMode.Dark, w.Resources);
        return w;
    });

    private static ShellModel Shell()
    {
        var source = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService();
        return new ShellModel(new DeviceListViewModel(source, dialogs),
            new ThemeLibraryViewModel(source, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UnixEpoch), InfoLoc.Shared!);
    }

    private static T Named<T>(Window w, string name) where T : class => Assert.IsType<T>(w.FindName(name));

    private static void Click(Window w, string automationId)
    {
        var button = Descendants(w).OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == automationId);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        Idle(w);
    }

    private static void Escape(Window w)
    {
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
        Idle(w);
    }

    // Opens the history; any window the click would open is recorded.
    private static List<Window> ShowHistory(Window w)
    {
        Idle(w);
        var opened = new List<Window>();
        Descendants(w).OfType<AboutView>().Single().ShowWindow = opened.Add;
        Click(w, "Abt.Changelog");
        return opened;
    }

    private static bool HasRailIcon(Window w, string glyph, string fontKey) =>
        Descendants(w).OfType<TextBlock>().Any(t => t.Text == glyph && Equals(t.FontFamily, w.FindResource(fontKey)));

    private static void AssertMore(Window w)
    {
        Assert.True(Descendants(w).OfType<AboutView>().Single().IsVisible, "More page is not shown");
        Assert.False(Named<Grid>(w, "HistoryPage").IsVisible, "history is still shown");
        Assert.Equal(InfoLoc.Shared!.Get("nav.about.label"), w.Title);
        Assert.True(HasRailIcon(w, "\uF4A4", "IconFont"), "info icon expected");
    }

    // Heading and bullet texts as drawn, top to bottom.
    private static List<string> Drawn(Window w) =>
        Named<StackPanel>(w, "Changelog").Children.Cast<UIElement>()
            .Select(c => c is TextBlock heading ? "## " + heading.Text : "- " + ((DockPanel)c).Children.Cast<TextBlock>().Last().Text)
            .ToList();

    private static List<string> FromDocs(string lang) =>
        Versions.SelectMany(v => UpdateChangelog.Select(File.ReadAllText(Path.Combine(RepoDir(), "docs", "changelog", $"v{v}.md")), lang)!
                .Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("## ", StringComparison.Ordinal) || l.StartsWith("- ", StringComparison.Ordinal)))
            .ToList();

    // No text reaches the strip of the overlay scroll bar.
    private static void AssertClearOfScrollBar(ScrollViewer view)
    {
        var bar = Descendants(view).OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Vertical);
        Assert.True(bar.IsVisible && view.ScrollableHeight > 0, "the scroll bar must be shown");
        Assert.Equal(BarWidth, bar.ActualWidth);
        var texts = Descendants(view).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0).ToList();
        Assert.NotEmpty(texts);
        var right = texts.Max(t => t.TransformToAncestor(view).TransformBounds(new Rect(0, 0, t.ActualWidth, t.ActualHeight)).Right);
        var barLeft = bar.TransformToAncestor(view).Transform(new Point(0, 0)).X;
        Assert.True(right <= barLeft + 0.5, $"text ends at {right:0.#}, scroll bar starts at {barLeft:0.#}");
    }

    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    [InlineData("ja")]
    public void Click_ShowsEveryVersionInTheSameWindow(string lang) => With(lang, ui =>
    {
        var window = Open(ui);

        ui.Invoke(() =>
        {
            var before = new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight);
            var opened = ShowHistory(window);

            Assert.Empty(opened);
            Assert.True(Named<Grid>(window, "HistoryPage").IsVisible);
            Assert.False(Descendants(window).OfType<AboutView>().Single().IsVisible);
            Assert.Equal(before, new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight));
            Assert.Equal(InfoLoc.Shared!.Get("abt.changelog.btn"), window.Title);
            Assert.True(HasRailIcon(window, "\uE81C", "Font.SystemIcons"), "history icon expected");
            Assert.Equal(InfoLoc.Shared!.Get("dev.sub.back"), Named<Button>(window, "BackButton").Content);
            var drawn = Drawn(window);
            Assert.Equal(FromDocs(lang), drawn);
            Assert.Equal(Versions, drawn.Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]));
        });
    });

    [Fact]
    public void UnknownLanguage_ShowsEnglish() => With("xx", ui =>
    {
        var window = Open(ui);

        var drawn = ui.Invoke(() => { ShowHistory(window); return Drawn(window); });

        Assert.Equal(FromDocs("en"), drawn);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BackAndEscape_ReturnToMore_EscapeInMoreCloses(bool escape) => With("en", ui =>
    {
        var window = Open(ui);

        ui.Invoke(() =>
        {
            ShowHistory(window);
            var drawn = Drawn(window).Count;
            if (escape) Escape(window);
            else Click(window, "Abt.Changelog.Back");
            Assert.True(window.IsVisible);
            AssertMore(window);

            ShowHistory(window);
            Assert.Equal(drawn, Drawn(window).Count);
            Escape(window);
            AssertMore(window);
            Escape(window);
            Assert.False(window.IsVisible);
        });
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TitleBarClose_ClosesFromBothStates_AndReopeningStartsOnMore(bool history) => With("en", ui =>
    {
        var window = Open(ui);
        ui.Invoke(() =>
        {
            if (history) ShowHistory(window);
            Click(window, "Win.Close");
            Assert.False(window.IsVisible);
        });

        var again = Open(ui);

        ui.Invoke(() => { Idle(again); AssertMore(again); });
    });

    [Theory]
    [InlineData("en")]
    [InlineData("cs")]
    [InlineData("sk")]
    [InlineData("hu")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("it")]
    [InlineData("pl")]
    [InlineData("ua")]
    public void History_TitleAndBackFit_TextStaysClearOfTheScrollBar(string lang) => With(lang, ui =>
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5 })
        {
            var window = Open(ui);
            ui.Invoke(() =>
            {
                ShowHistory(window);
                // DPI is emulated as in the layout sweep: same layout in DIP, rendered larger.
                if (scale != 1.0)
                {
                    window.Width *= scale;
                    window.Height *= scale;
                    ((FrameworkElement)window.Content).LayoutTransform = new ScaleTransform(scale, scale);
                    Idle(window);
                }

                var content = (FrameworkElement)window.Content;
                var title = Descendants(window).OfType<TextBlock>().Single(t => t.Text == window.Title && t.IsVisible);
                var back = Named<Button>(window, "BackButton");
                foreach (var element in new FrameworkElement[] { title, back })
                {
                    var bounds = element.TransformToAncestor(content).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
                    Assert.True(new Rect(-0.5, -0.5, content.ActualWidth + 1, content.ActualHeight + 1).Contains(bounds), $"{element.GetType().Name} leaves the window at {scale}");
                    var given = element.ActualWidth + element.Margin.Left + element.Margin.Right;
                    element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(element.DesiredSize.Width <= given + 0.5, $"{element.GetType().Name} label cut at {scale}");
                    element.InvalidateMeasure();
                    Idle(window);
                }

                AssertClearOfScrollBar(Named<ScrollViewer>(window, "LogScroll"));
                window.Close();
            });
        }
    });

    [Fact]
    public void UpdateWindow_TextStaysClearOfTheScrollBar() => With("cs", ui =>
    {
        var window = (UpdateWindow)ui.ShowOffscreen(() =>
        {
            var w = new UpdateWindow();
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            var line = "- Opravena chyba, kdy se po probuzení počítače z režimu spánku displej neobnovil a motiv zůstal stát na posledním snímku.";
            w.ShowOffer("0.2.2", "0.2.1", 64L * 1048576, string.Join("\n", Enumerable.Repeat(line, 14)));
            return w;
        });

        ui.Invoke(() =>
        {
            Idle(window);
            AssertClearOfScrollBar(Named<ScrollViewer>(window, "LogScroll"));
        });
    });

    [Theory]
    [InlineData("en")]
    [InlineData("cs")]
    [InlineData("sk")]
    [InlineData("hu")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("fr")]
    [InlineData("de")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("it")]
    [InlineData("pl")]
    [InlineData("ua")]
    // Longer labels due in the lang files next.
    [InlineData("it", "Cronologia versioni")]
    [InlineData("fr", "Historique des versions")]
    public void AboutView_ButtonLabel_FitsAt700WithoutCoveringTheName(string lang, string? longer = null) => With(lang, ui =>
    {
        var window = (AboutWindow)ui.ShowOffscreen(() =>
        {
            var w = new AboutWindow { DataContext = new InfoLoc() };
            ThemeManager.Apply(ThemeMode.Dark, w.Resources);
            return w;
        });

        ui.Invoke(() =>
        {
            Idle(window);
            Assert.Equal(700, window.ActualWidth);
            var view = Descendants(window).OfType<AboutView>().Single();
            var button = (Button)view.FindName("ChangelogButton");
            var version = (TextBlock)view.FindName("VersionText");
            var name = Descendants(view).OfType<TextBlock>().Single(t => AutomationProperties.GetAutomationId(t) == "Abt.Name");
            Assert.Equal(InfoLoc.Shared!.Get("abt.changelog.btn"), button.Content);
            if (longer is not null)
            {
                button.Content = longer;
                Idle(window);
            }
            Rect In(FrameworkElement e) => e.TransformToAncestor(view).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));
            button.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.True(In(button).Right <= view.ActualWidth, "button leaves the page");
            Assert.True(button.DesiredSize.Width <= button.ActualWidth + button.Margin.Left + 0.5, "label cut");
            Assert.True(In(name).Right <= In(button).Left, "button covers the name");
            Assert.True(In(version).Right <= In(button).Left, "button covers the version");
            return 0;
        });
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }
}
