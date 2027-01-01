// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace OpenTurzx.App.Views;

// About page (S09 sec 7.2): static texts, no network at load; the project link is routed through the settings view model.
public partial class AboutView : UserControl
{
    private static readonly Regex InlinePattern = new(
        @"\[([^\]]+)\]\((https?://[^\s\)]+)\)|\*\*([^*]+)\*\*|`([^`]+)`|(https?://[^\s\)\],;]+)",
        RegexOptions.Compiled);

    private Window? _changelog;

    public AboutView()
    {
        InitializeComponent();
        ImportWindow.ShapeButton(ChangelogButton);
        ChangelogButton.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
        ChangelogButton.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
        var version = AppVersion();
        var block = VersionText;
        var plus = version.IndexOf('+');
        block.Text = plus > 0 ? version[..plus] : version;
        AutomationProperties.SetName(block, version);
        if (plus > 0 && plus < version.Length - 1)
        {
            var hash = version[(plus + 1)..];
            HashText.Text = hash.Length > 7 ? hash[..7] : hash;
            HashText.ToolTip = hash;
        }
        else
        {
            HashText.Visibility = Visibility.Collapsed;
        }

        Loaded += (_, _) =>
        {
            if (LicenseBox.Document is null && Shell is { } sh)
                RenderMarkdown(sh["abt.licenses.text"]);
        };
    }

    private ShellModel? Shell => DataContext as ShellModel;

    // Tests place the window off screen.
    internal Action<Window> ShowWindow { get; set; } = window => window.Show();

    // T360: internal for test visibility (A-027 version label source).
    internal static string AppVersion()
    {
        var assembly = typeof(AboutView).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return !string.IsNullOrWhiteSpace(info) ? info : assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? string.Empty;
    }

    private void OnChangelogClick(object sender, RoutedEventArgs e)
    {
        if (_changelog is { IsVisible: true }) return;
        _changelog = new Dialogs.ChangelogWindow();
        Dialogs.ModalOwnerLock.Attach(_changelog, Window.GetWindow(this));
        ShowWindow(_changelog);
    }

    private void OnProjectClick(object sender, RoutedEventArgs e) =>
        Shell?.Settings.ExecuteAction(AutomationProperties.GetAutomationId((DependencyObject)sender));

    // T691: vendor downloads page link (key about.vendor.themes).
    private void OnVendorThemesClick(object sender, RoutedEventArgs e) =>
        Shell?.Settings.ExecuteAction("Abt.Link.VendorThemes");

    private void OnSourceOfferClick(object sender, RoutedEventArgs e) =>
        LoadDocIntoBox(new[] { "SOURCE-OFFER.md" }, Shell?["abt.licenses.text"] ?? "");

    private void OnGplRowClick(object sender, RoutedEventArgs e) =>
        LoadDocIntoBox(new[] { "LICENSE", System.IO.Path.Combine("licenses", "COPYING.GPLv3") }, Shell?["abt.licenses.text"] ?? "");

    private void OnThirdPartyRowClick(object sender, RoutedEventArgs e) =>
        LoadDocIntoBox(new[] { "THIRD-PARTY-NOTICES.md", "THIRDPARTY.md" }, Shell?["abt.licenses.text"] ?? "");

    private void LoadDocIntoBox(string[] fileNames, string fallback)
    {
        string text = fallback;
        foreach (var fileName in fileNames)
        {
            foreach (var candidate in new[] { System.IO.Path.Combine(AppContext.BaseDirectory, fileName), System.IO.Path.Combine(AppContext.BaseDirectory, "docs", fileName) })
            {
                if (System.IO.File.Exists(candidate))
                {
                    try { text = System.IO.File.ReadAllText(candidate); goto done; } catch { }
                }
            }
        }
    done:
        RenderMarkdown(text);
        if (FindScrollViewer(LicenseBox) is { } sv) sv.ScrollToTop();
        LicenseBox.Focus();
    }

