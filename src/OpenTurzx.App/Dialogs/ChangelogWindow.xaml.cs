// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Shell;

namespace OpenTurzx.App.Dialogs;

// View only: version history, newest first.
public partial class ChangelogWindow : Window
{
    // Embedded from docs/changelog (LogicalName in the project file); the version follows the prefix.
    private const string ResourcePrefix = "OpenTurzx.App.Changelog.v";

    public ChangelogWindow()
    {
        InitializeComponent();
        var loc = new InfoLoc();
        Title = loc["abt.changelog.btn"];
        AutomationProperties.SetName(LogScroll, Title);
        Fill(History(InfoLoc.Shared!.ResolvedTag));
        CloseButton.Content = loc["common.close.btn"];
        ImportWindow.ShapeButton(CloseButton);
        var close = DialogFrame.Apply(this, "\uE81C", fontKey: "Font.SystemIcons");
        AutomationProperties.SetName(close, loc["common.close.btn"]);
    }

    // Every version's section of the language (else English), newest version first.
    private static string History(string language)
    {
        var assembly = typeof(ChangelogWindow).Assembly;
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
    private void Fill(string history)
    {
        foreach (var raw in history.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                var top = Changelog.Children.Count == 0 ? 0 : 18;
                var heading = new TextBlock { Text = line[3..], FontSize = 16, FontWeight = FontWeights.Bold, Margin = new Thickness(0, top, 0, 6), TextWrapping = TextWrapping.Wrap };
                heading.SetResourceReference(TextBlock.FontFamilyProperty, "S21.BoldFont");
                Changelog.Children.Add(heading);
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var dot = new TextBlock { Text = "•", FontSize = 14, Width = 16, Margin = new Thickness(4, 0, 0, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = line[2..], FontSize = 14, TextWrapping = TextWrapping.Wrap });
                Changelog.Children.Add(row);
            }
        }
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
