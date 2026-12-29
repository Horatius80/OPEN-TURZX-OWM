// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs
{
    /// <summary>Video conversion progress dialog: bar + percent + cancel.</summary>
    public partial class VideoProgressWindow : Window
    {
        /// <summary>Raised when the user clicks Cancel.</summary>
        public event EventHandler? CancelRequested;

        public VideoProgressWindow()
        {
            InitializeComponent();
            UpdatePercentText(0);
            // T1013 (user decision 2026-12-26, approved overview-1/2.png): rail icon = E714 (Video) in Font.SystemIcons.
            DialogFrame.Apply(this, "\uE714", null, "Font.SystemIcons");
            CancelButton.SetResourceReference(Control.BackgroundProperty, "S18.Br.BtnOffFill");
            CancelButton.SetResourceReference(Control.ForegroundProperty, "S18.Br.FF000000");
        }

        /// <summary>Updates the progress bar and percent label (0..100).</summary>
        public void SetPercent(double p)
        {
            if (p < 0) p = 0;
            if (p > 100) p = 100;
            double current = ProgressBar.ReadLocalValue(System.Windows.Controls.Primitives.RangeBase.ValueProperty) is double v ? v : ProgressBar.Value;
            if (current != p)
            {
                var dur = p < current || p >= 100 ? TimeSpan.Zero : TimeSpan.FromSeconds(0.3);
                OpenTurzx.App.Motion.UiMotion.Animate(ProgressBar, System.Windows.Controls.Primitives.RangeBase.ValueProperty, p, dur,
                    new System.Windows.Media.Animation.QuadraticEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut });
            }
            UpdatePercentText(p);
        }

        private void UpdatePercentText(double p)
        {
            PercentText.Text = DialogHelper.T("edt.video.progress.text").Replace("{percent}", p.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture));
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            CancelRequested?.Invoke(this, EventArgs.Empty);
        }
    }
}
