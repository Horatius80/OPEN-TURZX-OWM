// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs
{
    /// <summary>New theme: resolution presets or custom W/H plus name.</summary>
    public partial class NewThemeDialog : Window
    {
        // Replace App.DeviceName / DeviceW / DeviceH (static in the original App): set by the caller before Show.
        public static string DeviceName = "TURZX";
        public static int DeviceW = 1920, DeviceH = 480;
        // Replace ThemeFactory.MinSize / MaxSize (original Core.Edit factory).
        private const int MinSize = 16, MaxSize = 4096;

        public int ThemeWidth { get; private set; }
        public int ThemeHeight { get; private set; }
        public string ThemeName { get; private set; }
        // No colour field any more; fixed default #202020 kept for the current Editor caller (removed in slice C).
        public Color BackColor { get; } = Color.FromArgb(255, 0x20, 0x20, 0x20);
        private readonly List<string> _existing;
        /// <summary>true = Ok, false = Cancel, null = closed without choice.</summary>
        public bool? Result { get; private set; }

        public NewThemeDialog() : this(null) { }

        public NewThemeDialog(IEnumerable<string> existingNames)
        {
            _existing = existingNames == null ? new List<string>() : existingNames.ToList();
            InitializeComponent();
            DeviceLabel.Text = DeviceName + " - " + DeviceW + " x " + DeviceH;
            if (DeviceH > DeviceW) OrientV.IsChecked = true; else OrientH.IsChecked = true;   // default = device size as given (landscape today)
            // T985 (user decision 2026-12-25): shared dialog frame; onClose=Close() keeps the old system-close semantics (Result stays null).
            OkBtn.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var okWidth = OkBtn.DesiredSize.Width - OkBtn.Margin.Left - OkBtn.Margin.Right;
            var okMargin = OkBtn.Margin;
            CancelBtn.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            var cancelWidth = CancelBtn.DesiredSize.Width - CancelBtn.Margin.Left - CancelBtn.Margin.Right;
            var cancelMargin = CancelBtn.Margin;
            DialogFrame.Apply(this, "\uE8A5", Close, "Font.SystemIcons");
            OkBtn.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
            // S20.Btn has no size setters: keep the size the button had before the restyle.
            OkBtn.Height = 36;
            OkBtn.FontSize = 16;
            OkBtn.Margin = okMargin;
            OkBtn.MinWidth = okWidth;
            CancelBtn.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            CancelBtn.SetResourceReference(Control.BorderBrushProperty, "S18.Br.BtnOffFill");
            CancelBtn.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
            CancelBtn.SetResourceReference(FrameworkElement.StyleProperty, "S20.Btn");
            CancelBtn.Height = 36;
            CancelBtn.FontSize = 16;
            CancelBtn.Margin = cancelMargin;
            CancelBtn.MinWidth = cancelWidth;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            int lo = Math.Min(DeviceW, DeviceH), hi = Math.Max(DeviceW, DeviceH);
            bool vert = OrientV.IsChecked == true;   // fix69 B: Horizontal = long side wide, Vertical = long side tall
            int w = vert ? lo : hi, h = vert ? hi : lo;
            var key = OpenTurzx.App.ViewModels.ThemeLibraryViewModel.CheckNewName(NameBox.Text, _existing);
            if (key != null) { ErrText.Text = DialogHelper.T(key); ErrText.Visibility = Visibility.Visible; NameBox.Focus(); return; }
            ThemeWidth = w; ThemeHeight = h; ThemeName = NameBox.Text.Trim();
            Result = true; Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) { Result = false; Close(); }
    }
}
