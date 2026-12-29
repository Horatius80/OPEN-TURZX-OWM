// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs;

/// <summary>T45b/T1004: Save and apply | Save | Close without changes | Stay prompt for unsaved changes (code-only, owned, Studio style).</summary>
public sealed class UnsavedPromptDialog : Window
{
    /// <summary>0 = stay (also X / Esc), 1 = save, 2 = close without changes, 3 = save and apply.</summary>
    public int Choice { get; private set; }
    /// <summary>true = save, apply or discard, false = stay, null = closed without choice.</summary>
    public bool? Result { get; private set; }
    /// <summary>Theme named in the question; null or empty = the general question.</summary>
    public string ThemeName
    {
        get => _themeName;
        set { _themeName = value; _body.Text = _prompt ?? BodyText(value); }
    }
    private string _themeName;
    private readonly string _prompt;
    private readonly TextBlock _body;
    private const double TextWidth = 461; // picture: 569 window - 60 frame - 2 x 24 margin

    private static string BodyText(string name) => string.IsNullOrWhiteSpace(name)
        ? DialogHelper.T("edt.dlg.unsaved.prompt")
        : DialogHelper.T("edt.dlg.unsaved.ask").Replace("{name}", name);

    public UnsavedPromptDialog() : this(null, null) { }

    public UnsavedPromptDialog(string title, string prompt)
    {
        Title = title ?? DialogHelper.T("edt.dlg.unsaved.title"); SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
        StudioUi.Prepare(this);
        // T1004 (user decision 2026-12-26, approved sheet.png): body, text and button metrics of the picture (569 px wide window).
        SetResourceReference(BackgroundProperty, "Brush.Window.Bg");
        SetResourceReference(ForegroundProperty, "Brush.Window.Fg");
        SetResourceReference(FontFamilyProperty, "BodyFont");
        var sp = new StackPanel { Margin = new Thickness(24, 22, 24, 24), MinWidth = TextWidth };
        _prompt = prompt;
        _body = new TextBlock { Text = prompt ?? BodyText(null), TextWrapping = TextWrapping.Wrap, FontSize = 18, LineHeight = 25, Margin = new Thickness(0, 0, 0, 28), MaxWidth = TextWidth, HorizontalAlignment = HorizontalAlignment.Left };
        _body.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Window.Fg");
        sp.Children.Add(_body);
        // Equal cells that grow only when the longest button text does not fit; the negative margin cancels the outer button margins.
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-12, -12, 0, 0) };
        Button Answer(string key, int choice, bool result, bool cancel, string id)
        {
            var b = StudioUi.Btn(DialogHelper.T(key), false, cancel, id);
            b.Margin = new Thickness(12, 12, 0, 0);
            b.Click += (s, e) => { Choice = choice; Result = result; Close(); };
            grid.Children.Add(b);
            return b;
        }
        var apply = Answer("edt.dlg.savechoice.apply", 3, true, false, "Edt.Dlg.Unsaved.Apply");
        Answer("edt.dlg.savechoice.ok", 1, true, false, "Edt.Dlg.Unsaved.Save");
        Answer("edt.dlg.unsaved.closediscard", 2, true, false, "Edt.Dlg.Unsaved.Discard");
        Answer("edt.dlg.unsaved.stay", 0, false, true, "Edt.Dlg.Unsaved.Stay");
        AutomationProperties.SetAutomationId(this, "Edt.Dlg.Unsaved");
        sp.Children.Add(grid);
        Content = sp;
        // T989 (user decision 2026-12-25, approved sheet3.png): shared dialog frame; close is Close(), same as the old system close (Result stays null).
        // T1008 (user decision 2026-12-26, approved overview-1/2.png): Save icon E74E in Font.SystemIcons.
        DialogFrame.Apply(this, "\uE74E", null, "Font.SystemIcons");
        var font = TryFindResource("BodyFont") as FontFamily ?? FontFamily;
        foreach (var b in grid.Children.OfType<Button>())
        {
            // T1008 (user decision 2026-12-26): grey buttons = DialogWindow secondary look (S20.Btn, corner radius 4); the primary keeps the accent.
            if (b != apply) // the primary takes the S20.Btn default fill and text (accent in sheet.png)
            {
                b.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
                b.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
            }
            b.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
            b.Height = 40; b.FontSize = 19; b.Focusable = false; b.Cursor = Cursors.Hand;
            // S20.Btn ignores Padding: the side padding of the picture (18 px) goes into MinWidth.
            var text = new TextBlock { Text = (string)b.Content, FontFamily = font, FontSize = 19 };
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            b.MinWidth = Math.Ceiling(text.DesiredSize.Width) + 36;
        }
    }
}
