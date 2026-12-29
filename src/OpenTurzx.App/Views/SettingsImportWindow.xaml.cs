// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App.Views;

// S09 sec 7.1 (SImp, F29). All text comes from the language pack; logic stays in SettingsImportViewModel.
public partial class SettingsImportWindow : Window
{
    private readonly SettingsImportViewModel _vm;
    private readonly LocalizationService _loc;

    public SettingsImportWindow(SettingsImportViewModel vm, LocalizationService loc)
    {
        _vm = vm;
        _loc = loc;
        InitializeComponent();
        ApplyText();
        BuildRows();
        // T984 (user decision 2026-12-25): shared DialogFrame look; Apply last so the frame grows the final size.
        var close = OpenTurzx.App.Dialogs.DialogFrame.Apply(this, "\uF15A");
        AutomationProperties.SetName(close, _loc.Get("common.close.btn"));
        RestyleButtons(ConfirmButton, CancelButton);
    }

    // T984/T1010: both buttons = shared S20.Btn shape (CheckS21.xaml); Cancel = off fill/ink via live resource references.
    private static void RestyleButtons(Button main, Button off)
    {
        ImportWindow.ShapeButton(main);
        ImportWindow.ShapeButton(off);
        off.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
        off.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
    }

    private void ApplyText()
    {
        Title = _loc.Get("simp.title");
        SetText(FileText, "simp.file.label");
        SetButton(ConfirmButton, "simp.confirm.btn");
        SetButton(CancelButton, "common.cancel.btn");
        AutomationProperties.SetName(PreviewList, _loc.Get("simp.preview.label"));
        ConfirmButton.IsEnabled = _vm.CanConfirm;

        if (!_vm.Readable)
        {
            SetText(ErrorText, "simp.error.import");
            ErrorText.Visibility = Visibility.Visible;
        }
    }

    private void BuildRows()
    {
        var oldLabel = _loc.Get("simp.old.label");
        var newLabel = _loc.Get("simp.new.label");
        foreach (var row in _vm.Rows)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // T1046: stock WPF tick is fixed dark and invisible on the dark theme; use the app's shared S21.Check (CheckS21.xaml, merged by DialogFrame).
            var field = FieldText(row.Field);
            var include = new CheckBox { Content = field,IsChecked = row.Include, VerticalAlignment = VerticalAlignment.Center };
            include.SetResourceReference(FrameworkElement.StyleProperty, "S21.Check");
            AutomationProperties.SetName(include, field);
            var captured = row;
            include.Checked += (_, _) => captured.Include = true;
            include.Unchecked += (_, _) => captured.Include = false;

            var oldText = new TextBlock { Text = row.Old ?? string.Empty, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            var newText = new TextBlock { Text = row.New ?? string.Empty, Margin = new Thickness(8, 0, 8, 0), TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(oldText, 1);
            Grid.SetColumn(newText, 2);
            grid.Children.Add(include);
            grid.Children.Add(oldText);
            grid.Children.Add(newText);

            var item = new ListBoxItem { Content = grid, Focusable = false };
            AutomationProperties.SetName(item, $"{field}, {oldLabel} {row.Old}, {newLabel} {row.New}");
            PreviewList.Items.Add(item);
        }
    }

    private string FieldText(string field)
    {
        var text = _loc.Get("simp.field." + field);
        return text.StartsWith("[!", StringComparison.Ordinal) && text.EndsWith(']') ? field : text;
    }

    private void SetText(TextBlock block, string key)
    {
        var text = _loc.Get(key);
        block.Text = text;
        AutomationProperties.SetName(block, text);
    }

    private void SetButton(Button button, string key)
    {
        var text = _loc.Get(key);
        button.Content = text;
        AutomationProperties.SetName(button, text);
    }

    private async void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        await _vm.ConfirmAsync();
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _vm.Cancel();
        Close();
    }
}
