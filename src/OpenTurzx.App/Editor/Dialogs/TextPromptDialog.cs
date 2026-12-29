// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs;

/// <summary>Small code-only single-line text prompt (rename).</summary>
public sealed class TextPromptDialog : Window
{
    private readonly TextBox _box;
    public string Value { get; private set; }
    /// <summary>true = Ok, false = Cancel, null = closed without choice.</summary>
    public bool? Result { get; private set; }

    public TextPromptDialog() : this(null, null, null) { }

    public TextPromptDialog(string title, string prompt, string initial)
    {
        Title = title ?? DialogHelper.T("edt.dlg.textprompt.title"); Width = 420; MinWidth = 340; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Studio.Bg");
        SetResourceReference(FontFamilyProperty, "Studio.UiFont");
        FontSize = 13; StudioUi.Prepare(this);
        AutomationProperties.SetAutomationId(this, "Edt.Dlg.TextPrompt");
        var sp = new StackPanel { Margin = new Thickness(18) };
        string label = prompt ?? DialogHelper.T("edt.dlg.textprompt.text.label");
        sp.Children.Add(new TextBlock { Text = label });
        _box = new TextBox { Text = initial ?? "", Margin = new Thickness(0, 6, 0, 14), MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
        var eb = StudioUi.Style("EditBox");
        if (eb != null) _box.Style = eb;
        AutomationProperties.SetAutomationId(_box, "Edt.Dlg.TextPrompt.Text");
        AutomationProperties.SetName(_box, label);
        sp.Children.Add(_box);
        var row = StudioUi.Row();
        var ok = StudioUi.Btn(DialogHelper.T("edt.dlg.textprompt.ok"), true, false, "Edt.Dlg.TextPrompt.Ok");
        var cancel = StudioUi.Btn(DialogHelper.T("edt.dlg.textprompt.cancel"), false, true, "Edt.Dlg.TextPrompt.Cancel");
        ok.Click += (s, e) => { Value = _box.Text; Result = true; Close(); };
        cancel.Click += (s, e) => { Result = false; Close(); };
        row.Children.Add(ok); row.Children.Add(cancel);
        sp.Children.Add(row);
        Content = sp;

        // T988 (user decision 2026-12-25, approved sheet3.png): shared dialog frame; the close button is Close(), same as the old system close (Result stays null).
        ok.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var okWidth = ok.DesiredSize.Width - ok.Margin.Left - ok.Margin.Right;
        var okMargin = ok.Margin;
        // T1007 (user decision 2026-12-26, approved overview-1/2.png): rename icon E8AC in Font.SystemIcons, same as RailView.xaml:161.
        DialogFrame.Apply(this, "\uE8AC", null, "Font.SystemIcons");
        ok.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
        // S20.Btn has no size, focus or cursor setters: keep what the button had before the restyle.
        ok.Height = 36; ok.FontSize = 16; ok.Margin = okMargin; ok.MinWidth = okWidth;
        ok.Focusable = false; ok.Cursor = Cursors.Hand;
        foreach (var b in row.Children.OfType<Button>())
        {
            if (b == ok) continue;
            // T1007 (user decision 2026-12-26): grey buttons = DialogWindow secondary look (S20.Btn, CheckS21.xaml):
            // fill/ink + corner radius 4 (not the rounder DlgButton template, 7).
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.BorderBrushProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
            b.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
            b.Height = 36; b.FontSize = 16; b.MinWidth = 84;
            b.Padding = new Thickness(16, 0, 16, 0);
            b.Margin = new Thickness(8, 0, 0, 0);
            b.Cursor = Cursors.Hand;
        }
        Loaded += (s, e) => { if (ShowActivated) { _box.Focus(); _box.SelectAll(); } };
    }
}
