// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenTurzx.App.Dialogs;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Views;

// Hosts AboutView and the version history; the title follows the shown page.
public partial class AboutWindow : Window
{
    // Embedded from docs/changelog (LogicalName in the project file); the version follows the prefix.
    private const string ResourcePrefix = "OpenTurzx.App.Changelog.v";

    public AboutWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            Title = (DataContext as ShellModel)?[HistoryPage.IsVisible ? "abt.changelog.btn" : "nav.about.label"] ?? "";
        };

        // T983 (user decision 2026-12-25, approved picture sheet3.png): shared DialogFrame look.
        DialogFrame.Apply(this, "\uF4A4");
    }

    // The history replaces the whole content; the window keeps size, position and frame.
    internal void ShowHistory()
    {
        var loc = new InfoLoc();
        if (Changelog.Children.Count == 0)
            Fill(Changelog, History(InfoLoc.Shared!.ResolvedTag));
        BackButton.Content = loc["dev.sub.back"];
        ImportWindow.ShapeButton(BackButton);
        Title = loc["abt.changelog.btn"];
        AutomationProperties.SetName(LogScroll, Title);
        DialogFrame.SetIcon(this, "\uE81C", "Font.SystemIcons");
        More.Visibility = Visibility.Collapsed;
        HistoryPage.Visibility = Visibility.Visible;
        LogScroll.ScrollToTop();
        UpdateLayout();
        LogScroll.Focus();
    }

    private void ShowMore()
    {
        HistoryPage.Visibility = Visibility.Collapsed;
        More.Visibility = Visibility.Visible;
        Title = (DataContext as ShellModel)?["nav.about.label"] ?? "";
        DialogFrame.SetIcon(this, "\uF4A4", "IconFont");
    }

    private void OnBack(object sender, RoutedEventArgs e) => ShowMore();

    // Every version's section of the language (else English), newest version first.
    internal static string History(string language)
    {
        var assembly = typeof(AboutWindow).Assembly;
        var sections = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .OrderByDescending(name => Version.Parse(name[ResourcePrefix.Length..^".md".Length]))
            .Select(name =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                return UpdateChangelog.Select(reader.ReadToEnd(), language);
            });
        return string.Join('\n', sections);
    }

    // "## " starts a version (heading), "- " is a bullet with a hanging indent.
    internal static void Fill(StackPanel target, string history)
    {
        foreach (var raw in history.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var top = target.Children.Count == 0 ? 0 : 18;
                var heading = new TextBlock { Text = line[3..], FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, top, 0, 6), TextWrapping = TextWrapping.Wrap };
                heading.SetResourceReference(TextBlock.FontFamilyProperty, "S21.BoldFont");
                target.Children.Add(heading);
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var dot = new TextBlock { Text = "•", FontSize = 14, Width = 16, Margin = new Thickness(4, 0, 0, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = line[2..], FontSize = 14, TextWrapping = TextWrapping.Wrap });
                target.Children.Add(row);
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (HistoryPage.Visibility == Visibility.Visible) ShowMore();
            else Close();
            return;
        }

        base.OnKeyDown(e);
    }
}
