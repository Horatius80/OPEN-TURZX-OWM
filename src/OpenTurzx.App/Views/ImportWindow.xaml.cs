// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App.Views;

// S09 sec 6.2 Imp dialog (F26). All text comes from the language pack; logic stays in ImportViewModel.
// Optional picker seam feeds AddFiles/AddFolder; the import run itself is started off the UI thread.
public partial class ImportWindow : Window
{
    private readonly ImportViewModel _vm;
    private readonly LocalizationService _loc;
    private readonly IThemeFilePicker? _picker;

    public ImportWindow(ImportViewModel vm, LocalizationService loc, IThemeFilePicker? picker = null)
    {
        _vm = vm;
        _loc = loc;
        _picker = picker;
        InitializeComponent();
        ApplyText();
        Refresh();
        _vm.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Refresh));
        Closed += (_, _) => _vm.Cancel();
        // T984 (user decision 2026-12-25): shared DialogFrame look; Apply last so the frame grows the final size.
        var close = OpenTurzx.App.Dialogs.DialogFrame.Apply(this, "\uF15A");
        AutomationProperties.SetName(close, _loc.Get("common.close.btn"));
        RestyleButtons(StartButton, CancelButton);
    }

    // T984/T1010: all buttons = shared S20.Btn shape (CheckS21.xaml); other than main = off fill/ink via live resource references.
    private void RestyleButtons(Button main, Button off)
    {
        ShapeButton(main);
        foreach (var b in new[] { FileButton, FolderButton, off })
        {
            ShapeButton(b);
            // The local off fill/ink hides the style's disabled look, so dim a disabled secondary button.
            b.Opacity = b.IsEnabled ? 1 : 0.5;
            b.IsEnabledChanged += (_, _) => b.Opacity = b.IsEnabled ? 1 : 0.5;
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
        }
    }

    // T1010: S20.Btn's template ignores Padding, so the minimum width keeps 18 px beside a long label.
    internal static void ShapeButton(Button b)
    {
        b.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
        b.FontSize = 19;
        b.Height = 40;
        b.MinWidth = 120;
        // Measure once loaded: only then are the inherited font and DPI the ones the label is drawn with.
        b.Loaded += (_, _) =>
        {
            var label = new FormattedText(b.Content as string ?? "", System.Globalization.CultureInfo.InvariantCulture, b.FlowDirection,
                new Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch), b.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(b).PixelsPerDip);
            b.MinWidth = Math.Max(120, Math.Ceiling(label.Width) + 36);
        };
    }

    private void ApplyText()
    {
        Title = _loc.Get("imp.title");
        SetButton(FileButton, "imp.source.file.btn");
        SetButton(FolderButton, "imp.source.folder.btn");
        SetButton(StartButton, "imp.start.btn");
        SetButton(CancelButton, "imp.cancel.btn");
        var conflict = _loc.Get("imp.conflict.label");
        ConflictText.Text = conflict;
        AutomationProperties.SetName(ConflictText, conflict);
        AutomationProperties.SetName(ItemList, _loc.Get("imp.list.label"));
        AutomationProperties.SetName(ProgressBar1, _loc.Get("imp.progress.label"));
        AutomationProperties.SetName(SummaryBox, _loc.Get("imp.summary.label"));
    }

    private void Refresh()
    {
        ItemList.Items.Clear();
        foreach (var item in _vm.Items)
        {
            var text = item.Conflict ? _loc.Get("imp.item.conflict.marker") + " " + item.Path : item.Path;
            var row = new ListBoxItem { Content = text, Focusable = false };
            AutomationProperties.SetName(row, text);
            ItemList.Items.Add(row);
        }

        double target = _vm.Progress;
        double current = ProgressBar1.ReadLocalValue(System.Windows.Controls.Primitives.RangeBase.ValueProperty) is double v ? v : ProgressBar1.Value;
        if (current != target)
        {
            var dur = target < current || target >= 100 ? TimeSpan.Zero : TimeSpan.FromSeconds(0.3);
            OpenTurzx.App.Motion.UiMotion.Animate(ProgressBar1, System.Windows.Controls.Primitives.RangeBase.ValueProperty, target, dur,
                new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut });
        }
        var lines = _vm.Summary.Concat(_vm.IsRunning ? Array.Empty<string>() : _vm.Errors.Where(e => !_vm.Summary.Contains(e)));
        SummaryBox.Text = string.Join(Environment.NewLine, lines);
        StartButton.IsEnabled = _vm.CanStart;
        CancelButton.IsEnabled = _vm.IsRunning;
        FileButton.IsEnabled = !_vm.IsRunning;
        FolderButton.IsEnabled = !_vm.IsRunning;
    }

    private void OnFileClick(object sender, RoutedEventArgs e)
    {
        if (_picker is { } p) _vm.AddFiles(p.PickImportFiles());
    }

    private void OnFolderClick(object sender, RoutedEventArgs e)
    {
        if (_picker?.PickImportFolder() is { } folder) _vm.AddFolder(folder);
    }

    private async void OnStartClick(object sender, RoutedEventArgs e) => await Task.Run(() => _vm.StartAsync());

    private void OnCancelClick(object sender, RoutedEventArgs e) => _vm.Cancel();

    // Idle: the IsCancel button is disabled, so Esc closes the window; running: fall through to the cancel button.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_vm.IsRunning)
        {
            e.Handled = true;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }

    private void SetButton(Button button, string key)
    {
        var text = _loc.Get(key);
        button.Content = text;
        AutomationProperties.SetName(button, text);
    }
}
