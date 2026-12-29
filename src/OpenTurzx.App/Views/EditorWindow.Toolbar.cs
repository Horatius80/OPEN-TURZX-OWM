// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// Copied view glue from the owner's original (MainWindow.Toolbar.cs): responsive toolbar overflow.
#nullable disable
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Views
{
    /// <summary>fix49: responsive toolbar. Wide (icon + text side by side) -> Compact (text under icon) -> overflow "..." menu.</summary>
    public partial class EditorWindow
    {
        private readonly List<UIElement> _tbItems = new List<UIElement>();
        private double[] _tbWWide, _tbWComp;
        private double _tbMoreW;
        private bool _tbCompact;
        private int _tbKept = -1;
        private bool _tbBusy, _tbMeasured;
        private const double TbHysteresis = 32;


        private void InitToolbar()
        {
            foreach (UIElement c in ToolbarLeft.Children) if (c != MoreHost) _tbItems.Add(c);
            ToolbarBorder.SizeChanged += (s, e) => { if (e.WidthChanged) TbRelayout(); };
            Loaded += (s, e) => TbRemeasure();
        }

        private bool TbIsSep(UIElement e)
        {
            var b = e as Border;
            return b != null && ReferenceEquals(b.Style, TryFindResource("Sep"));
        }

        private void TbApply(bool compact, int kept)
        {
            if (compact == _tbCompact && kept == _tbKept) return;
            MoreBtn.IsChecked = false;
            MorePanel.Children.Clear();
            ToolbarLeft.Children.Clear();
            TbContent.SetCompact(ToolbarLeft, compact);
            for (int i = 0; i < _tbItems.Count; i++)
            {
                if (i < kept) ToolbarLeft.Children.Add(_tbItems[i]);
                else if (!TbIsSep(_tbItems[i])) MorePanel.Children.Add(_tbItems[i]);
            }
            MoreHost.Visibility = kept < _tbItems.Count ? Visibility.Visible : Visibility.Collapsed;
            ToolbarLeft.Children.Add(MoreHost);
            _tbCompact = compact; _tbKept = kept;
        }

        /// <summary>Re-measures every item in both modes (first layout, language change), then lays out.</summary>
        private void TbRemeasure()
        {
            if (_tbBusy) return;
            _tbBusy = true;
            try
            {
                _tbKept = -2; // force rebuild
                MorePanel.Children.Clear();
                ToolbarLeft.Children.Clear();
                foreach (UIElement it in _tbItems) ToolbarLeft.Children.Add(it);
                ToolbarLeft.Children.Add(MoreHost);
                MoreHost.Visibility = Visibility.Visible;
                var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
                _tbWWide = new double[_tbItems.Count]; _tbWComp = new double[_tbItems.Count];
                for (int m = 0; m < 2; m++)
                {
                    TbContent.SetCompact(ToolbarLeft, m == 1);
                    for (int i = 0; i < _tbItems.Count; i++)
                    {
                        _tbItems[i].InvalidateMeasure();
                        _tbItems[i].Measure(inf);
                        (m == 0 ? _tbWWide : _tbWComp)[i] = _tbItems[i].DesiredSize.Width;
                    }
                }
                MoreHost.Measure(inf); _tbMoreW = MoreHost.DesiredSize.Width;
                _tbMeasured = true;
                _tbCompact = false;
            }
            finally { _tbBusy = false; }
            TbRelayout();
        }

        private void TbRelayout()
        {
            if (_tbBusy || !_tbMeasured) return;
            double avail = ToolbarBorder.ActualWidth - ToolbarBorder.Padding.Left - ToolbarBorder.Padding.Right
                - ToolbarBorder.BorderThickness.Left - ToolbarBorder.BorderThickness.Right;
            if (avail <= 0) return;
            double wide = 0, comp = 0;
            for (int i = 0; i < _tbItems.Count; i++) { wide += _tbWWide[i]; comp += _tbWComp[i]; }
            bool compact = _tbCompact ? !(wide + TbHysteresis <= avail) : wide > avail;
            int kept = _tbItems.Count;
            if (compact && comp > avail)
            {
                double acc = 0; kept = 0;
                for (int i = 0; i < _tbItems.Count; i++)
                {
                    if (acc + _tbWComp[i] + _tbMoreW > avail) break;
                    acc += _tbWComp[i]; kept = i + 1;
                }
                while (kept > 0 && TbIsSep(_tbItems[kept - 1])) kept--;
            }
            _tbBusy = true;
            try { TbApply(compact, kept); }
            finally { _tbBusy = false; }
        }
    }
}
