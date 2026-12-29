// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.Core.Fonts;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.App.Views;

// S40: one row per theme font that is not present.
public sealed class MissingFontRow
{
    public string Family { get; init; } = "";
    public string? SubstituteName { get; init; }
    public bool CanDownload { get; init; }
    public bool SubstituteInstalled { get; init; }
    public string Grade { get; init; } = "";
    public string Status { get; set; } = "";
}

// S40 sec 1, 4, 6. Fonts are stored per user only; vendor fonts are never shipped.
// Downloads go through LookAlikeFontFetcher; the Func ctor takes the font bytes from the caller instead.
public partial class MissingFontsWindow : Window
{
    private readonly string _fontsRoot;
    private readonly Func<string, byte[]>? _fetch;
    private readonly LookAlikeFontFetcher? _fetcher;

    public static string DefaultFontsRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "open-turzx", "fonts");

    public IReadOnlyList<MissingFontRow> Rows { get; }
    public event Action? FontsInstalled;

    public MissingFontsWindow(string themeName, IEnumerable<string> referencedFamilies, IFontCatalog catalog,
        string fontsRoot, Func<string, byte[]> fetch)
        : this(themeName, referencedFamilies, catalog, fontsRoot)
    {
        _fetch = fetch;
    }

    public MissingFontsWindow(string themeName, IEnumerable<string> referencedFamilies, IFontCatalog catalog,
        string fontsRoot, HttpMessageHandler handler)
        : this(themeName, referencedFamilies, catalog, fontsRoot)
    {
        _fetcher = new LookAlikeFontFetcher(handler);
    }

    private MissingFontsWindow(string themeName, IEnumerable<string> referencedFamilies, IFontCatalog catalog,
        string fontsRoot)
    {
        _fontsRoot = fontsRoot;
        Rows = Detect(referencedFamilies, catalog);
        InitializeComponent();
        Title = DialogHelper.T("fonts.title");
        IntroText.Text = DialogHelper.T("fonts.intro")
            .Replace("{theme}", themeName)
            .Replace("{n}", Rows.Count.ToString());
        ImportButton.Content = DialogHelper.T("fonts.import");
        SkipButton.Content = DialogHelper.T("fonts.skip");
        BuildRows();
        Guarded(SweepTemp);

        // T983 (user decision 2026-12-25, approved picture sheet3.png): shared DialogFrame look.
        // The row buttons were created before Apply and are reparented into the frame; the logical tree keeps them.
        DialogFrame.Apply(this, "\uF7E5");

        // T983: window buttons only - main button as in DialogWindow (S20.Btn), other buttons BtnOffFill.
        // Inner content (row list, intro, download buttons) is untouched.
        // T1011: both buttons get the shared shape (S20.Btn, 40 high, label clear of the edges).
        ImportWindow.ShapeButton(ImportButton);
        ImportWindow.ShapeButton(SkipButton);
        SkipButton.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
        SkipButton.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
    }

    // S40 sec 1.3d: these never count as missing.
    private static readonly string[] BuiltInFamilies = { FontResolver.AppDefaultFamily, "Roboto", "Roboto Condensed", "Noto Sans CJK SC" };

    // S40 sec 1.3: families the theme's text elements ask for, without built-in ones and ones the theme carries itself.
    public static IReadOnlyList<string> ThemeFamilies(OpenThemeDocument theme, IFontCatalog catalog)
    {
        var fonts = theme.Elements
            .Select(e => e switch
            {
                OpenLabelElement label => label.Font,
                OpenDateTimeElement dateTime => dateTime.Font,
                OpenWeatherElement weather => weather.Font,
                _ => null,
            })
            .OfType<OpenFont>()
            .Where(f => !string.IsNullOrWhiteSpace(f.Family))
            .ToList();
        var embedded = fonts
            .Where(f => f.FontAsset is { } asset && theme.Assets.TryGetValue(asset, out var bytes)
                && catalog.TryLoadAsset(asset, bytes, out _))
            .Select(f => f.Family.Trim());
        return fonts
            .Select(f => f.Family.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(BuiltInFamilies.Concat(embedded), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Empty result = nothing is missing, the caller shows no window (S40 sec 1.5).
    public static IReadOnlyList<MissingFontRow> Detect(IEnumerable<string> referencedFamilies, IFontCatalog catalog) =>
        referencedFamilies
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => !catalog.IsInstalled(f))
            .Select(f => CreateRow(f, catalog))
            .ToList();

    private static MissingFontRow CreateRow(string family, IFontCatalog catalog)
    {
        var match = FontLookAlikes.Find(family);
        var substituteInstalled = match is { IsStatic: true, Substitute: not null } && catalog.IsInstalled(match.Substitute);
        return new MissingFontRow
        {
            Family = family,
            SubstituteName = match?.Substitute,
            CanDownload = match is { IsStatic: true },
            SubstituteInstalled = substituteInstalled,
            Grade = match?.GradeKey is { } gradeKey ? DialogHelper.T(gradeKey) : "",
            Status = substituteInstalled ? DialogHelper.T("fonts.status.installed") : DialogHelper.T("fonts.status.missing"),
        };
    }

    // The fetch runs on the thread pool; the row and the window are updated back on the UI thread.
    private async Task InstallAsync(MissingFontRow row)
    {
        var entry = LookAlikeFontFetcher.Entries.Single(e => e.Substitute == row.SubstituteName);
        if (_fetcher is { } fetcher)
        {
            var result = await Task.Run(() => fetcher.DownloadAsync(entry, _fontsRoot));
            if (!result.Ok)
            {
                ShowMessage(DialogHelper.T(result.ErrorKey!));
                return;
            }
        }
        else
        {
            var bytes = await Task.Run(() => _fetch!(entry.Substitute));
            WriteSupplied(entry, bytes);
        }

        new WpfFontCatalog(_fontsRoot).RegisterAppFonts();
        ThemeThumbnails.ClearCache();
        FontsInstalled?.Invoke();
        row.Status = DialogHelper.T("fonts.status.installed");
        BuildRows();
    }

    // Writes to .tmp first so a partial file is never visible as installed (S40 sec 3.3).
    private void WriteSupplied(FontDownloadEntry entry, byte[] bytes)
    {
        var tempDir = Path.Combine(_fontsRoot, ".tmp");
        var targetDir = Path.Combine(_fontsRoot, entry.Substitute);
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(targetDir);
        var temp = Path.Combine(tempDir, entry.FileName);
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, Path.Combine(targetDir, entry.FileName), overwrite: true);
        }
        finally
        {
            SweepTemp();
        }
    }

    // Leftovers of an interrupted download (S40 sec 7.9).
    private void SweepTemp()
    {
        var tempDir = Path.Combine(_fontsRoot, ".tmp");
        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
    }

    // Copies (never moves) the files that carry a missing family; returns how many (S40 sec 4).
    public int ImportFrom(string folder) =>
        ImportFiles(Directory.EnumerateDirectories(folder).Prepend(folder)
            .SelectMany(d => Directory.EnumerateFiles(d))
            .Where(WpfFontCatalog.IsSupportedFontExtension));

    public int ImportFiles(IEnumerable<string> files)
    {
        var target = Path.Combine(_fontsRoot, "imported");
        var count = 0;
        foreach (var file in files)
        {
            var names = FamilyNames(file);
            var matched = Rows.Where(r => names.Contains(r.Family)).ToList();
            if (matched.Count == 0) continue;
            Directory.CreateDirectory(target);
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            count++;
            foreach (var row in matched) row.Status = DialogHelper.T("fonts.status.installedOriginal");
        }

        if (count > 0)
        {
            new WpfFontCatalog(_fontsRoot).RegisterAppFonts();
            ThemeThumbnails.ClearCache();
            FontsInstalled?.Invoke();
        }
        ShowMessage(count == 0 ? DialogHelper.T("fonts.err.folder") : "");
        BuildRows();
        return count;
    }

    // Family names in every language, alone and with the face name; empty for a file that is not a readable font.
    private static HashSet<string> FamilyNames(string file)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var face = new GlyphTypeface(new Uri(file));
            foreach (var family in face.FamilyNames.Values.Concat(face.Win32FamilyNames.Values))
            {
                names.Add(family);
                foreach (var style in face.Win32FaceNames.Values) names.Add(family + " " + style);
            }
        }
        catch (Exception ex) when (ex is FileFormatException or NotSupportedException or ArgumentException)
        {
            System.Diagnostics.Trace.TraceWarning("unreadable font " + file + ": " + ex.Message);
        }

        return names;
    }

    private void BuildRows()
    {
        RowList.Children.Clear();
        var missing = DialogHelper.T("fonts.status.missing");
        foreach (var row in Rows)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(new TextBlock { Text = row.Family, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = row.Status });
            if (row.SubstituteName is null)
            {
                panel.Children.Add(new TextBlock { Text = DialogHelper.T("fonts.badge") });
                panel.Children.Add(new TextBlock { Text = DialogHelper.T("fonts.none"), TextWrapping = TextWrapping.Wrap });
            }
            else
            {
                var subGrid = new Grid();
                subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                subGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var subText = new TextBlock
                {
                    Text = DialogHelper.T("fonts.substitute").Replace("{name}", row.SubstituteName),
                    MaxWidth = 520,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                };
                Grid.SetColumn(subText, 0);
                subGrid.Children.Add(subText);
                if (row.CanDownload && row.Status == missing)
                {
                    var button = new Button
                    {
                        Content = "",
                        FontSize = 13,
                        Width = 22,
                        Height = 22,
                        Padding = new Thickness(0),
                        Margin = new Thickness(14, 0, 0, 0),
                        ToolTip = DialogHelper.T("fonts.download") + " " + row.SubstituteName,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        HorizontalContentAlignment = HorizontalAlignment.Center,
                        VerticalContentAlignment = VerticalAlignment.Center,
                    };
                    button.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
                    button.MinWidth = 0;
                    button.MinHeight = 0;
                    button.Width = 24;
                    button.Height = 24;
                    button.Padding = new Thickness(0);
                    button.FontSize = 13;
                    button.SetResourceReference(Control.FontFamilyProperty, "IconFont");
                    button.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
                    button.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
                    button.SetResourceReference(Control.BorderBrushProperty, "Brush.Popup.Border");
                    AutomationProperties.SetAutomationId(button, "Fonts.Download");
                    AutomationProperties.SetName(button, DialogHelper.T("fonts.download") + " " + row.SubstituteName);
                    var captured = row;
                    button.Click += async (_, _) => await GuardedAsync(() => InstallAsync(captured));
                    Grid.SetColumn(button, 1);
                    subGrid.Children.Add(button);
                }
                panel.Children.Add(subGrid);
                panel.Children.Add(new TextBlock { Text = row.Grade, TextWrapping = TextWrapping.Wrap });
            }

            RowList.Children.Add(panel);
        }
    }

    // File and network errors are shown in the window; nothing else is swallowed.
    private void Guarded(Action action)
    {
        ShowMessage("");
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            ShowMessage(ex.Message);
        }
    }

    private async Task GuardedAsync(Func<Task> action)
    {
        ShowMessage("");
        try { await action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            ShowMessage(ex.Message);
        }
    }

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessageText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        var supported = DialogHelper.T("fonts.filter.supported");
        var all = DialogHelper.T("fonts.filter.all");
        var picker = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Filter = $"{supported} (*.ttf;*.otf;*.ttc;*.otc)|*.ttf;*.otf;*.ttc;*.otc|{all} (*.*)|*.*",
        };
        if (picker.ShowDialog(this) == true) Guarded(() => ImportFiles(picker.FileNames));
    }

    private void OnSkipClick(object sender, RoutedEventArgs e) => Close();
}
