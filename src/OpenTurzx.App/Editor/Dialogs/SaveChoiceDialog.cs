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

/// <summary>fix40c: Save | Save and apply | Cancel choice (code-only, owned, Studio style).</summary>
public sealed class SaveChoiceDialog : Window
{
    /// <summary>0 = cancel, 1 = save, 2 = save and apply.</summary>
    public int Choice { get; private set; }
    /// <summary>true = save / save and apply, false = cancel, null = closed without choice.</summary>
    public bool? Result { get; private set; }

    public SaveChoiceDialog() : this(null, null) { }

    public SaveChoiceDialog(string title, string prompt)
    {
        Title = title ?? DialogHelper.T("edt.dlg.savechoice.title"); Width = 460; MinWidth = 380; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Studio.Bg");
        SetResourceReference(FontFamilyProperty, "Studio.UiFont");
        FontSize = 13; StudioUi.Prepare(this);
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = prompt ?? DialogHelper.T("edt.dlg.savechoice.prompt"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        var row = StudioUi.Row();
        var save = StudioUi.Btn(DialogHelper.T("edt.dlg.savechoice.ok"), true, false, "Edt.Dlg.SaveChoice.Ok");
        var apply = StudioUi.Btn(DialogHelper.T("edt.dlg.savechoice.apply"), false, false, "Edt.Dlg.SaveChoice.Apply");
        var cancel = StudioUi.Btn(DialogHelper.T("edt.dlg.savechoice.cancel"), false, true, "Edt.Dlg.SaveChoice.Cancel");
        AutomationProperties.SetAutomationId(this, "Edt.Dlg.SaveChoice");
        save.Click += (s, e) => { Choice = 1; Result = true; Close(); };
        apply.Click += (s, e) => { Choice = 2; Result = true; Close(); };
        cancel.Click += (s, e) => { Choice = 0; Result = false; Close(); };
        row.Children.Add(save); row.Children.Add(apply); row.Children.Add(cancel);
        sp.Children.Add(row);
        Content = sp;
        save.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); var saveWidth = save.DesiredSize.Width - save.Margin.Left - save.Margin.Right; var saveMargin = save.Margin;
        // T989 (user decision 2026-12-25, approved sheet3.png): shared dialog frame; close is Close(), same as the old system close (Result stays null).
        // T1008 (user decision 2026-12-26, approved overview-1/2.png): Save icon E74E in Font.SystemIcons.
        DialogFrame.Apply(this, "\uE74E", null, "Font.SystemIcons");
        save.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn"); save.Height = 36; save.FontSize = 16; save.Margin = saveMargin; save.MinWidth = saveWidth; save.Focusable = false; save.Cursor = Cursors.Hand;
        foreach (var b in row.Children.OfType<Button>())
        {
            if (b == save) continue;
            // T1008 (user decision 2026-12-26): grey buttons = DialogWindow secondary look (S20.Btn, corner radius 4).
            // S20.Btn has no size, focus or cursor setters: keep what the button had before the restyle.
            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var width = b.DesiredSize.Width - b.Margin.Left - b.Margin.Right; var margin = b.Margin;
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
            b.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
            b.Height = 36; b.FontSize = 16; b.Margin = margin; b.MinWidth = width; b.Focusable = false; b.Cursor = Cursors.Hand;
        }
    }
}
