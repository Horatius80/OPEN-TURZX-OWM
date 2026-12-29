// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs
{
    /// <summary>Swatch button that opens a popup with SV square, hue + alpha sliders, hex box and recent colors. Live preview, one undo step per open.</summary>
    public partial class ColorPickerControl : UserControl
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register("Value", typeof(Color), typeof(ColorPickerControl),
            new FrameworkPropertyMetadata(Colors.Black, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged));
        public static readonly DependencyProperty SessionProperty = DependencyProperty.Register("Session", typeof(string), typeof(ColorPickerControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        /// <summary>Added: raised after Value changed (host dialogs mirror it into their own hex box).</summary>
        public event EventHandler ValueChanged;
        public Color Value { get { return (Color)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public string Session { get { return (string)GetValue(SessionProperty); } set { SetValue(SessionProperty, value); } }

        /// <summary>Most recently loaded picker (test hook: --open color).</summary>
        public static ColorPickerControl Last;
        public void OpenPopup() { if (!Pop.IsOpen) OnSwatchClick(null, null); }

        private double _h, _s, _v = 1, _a = 1;
        private Color _initial;
        private bool _changedSinceOpen, _internal;
        private FrameworkElement _drag;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct RC { public int L, T, R, B; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct MI { public int cb; public RC mon, work; public int flags; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern System.IntPtr MonitorFromPoint(long pt, int f);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(System.IntPtr h, ref MI mi);

        // Open to the left of the swatch, shifted vertically to stay fully inside the monitor work area.
        private System.Windows.Controls.Primitives.CustomPopupPlacement[] PlacePopup(Size pop, Size target, Point off)
        {
            Point o = Swatch.PointToScreen(new Point(0, 0));
            var mi = new MI { cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MI)) };
            System.IntPtr hm = MonitorFromPoint(((long)(int)o.Y << 32) | (uint)(int)o.X, 2);
            double wl, wt, wr, wb;
            if (hm != System.IntPtr.Zero && GetMonitorInfo(hm, ref mi)) { wl = mi.work.L; wt = mi.work.T; wr = mi.work.R; wb = mi.work.B; }
            else { var w = SystemParameters.WorkArea; wl = w.Left; wt = w.Top; wr = w.Right; wb = w.Bottom; }
            double x = -pop.Width;                       // left of swatch
            if (o.X + x < wl) x = target.Width;          // no room left: right side
            if (o.X + x + pop.Width > wr) x = Math.Max(wl - o.X, 0);
            double y = 0;                                // align tops
            if (o.Y + y + pop.Height > wb) y = wb - pop.Height - o.Y;
            if (o.Y + y < wt) y = wt - o.Y;
            return new[] { new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point(x, y), System.Windows.Controls.Primitives.PopupPrimaryAxis.None) };
        }

        public ColorPickerControl()
        {
            Loaded += (s, e) => { Pop.CustomPopupPlacementCallback = PlacePopup; var id = System.Windows.Automation.AutomationProperties.GetAutomationId(this); if (!string.IsNullOrEmpty(id)) { System.Windows.Automation.AutomationProperties.SetAutomationId(Swatch, id + ".Swatch"); System.Windows.Automation.AutomationProperties.SetAutomationId(HexBox, id + ".Hex"); } };
            InitializeComponent();
            Hook(SV, (p, w, h) => { _s = Clamp(p.X / w); _v = 1 - Clamp(p.Y / h); });
            Hook(HueBar, (p, w, h) => { _h = Clamp(p.X / w) * 360; if (_h >= 360) _h = 359.999; });
            Hook(AlphaBar, (p, w, h) => { _a = Clamp(p.X / w); });
            Loaded += (s, e) => { Last = this; SyncFromValue(true); };
        }

        private static double Clamp(double d) { return d < 0 ? 0 : d > 1 ? 1 : d; }

        private void Hook(FrameworkElement el, Action<Point, double, double> apply)
        {
            Action<MouseEventArgs> doit = e =>
            {
                apply(e.GetPosition(el), el.ActualWidth, el.ActualHeight);
                Push();
            };
            el.MouseLeftButtonDown += (s, e) => { _drag = el; el.CaptureMouse(); doit(e); e.Handled = true; };
            el.MouseMove += (s, e) => { if (_drag == el && e.LeftButton == MouseButtonState.Pressed) doit(e); };
            el.MouseLeftButtonUp += (s, e) => { if (_drag == el) { _drag = null; el.ReleaseMouseCapture(); } };
        }

        private Color Current()
        {
            Color c = FromHsv(_h, _s, _v);
            c.A = (byte)Math.Round(_a * 255);
            return c;
        }

        /// <summary>Visual update + live push of the current color into the bound Value (single undo step per session).</summary>
        private void Push()
        {
            Color c = Current();
            _internal = true;
            try { Value = c; _changedSinceOpen = true; }
            finally { _internal = false; }
            UpdateVisuals(c, true);
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var p = (ColorPickerControl)d;
            p.ValueChanged?.Invoke(p, EventArgs.Empty);
            if (p._internal) return;
            p.SyncFromValue(false);
        }

        private void SyncFromValue(bool force)
        {
            Color v = Value;
            if (force || Current() != v)
            {
                double h, s, val;
                ToHsv(v, out h, out s, out val);
                if (s > 0.0001 && val > 0.0001) _h = h;
                _s = s; _v = val; _a = v.A / 255.0;
            }
            UpdateVisuals(v, true);
        }

        private void UpdateVisuals(Color c, bool hex)
        {
            Color opaque = Color.FromRgb(c.R, c.G, c.B);
            SwatchFill.Background = new SolidColorBrush(c);
            SwatchText.Text = Hex(c);
            SwatchText.Foreground = ContrastBrush(c);
            System.Windows.Automation.AutomationProperties.SetItemStatus(Swatch, Hex(c));
            Preview.Background = new SolidColorBrush(c);
            SV.Background = new SolidColorBrush(FromHsv(_h, 1, 1));
            AlphaFill.Background = new LinearGradientBrush(Color.FromArgb(0, c.R, c.G, c.B), opaque, 0);
            Canvas.SetLeft(SvThumb, _s * 224 - 7); Canvas.SetTop(SvThumb, (1 - _v) * 150 - 7);
            Canvas.SetLeft(HueThumb, _h / 360 * 224 - 7); Canvas.SetTop(HueThumb, 0);
            Canvas.SetLeft(AlphaThumb, _a * 224 - 7); Canvas.SetTop(AlphaThumb, 0);
            HueThumb.Background = new SolidColorBrush(FromHsv(_h, 1, 1));
            SvThumb.Background = new SolidColorBrush(opaque);
            AlphaThumb.Background = Brushes.Transparent;
            if (hex && !HexBox.IsKeyboardFocused) HexBox.Text = Hex(c);
        }

        private void OnSwatchClick(object sender, RoutedEventArgs e)
        {
            if (Pop.IsOpen) { Pop.IsOpen = false; return; }
            Session = Guid.NewGuid().ToString("N");
            _initial = Value; _changedSinceOpen = false;
            SyncFromValue(true);
            var items = new List<RecentItem>();
            foreach (string r in ColorSettings.Recent) items.Add(new RecentItem(r));
            RecentList.ItemsSource = items;
            Pop.IsOpen = true;
        }

        private void OnPopClosed(object sender, EventArgs e)
        {
            if (_changedSinceOpen || Value != _initial) ColorSettings.AddRecent(HexArgb(Value));
            _changedSinceOpen = false;
        }

        private void OnHexKey(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { ApplyHex(); Pop.IsOpen = false; e.Handled = true; }
            else if (e.Key == Key.Escape)
            {
                Value = _initial; _changedSinceOpen = false; SyncFromValue(true); Pop.IsOpen = false; e.Handled = true;
            }
        }
        // fix74: Esc with focus on the swatch (not inside the popup) closes it; value untouched
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && Pop.IsOpen) { Pop.IsOpen = false; e.Handled = true; return; }
            base.OnKeyDown(e);
        }
        private void OnHexLost(object sender, RoutedEventArgs e) { ApplyHex(); }

        private void ApplyHex()
        {
            Color c;
            if (!TryParse(HexBox.Text, out c)) { HexBox.Text = Hex(Value); return; }
            if (c == Value) return;
            double h, s, v;
            ToHsv(c, out h, out s, out v);
            if (s > 0.0001 && v > 0.0001) _h = h;
            _s = s; _v = v; _a = c.A / 255.0;
            Push();
        }

        private void OnRecentClick(object sender, RoutedEventArgs e)
        {
            Color c;
            if (TryParse((string)((FrameworkElement)sender).Tag, out c)) { HexBox.Text = Hex(c); ApplyHex(); }
        }

        // ---- helpers ----
        public static bool TryParse(string s, out Color c)
        {
            c = Colors.Black;
            s = (s ?? "").Trim().TrimStart('#');
            uint v;
            if (s.Length == 3) s = "" + s[0] + s[0] + s[1] + s[1] + s[2] + s[2];
            if ((s.Length != 6 && s.Length != 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return false;
            if (s.Length == 6) v |= 0xFF000000u;
            c = Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }
        /// <summary>P2-R1: black/white swatch text by luminance (alpha blended over the light checker).</summary>
        public static Brush ContrastBrush(Color c)
        {
            double a = c.A / 255.0;
            double r = c.R * a + 200 * (1 - a), g = c.G * a + 200 * (1 - a), b = c.B * a + 200 * (1 - a);
            static double Lin(double v) { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            double lum = 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
            // black contrast = (lum+0.05)/0.05, white = 1.05/(lum+0.05); pick the larger
            return (lum + 0.05) / 0.05 > 1.05 / (lum + 0.05) ? Brushes.Black : Brushes.White;
        }

        public static string Hex(Color c)
        {
            return c.A == 255 ? string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B) : HexArgb(c);
        }
        public static string HexArgb(Color c) { return string.Format("#{0:X2}{1:X2}{2:X2}{3:X2}", c.A, c.R, c.G, c.B); }

        public static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
        }
        public static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max; s = max <= 0 ? 0 : d / max;
            if (d <= 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d + 6) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }

        public sealed class RecentItem
        {
            public string Hex { get; private set; }
            public Brush Brush { get; private set; }
            public RecentItem(string hex)
            {
                Hex = hex; Color c; TryParse(hex, out c); Brush = new SolidColorBrush(c);
            }
        }
    }
}
