// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenTurzx.App.Views;

namespace OpenTurzx.App.Dialogs;

// View only: it shows what the caller passes in and reports what the user asks for. It neither downloads nor installs.
// Later, Skip and Cancel close the window after raising their event; Apply and OpenReleasePage leave it open.
// The frame's close button, Esc and Alt+F4 mean Cancel during progress and Later otherwise. Close() raises nothing.
public partial class UpdateWindow : Window
{
    private const long BytesPerMiB = 1048576;

    private readonly InfoLoc _loc = new();
    private bool _inProgress;

    public UpdateWindow()
    {
        InitializeComponent();
        Title = _loc["set.section.update.label"];
        WhatsNew.Text = _loc["update.whatsnew.label"];
        Note.Text = _loc["update.restart.note"];
        AutomationProperties.SetName(LogScroll, WhatsNew.Text);
        Setup(SkipButton, "update.skip.btn", primary: false);
        Setup(LaterButton, "update.later.btn", primary: false);
        Setup(CancelButton, "dlg.btn.cancel", primary: false);
        Setup(ApplyButton, "update.apply.btn", primary: true);
        Setup(OpenPageButton, "banner.update.open.btn", primary: true);
        KeyDown += OnKeyDown;
        var close = DialogFrame.Apply(this, "\uE896", Dismiss, fontKey: "Font.SystemIcons");
        AutomationProperties.SetName(close, _loc["common.close.btn"]);
    }

    public event EventHandler? Skip;
    public event EventHandler? Later;
    public event EventHandler? Apply;
    public event EventHandler? Cancel;
    public event EventHandler? OpenReleasePage;

    public void ShowOffer(string version, string installedVersion, long sizeBytes, string changelog)
    {
        var size = string.Create(CultureInfo.InvariantCulture, $"{sizeBytes / BytesPerMiB} MiB");
        Heading.Text = Fill("update.available.link", "{version}", version);
        Versions.Text = Fill("update.installed.label", "{version}", installedVersion) + " · " + Fill("update.size.label", "{size}", size);
        Changelog.Text = changelog;
        LogScroll.ScrollToTop();
        ShowState(progress: false, error: false);
    }

    // The percent is not drawn; it is the bar's value, which screen readers read.
    public void ShowDownloading(long doneBytes, long totalBytes)
    {
        var amounts = string.Create(CultureInfo.InvariantCulture, $" {doneBytes / BytesPerMiB} / {totalBytes / BytesPerMiB} MiB");
        var percent = totalBytes > 0 ? Math.Clamp(doneBytes * 100 / totalBytes, 0, 100) : 0;
        ShowProgress("update.downloading", amounts, percent);
    }

    public void ShowChecking() => ShowProgress("splash.cat.checking", string.Empty, 100);

    public void ShowPreparing() => ShowProgress("update.preparing", string.Empty, 100);

    // sentence: one localized plain sentence; the header of the last offer stays.
    public void ShowError(string sentence)
    {
        ErrorText.Text = sentence;
        ShowState(progress: false, error: true);
    }

    private void ShowProgress(string key, string amounts, double percent)
    {
        var label = _loc[key];
        ProgressText.Text = label + amounts;
        AutomationProperties.SetName(Bar, label);
        Bar.Value = percent;
        ShowState(progress: true, error: false);
    }

    private void ShowState(bool progress, bool error)
    {
        _inProgress = progress;
        WhatsNew.Visibility = LogFrame.Visibility = Changelog.Visibility = Note.Visibility = Visible(!error);
        ErrorText.Visibility = Visible(error);
        ProgressPanel.Visibility = CancelButton.Visibility = Visible(progress);
        SkipButton.Visibility = ApplyButton.Visibility = Visible(!progress && !error);
        LaterButton.Visibility = Visible(!progress);
        OpenPageButton.Visibility = Visible(error);
    }

    private static Visibility Visible(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private string Fill(string key, string placeholder, string value) => _loc[key].Replace(placeholder, value, StringComparison.Ordinal);

    private void Setup(Button button, string key, bool primary)
    {
        button.Content = _loc[key];
        Views.ImportWindow.ShapeButton(button);
        if (primary) return;
        button.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
        button.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
    }

    private void Dismiss() => RaiseAndClose(_inProgress ? Cancel : Later);

    private void RaiseAndClose(EventHandler? handler)
    {
        handler?.Invoke(this, EventArgs.Empty);
        Close();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape && !(e.Key == Key.System && e.SystemKey == Key.F4)) return;
        e.Handled = true;
        Dismiss();
    }

    private void OnSkip(object sender, RoutedEventArgs e) => RaiseAndClose(Skip);

    private void OnLater(object sender, RoutedEventArgs e) => RaiseAndClose(Later);

    private void OnCancel(object sender, RoutedEventArgs e) => RaiseAndClose(Cancel);

    private void OnApply(object sender, RoutedEventArgs e) => Apply?.Invoke(this, EventArgs.Empty);

    private void OnOpenPage(object sender, RoutedEventArgs e) => OpenReleasePage?.Invoke(this, EventArgs.Empty);
}
