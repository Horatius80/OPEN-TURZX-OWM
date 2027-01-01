// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Views;

// S20 device sub-page "Zarizeni". Hosted by MainWindow; DataContext = DeviceSubPageViewModel.
public partial class DeviceSubPageView : UserControl
{
    private object? _hidden;
    private DeviceSubPageViewModel? _vm;

    public DeviceSubPageView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => Hook(DataContext as DeviceSubPageViewModel);
        Unloaded += (_, _) => Unhook();
        // A collapsed sub-page leaves the visual/automation tree (S20: its controls must be gone after Zpet/disconnect).
        IsVisibleChanged += (_, _) =>
        {
            if (Visibility == Visibility.Collapsed && Content is not null) { _hidden = Content; Content = null; }
            else if (Visibility == Visibility.Visible && Content is null) { Content = _hidden; _hidden = null; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !FolderBox.IsDropDownOpen) { OnBack(this, e); e.Handled = true; }
        };
    }

    // Raised by Zpet / Esc; the host shows the Device page again.
    public event EventHandler? BackRequested;

    private void OnBack(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void OnRootChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is DeviceSubPageViewModel vm && FolderBox.SelectedIndex >= 0) _ = vm.SelectRootAsync(FolderBox.SelectedIndex);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Hook(e.NewValue as DeviceSubPageViewModel);
        StatusText.Text = string.Empty;
    }

    private void Hook(DeviceSubPageViewModel? vm)
    {
        if (ReferenceEquals(vm, _vm)) return;
        Unhook();
        if (vm is null) return;
        _vm = vm;
        vm.PropertyChanged += OnVmChanged;
        vm.ReturnRequested += OnReturnRequested;
        vm.Attach(); // last: may raise ReturnRequested, and the host then clears DataContext
    }

    private void Unhook()
    {
        if (_vm is null) return;
        _vm.PropertyChanged -= OnVmChanged;
        _vm.ReturnRequested -= OnReturnRequested;
        _vm.Detach();
        _vm = null;
    }

    private void OnReturnRequested(object? sender, EventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceSubPageViewModel.StatusKey) && sender is DeviceSubPageViewModel vm)
            StatusText.Text = vm.StatusKey is { } key ? InfoLoc.Shared?.Get(key) ?? key : string.Empty;
    }
}
