// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Input;
using OpenTurzx.App.Dialogs;

namespace OpenTurzx.App.Views;

// Hosts AboutView; the title follows the localized About label.
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            Title = (DataContext as ShellModel)?["nav.about.label"] ?? "";
        };

        // T983 (user decision 2026-12-25, approved picture sheet3.png): shared DialogFrame look.
        DialogFrame.Apply(this, "\uF4A4");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        base.OnKeyDown(e);
    }
}
