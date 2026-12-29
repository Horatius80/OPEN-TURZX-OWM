// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;

namespace OpenTurzx.App.Editor.Views;

// S15 P10: status bar items (size, selection, zoom, cursor readout, hint, language/settings/theme buttons).
public partial class StatusBar : UserControl
{
    public StatusBar() => InitializeComponent();

    // Raised before the popup content is shown, so the owner can fill/enable rows.
    public event Action? LangOpening;
    public event Action? ThemeOpening;
    public event Action? SettingsClicked;
    public event Action<string>? LanguagePicked;
    public event Action<string>? ThemePicked;

    public bool IsLanguageMenuOpen => LangPopup.IsOpen;

    // T1064: Name = full row text; Template (null = plain native name) adds the bracket to the native content.
    public void SetLanguages(IEnumerable<(string Tag, string Native, string RowText, DataTemplate? Template)> items)
    {
        LangItems.Children.Clear();
        foreach (var (tag, native, rowText, template) in items)
        {
            var b = new Button { Style = (Style)FindResource("MenuBtn"), Content = native, ContentTemplate = template, Tag = tag };
            AutomationProperties.SetAutomationId(b, "Edt.Status.Lang.Item." + tag);
            AutomationProperties.SetName(b, rowText);
            b.Click += (_, _) => { LangButton.IsChecked = false; LanguagePicked?.Invoke(tag); };
            LangItems.Children.Add(b);
            BalanceSides(b);
        }

        KeepInsideWindow();
    }

    // T1064: MenuBtn keeps a 64 px hint column; language rows have no hint, so the right space mirrors the left one.
    private static void BalanceSides(Button row)
    {
        row.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(row) == 1 && VisualTreeHelper.GetChild(row, 0) is Border { Child: Grid grid })
        {
            // left = icon column + label margin left; right = label margin right + this column.
            var label = grid.Children.OfType<ContentPresenter>().Single();
            grid.ColumnDefinitions[2].MinWidth = grid.ColumnDefinitions[0].Width.Value + label.Margin.Left - label.Margin.Right;
        }
    }

    // Placement=Top starts at the button's left edge; a wider menu shifts left so it stays inside the window.
    private void KeepInsideWindow()
    {
        if (Window.GetWindow(this)?.Content is not FrameworkElement root || LangPopup.Child is not FrameworkElement menu)
        {
            return;
        }

        menu.InvalidateMeasure();
        menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var anchor = LangButton.TranslatePoint(new Point(), root).X;
        var overflow = anchor + menu.DesiredSize.Width - root.ActualWidth;
        LangPopup.HorizontalOffset = overflow > 0 ? -Math.Min(overflow, anchor) : 0;
    }

    public void SetThemeRows(string dark, string light, string system, bool enabled)
    {
        foreach (var (b, text) in new[] { (ThemeDark, dark), (ThemeLight, light), (ThemeSystem, system) })
        {
            b.Content = text;
            AutomationProperties.SetName(b, text);
            b.IsEnabled = enabled;
        }
    }

    private void OnLangOpening(object sender, RoutedEventArgs e) => LangOpening?.Invoke();

    private void OnThemeOpening(object sender, RoutedEventArgs e) => ThemeOpening?.Invoke();

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsClicked?.Invoke();

    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            ThemeButton.IsChecked = false;
            ThemePicked?.Invoke(tag);
        }
    }

    public void SetText(string size, string selection, string zoom, string cursor, string hint, string lang,
        string langName, string settingsName, string themeName)
    {
        Set(SizeText, size);
        Set(SelectionText, selection);
        Set(ZoomText, zoom);
        Set(CursorText, cursor);
        Set(HintText, hint);
        LangCode.Text = lang;
        NameOf(LangButton, langName);
        NameOf(SettingsButton, settingsName);
        NameOf(ThemeButton, themeName);
    }

    // E2 fallback: localised data name (data.<id>.name) of the bound key, else the kind name.
    public static string BoundName(string? key, string kindName) =>
        OpenTurzx.Core.Localization.DataNames.TryOf(key) ?? kindName;

    public void SetCursor(string cursor) => Set(CursorText, cursor);

    public void SetMessage(string text)
    {
        Set(MessageText, text);
        MessageText.ToolTip = string.IsNullOrEmpty(text) ? null : text;
    }

    private static void Set(TextBlock block, string text)
    {
        block.Text = text;
        AutomationProperties.SetName(block, text);
    }

    private static void NameOf(System.Windows.Controls.Control c, string text)
    {
        AutomationProperties.SetName(c, text);
        c.ToolTip = text;
    }
}
