// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Shell;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Views;

// T1579: About page button and the changelog window fed by docs/changelog.
[Collection("Views")]
public sealed class ChangelogWindowTests
{
    private static readonly string[] Versions = { "0.2.0.1", "0.2.0", "0.1.3.1", "0.1.3", "0.1.2", "0.1.1", "0.1.0" };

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

    // Heading and bullet texts as drawn, top to bottom.
    private static List<string> Drawn(Window w) =>
        Assert.IsType<StackPanel>(w.FindName("Changelog")).Children.Cast<UIElement>()
            .Select(c => c is TextBlock heading ? "## " + heading.Text : "- " + ((DockPanel)c).Children.Cast<TextBlock>().Last().Text)
            .ToList();

    private static List<string> FromDocs(string lang) =>
        Versions.SelectMany(v => UpdateChangelog.Select(File.ReadAllText(Path.Combine(RepoDir(), "docs", "changelog", $"v{v}.md")), lang)!
                .Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("## ", StringComparison.Ordinal) || l.StartsWith("- ", StringComparison.Ordinal)))
            .ToList();

    [Theory]
    [InlineData("cs")]
    [InlineData("en")]
    [InlineData("ja")]
    public void Window_ShowsEveryVersionOfTheDocsNewestFirstInTheAppLanguage(string lang) => With(lang, ui =>
    {
        var window = ui.ShowOffscreen(() => new ChangelogWindow());
        var (drawn, title, close) = ui.Invoke(() => (Drawn(window), window.Title, ((Button)window.FindName("CloseButton")).IsCancel));

        Assert.Equal(FromDocs(lang), drawn);
        Assert.Equal(Versions, drawn.Where(l => l.StartsWith("## ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]));
        Assert.Equal(InfoLoc.Shared!.Get("abt.changelog.btn"), title);
        Assert.True(close);
        Assert.Equal("Dlg.Changelog", ui.Invoke(() => AutomationProperties.GetAutomationId(window)));
    });

    [Fact]
    public void Window_UnknownLanguage_ShowsEnglish() => With("xx", ui =>
    {
        var window = ui.ShowOffscreen(() => new ChangelogWindow());

        Assert.Equal(FromDocs("en"), ui.Invoke(() => Drawn(window)));
    });

    [Fact]
    public void Window_Escape_Closes() => With("en", ui =>
    {
        var window = ui.ShowOffscreen(() => new ChangelogWindow());

        var visible = ui.Invoke(() =>
        {
            Idle(window);
            AccessKeyManager.ProcessKey(PresentationSource.FromVisual(window), "\u001B", false);
            Idle(window);
            return window.IsVisible;
        });

        Assert.False(visible);
    });

    [Fact]
    public void AboutView_Click_OpensOneChangelogWindow() => With("en", ui =>
    {
        var opened = new List<Window>();
        AboutView? view = null;
        var host = ui.ShowOffscreen(() =>
        {
            view = new AboutView { DataContext = new InfoLoc() };
            view.ShowWindow = w => { opened.Add(w); UiSession.PlaceOffscreen(w); w.Show(); };
            return new Window { Width = 640, Height = 620, Content = view };
        });

        ui.Invoke(() =>
        {
            var button = (Button)view!.FindName("ChangelogButton");
            Assert.Equal("Abt.Changelog", AutomationProperties.GetAutomationId(button));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var window = Assert.IsType<ChangelogWindow>(Assert.Single(opened));
            Assert.Same(host, window.Owner);
            window.Close();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, opened.Count);
            opened[1].Close();
            return 0;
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
