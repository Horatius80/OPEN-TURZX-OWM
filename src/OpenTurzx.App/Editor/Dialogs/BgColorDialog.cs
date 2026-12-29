// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs;

/// <summary>Background colour prompt: colour picker (with alpha) plus a Transparent shortcut.</summary>
public sealed class BgColorDialog : Window
{
    private readonly ColorPickerControl _picker;
    public Color Value { get; private set; }
    /// <summary>true = Ok or Transparent, false = Cancel, null = closed without choice.</summary>
    public bool? Result { get; private set; }

    public BgColorDialog()
    {
        Title = DialogHelper.T("edt.dlg.bgcolor.title"); Width = 360; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Studio.Bg");
        SetResourceReference(FontFamilyProperty, "Studio.UiFont");
        FontSize = 13; StudioUi.Prepare(this);
        AutomationProperties.SetAutomationId(this, "Edt.Dlg.BgColor");
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(new TextBlock { Text = DialogHelper.T("edt.dlg.bgcolor.title"), Margin = new Thickness(0, 0, 0, 8) });
        _picker = new ColorPickerControl { Value = Colors.Black, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 120, Height = 32, Margin = new Thickness(0, 0, 0, 14) };
        sp.Children.Add(_picker);
        var row = StudioUi.Row();
        var ok = StudioUi.Btn(DialogHelper.T("edt.dlg.bgcolor.ok"), true, false, "Edt.Dlg.BgColor.Ok");
        var tr = StudioUi.Btn(DialogHelper.T("edt.dlg.bgcolor.transparent"), false, false, "Edt.Dlg.BgColor.Transparent");
        var cancel = StudioUi.Btn(DialogHelper.T("edt.dlg.bgcolor.cancel"), false, true, "Edt.Dlg.BgColor.Cancel");
        ok.Click += (s, e) => { Value = _picker.Value; Result = true; Close(); };
        tr.Click += (s, e) => { Value = Color.FromArgb(0, 0, 0, 0); Result = true; Close(); };
        cancel.Click += (s, e) => { Result = false; Close(); };
        row.Children.Add(ok); row.Children.Add(tr); row.Children.Add(cancel);
        sp.Children.Add(row);
        Content = sp;

        // T988 (user decision 2026-12-25, approved sheet3.png): shared dialog frame; the close button is Close(), same as the old system close (Result stays null).
        ok.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var okWidth = ok.DesiredSize.Width - ok.Margin.Left - ok.Margin.Right;
        var okMargin = ok.Margin;
        // T1014 (user decision 2026-12-26, approved overview-1/2.png): background colour rail icon = color palette F2F6.
        DialogFrame.Apply(this, "\uF2F6");
        ok.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
        // S20.Btn has no size, focus or cursor setters: keep what the button had before the restyle.
        ok.Height = 36; ok.FontSize = 16; ok.Margin = okMargin; ok.MinWidth = okWidth;
        ok.Focusable = false; ok.Cursor = Cursors.Hand;
        foreach (var b in row.Children.OfType<Button>())
        {
            if (b == ok) continue;
            b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.BorderBrushProperty, "S18.Br.BtnOffFill");
            b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
            // T1014: secondary buttons use the same corner radius as the main S20 button (4), not the old DlgButton radius 7.
            if (b.Template is ControlTemplate template)
            {
                var newTemplate = new ControlTemplate(typeof(Button));
                var bdFactory = new FrameworkElementFactory(typeof(Border), "bd");
                bdFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
                bdFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
                bdFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
                bdFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
                bdFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
                var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
                cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
                bdFactory.AppendChild(cpFactory);
                newTemplate.VisualTree = bdFactory;
                b.Template = newTemplate;
            }
        }
    }
}