    private void RenderMarkdown(string markdown)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(4, 2, 28, 4),
            FontFamily = FontFamily,
            FontSize = 13,
            TextAlignment = TextAlignment.Left,
        };
        doc.SetResourceReference(FlowDocument.ForegroundProperty, "Tok.Text.Primary");

        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        List? currentList = null;
        Paragraph? currentPara = null;
        string[]? tableHeaders = null;

        void FlushPara() { currentPara = null; }
        void FlushList() { currentList = null; }
        void FlushTable() { tableHeaders = null; }

        static string[] SplitTableRow(string row)
        {
            var t = row.Trim();
            if (t.StartsWith('|')) t = t[1..];
            if (t.EndsWith('|')) t = t[..^1];
            return Array.ConvertAll(t.Split('|'), c => c.Trim());
        }

        static bool IsTableSeparator(string row)
        {
            var cells = SplitTableRow(row);
            if (cells.Length == 0) return false;
            foreach (var c in cells)
                if (c.Length == 0 || !Regex.IsMatch(c, @"^:?-{2,}:?$")) return false;
            return true;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            if (line.TrimStart().StartsWith('|') && line.Contains('|'))
            {
                FlushPara();
                if (IsTableSeparator(line)) continue;
                var cells = SplitTableRow(line);
                if (tableHeaders is null && i + 1 < lines.Length && IsTableSeparator(lines[i + 1]))
                {
                    tableHeaders = cells;
                    FlushList();
                    continue;
                }
                if (tableHeaders is not null)
                {
                    // Render wide Markdown table rows as clean, readable structured list items (no pipes/dashes).
                    if (currentList is null)
                    {
                        currentList = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(16, 4, 0, 6), Padding = new Thickness(0) };
                        doc.Blocks.Add(currentList);
                    }
                    var p = new Paragraph { Margin = new Thickness(0, 0, 0, 6), LineHeight = 18 };
                    string Cell(int idx) => idx < cells.Length ? cells[idx] : string.Empty;
                    if (cells.Length >= 4)
                    {
                        p.Inlines.Add(new Bold(new Run(Cell(1).Length > 0 ? Cell(1) : Cell(0))));
                        if (Cell(2).Length > 0) p.Inlines.Add(new Run(" " + Cell(2)));
                        if (Cell(3).Length > 0) p.Inlines.Add(new Run("  ·  " + Cell(3)));
                        var details = new System.Collections.Generic.List<string>();
                        if (Cell(0).Length > 0 && Cell(0) != Cell(1)) details.Add(Cell(0));
                        if (Cell(4).Length > 0) details.Add(Cell(4));
                        if (Cell(5).Length > 0) details.Add(Cell(5));
                        if (details.Count > 0)
                        {
                            p.Inlines.Add(new LineBreak());
                            var sub = new Run(string.Join(" — ", details)) { FontSize = 11.5 };
                            sub.SetResourceReference(TextElement.ForegroundProperty, "Tok.Text.Secondary");
                            p.Inlines.Add(sub);
                        }
                    }
                    else
                    {
                        AddInlines(p.Inlines, string.Join(" · ", cells));
                    }
                    currentList.ListItems.Add(new ListItem(p));
                    continue;
                }
            }
            FlushTable();
            if (string.IsNullOrWhiteSpace(line))
            {
                FlushPara();
                FlushList();
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushPara(); FlushList();
                var h = new Paragraph { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 3) };
                AddInlines(h.Inlines, line[4..].Trim());
                doc.Blocks.Add(h);
                continue;
            }
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushPara(); FlushList();
                var h = new Paragraph { FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 10, 0, 4) };
                AddInlines(h.Inlines, line[3..].Trim());
                doc.Blocks.Add(h);
                continue;
            }
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushPara(); FlushList();
                var h = new Paragraph { FontSize = 16.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 2, 0, 6) };
                AddInlines(h.Inlines, line[2..].Trim());
                doc.Blocks.Add(h);
                continue;
            }
            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushPara();
                if (currentList is null)
                {
                    currentList = new List { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(16, 2, 0, 6), Padding = new Thickness(0) };
                    doc.Blocks.Add(currentList);
                }
                var itemPara = new Paragraph { Margin = new Thickness(0, 0, 0, 3) };
                AddInlines(itemPara.Inlines, line[2..].Trim());
                currentList.ListItems.Add(new ListItem(itemPara));
                continue;
            }

            FlushList();
            if (currentPara is null)
            {
                currentPara = new Paragraph { Margin = new Thickness(0, 0, 0, 6), LineHeight = 19 };
                doc.Blocks.Add(currentPara);
            }
            else
            {
                currentPara.Inlines.Add(new Run(" "));
            }
            AddInlines(currentPara.Inlines, line.Trim());
        }

        LicenseBox.Document = doc;
    }

    private static void AddInlines(InlineCollection inlines, string text)
    {
        int pos = 0;
        foreach (Match m in InlinePattern.Matches(text))
        {
            if (m.Index > pos) inlines.Add(new Run(text[pos..m.Index]));
            if (m.Groups[1].Success)
            {
                inlines.Add(MakeLink(m.Groups[1].Value, m.Groups[2].Value));
            }
            else if (m.Groups[3].Success)
            {
                inlines.Add(new Bold(new Run(m.Groups[3].Value)));
            }
            else if (m.Groups[4].Success)
            {
                inlines.Add(new Run(m.Groups[4].Value) { FontFamily = new FontFamily("Consolas"), FontSize = 12 });
            }
            else if (m.Groups[5].Success)
            {
                var url = m.Groups[5].Value.TrimEnd('.');
                inlines.Add(MakeLink(url, url));
                if (m.Groups[5].Value.EndsWith('.')) inlines.Add(new Run("."));
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) inlines.Add(new Run(text[pos..]));
    }

    private static Hyperlink MakeLink(string label, string url)
    {
        var link = new Hyperlink(new Run(label));
        link.SetResourceReference(TextElement.ForegroundProperty, "Tok.Accent");
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { Trace.TraceWarning("about link not opened: " + ex.GetType().Name); }
        };
        return link;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } hit) return hit;
        }
        return null;
    }
}
