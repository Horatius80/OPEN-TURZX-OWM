// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App.Views;

// S09 sec 5 Weather dialog (Wx). All text comes from the language pack; logic stays in WeatherViewModel.
// The stored API key is never read back into a control: the PasswordBox only holds a newly typed key.
public partial class WeatherWindow : Window
{
    private readonly WeatherViewModel _vm;
    private LocalizationService _loc;
    private readonly Button _close;

    public WeatherWindow(WeatherViewModel vm, LocalizationService loc)
    {
        _vm = vm;
        _loc = loc;
        InitializeComponent();
        ApplyText();
        // T985 (user decision 2026-12-25): shared dialog frame; onClose=null keeps the old system-close semantics.
        _close = DialogFrame.Apply(this, "\uF881");
        NameOf(_close, "common.close.btn");
        // S21.BtnBlue (from XAML) is based on S20.Btn and shrinks long captions; only the fill differs from the main button look.
        SaveButton.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnFill");
        foreach (var b in new[] { TestButton, ClearButton, RefreshButton, CancelButton })
        {
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
        }

        SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(SettingsStoreAdapter sender, LocalizationService loc)
    {
        if (!Dispatcher.HasShutdownStarted)
        {
            Dispatcher.Invoke(() =>
            {
                _loc = loc;
                ApplyLanguage();
                NameOf(_close, "common.close.btn");
            });
        }
    }

    private void ApplyText()
    {
        FillRefreshChoices();
        ApplyLanguage();
    }

    // Relabels only, so it is safe on an open window: typed key and combo selections stay.
    private void ApplyLanguage()
    {
        Title = _loc.Get("wx.title");
        TitleText.Text = _loc.Get("wx.title");
        KeyLabel.Text = _loc.Get("wx.key.label");
        RefreshEveryLabel.Text = _loc.Get("wx.refresh.every");

        SetButton(RevealCheck, "wx.key.reveal.btn");
        SetButton(TestButton, "wx.key.test.btn");
        SetButton(KeyLink, "wx.key.link");
        SetButton(ClearButton, "wx.key.clear.btn");
        SetButton(RefreshButton, "wx.refresh.btn");
        SetButton(SaveButton, "wx.save.btn");
        SetButton(CancelButton, "common.cancel.btn");

        NameOf(KeyBox, "wx.key.label");
        NameOf(RefreshEveryBox, "wx.refresh.every");

        ShowStatus(_loc.Get(_vm.StatusKey));
    }

    private bool _fillingRefresh;

    private void FillRefreshChoices()
    {
        _fillingRefresh = true;
        try
        {
            RefreshEveryBox.ItemsSource = _vm.RefreshChoices;
            RefreshEveryBox.SelectedItem = _vm.RefreshMinutes;
        }
        finally
        {
            _fillingRefresh = false;
        }
    }

    private void OnRefreshEveryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_fillingRefresh && RefreshEveryBox.SelectedItem is int minutes)
        {
            _vm.SetRefreshMinutes(minutes);
        }
    }

    private void ShowStatus(string text)
    {
        StatusText.Text = text;
        AutomationProperties.SetName(StatusText, text);
    }

    private void SetButton(ContentControl button, string key)
    {
        var text = _loc.Get(key);
        button.Content = text;
        AutomationProperties.SetName(button, text);
    }

    private void NameOf(DependencyObject element, string key) =>
        AutomationProperties.SetName(element, _loc.Get(key));



    private void OnRevealClick(object sender, RoutedEventArgs e)
    {
        // Shows only the key typed in this session, never the stored one.
        var show = KeyPeek.Visibility != Visibility.Visible;
        KeyPeek.Text = show ? KeyBox.Password : string.Empty;
        KeyPeek.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnTestKeyClick(object sender, RoutedEventArgs e)
    {
        await _vm.TestKeyAsync(KeyBox.Password);
        ShowStatus(_loc.Get(_vm.StatusText));
    }

    private void OnKeyLinkClick(object sender, RoutedEventArgs e) => _vm.OpenKeyLink();

    private async void OnClearKeyClick(object sender, RoutedEventArgs e)
    {
        if (await _vm.ClearKeyAsync())
        {
            KeyBox.Password = string.Empty;
            KeyPeek.Text = string.Empty;
            ShowStatus(_loc.Get(_vm.StatusKey));
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (KeyBox.Password.Length != 0)
        {
            var result = _vm.SetKeyInput(KeyBox.Password);
            if (!result.Accepted)
            {
                ShowStatus(_loc.Get(result.ErrorKey ?? "wx.error.key-length"));
                return;
            }
        }

        // Always use localized OWM descriptions; visual icon/text options live on the weather theme element.
        _vm.SaveTextMode("localized");

        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
}
