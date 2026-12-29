// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Editor.Infrastructure;

namespace OpenTurzx.App.Editor.Dialogs
{
    /// <summary>What FontPicker needs from its DataContext (LayerViewModel, or the multi-selection adapter).</summary>
    public interface IFontEdit
    {
        string FontName { get; }
        string FontFamilyName { get; set; }
        string FontSize { get; set; }
    }

    /// <summary>Editable font family ComboBox (installed + theme fonts, each previewed in its own font, virtualized), size box with up/down + wheel, bold toggle.</summary>
    public partial class FontPickerControl : UserControl
    {
        public sealed class FontItem
        {
            public string Name { get; set; }
            public FontFamily Family { get; set; }
            public override string ToString() { return Name; }
        }

        /// <summary>Optional host-provided session hook; replaces MainViewModel.MultiFontVm.NewSession.</summary>
        public interface IFontSession { void NewSession(); }
        /// <summary>Replaces ThemeFonts.ResolveDefaultDir: folder with bundled theme fonts (.ttf/.otf); null = none.</summary>
        public static string ThemeFontsDir { get; set; }

        private static List<FontItem> _items;
        /// <summary>Most recently loaded picker (test hook: --open font).</summary>
        public static FontPickerControl Last;
        public void OpenDropDown() { Combo.IsDropDownOpen = true; }

        private bool _sync;
        private INotifyPropertyChanged _vm;
        private TextBox _edit;

        public FontPickerControl()
        {
            InitializeComponent();
            Combo.ItemsSource = Items();
            DataContextChanged += (s, e) =>
            {
                if (_vm != null) _vm.PropertyChanged -= OnVm;
                _vm = DataContext as INotifyPropertyChanged;
                if (_vm != null) _vm.PropertyChanged += OnVm;
                SyncText();
            };
            Loaded += (s, e) =>
            {
                Last = this;
                Combo.ApplyTemplate();
                _edit = Combo.Template.FindName("PART_EditableTextBox", Combo) as TextBox;
                if (_edit != null)
                {
                    _edit.KeyDown += (a, b) => { if (b.Key == Key.Enter) { Commit(); NewSession(); } };
                    _edit.GotKeyboardFocus += (a, b) => NewSession();
                    Combo.DropDownClosed += (a, b) => NewSession();
                    SizeBox.GotKeyboardFocus += (a, b) => NewSession();
                    SizeBox.LostFocus += (a, b) => NewSession();
                    _edit.LostFocus += (a, b) => { Commit(); NewSession(); };
                }
                SyncText();
            };
        }

        private void OnVm(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "FontName" || e.PropertyName == "FontFamilyName") SyncText();
        }

        private string Current { get { var l = DataContext as IFontEdit; return l == null ? "" : l.FontName; } }

        private void SyncText()
        {
            _sync = true;
            try
            {
                string n = Current;
                var it = Combo.ItemsSource as List<FontItem>;
                Combo.SelectedItem = it == null ? null : it.FirstOrDefault(f => string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase));
                Combo.Text = n;
            }
            finally { _sync = false; }
        }

        private void OnSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_sync) return;
            var fi = Combo.SelectedItem as FontItem;
            var l = DataContext as IFontEdit;
            if (fi != null && l != null && fi.Name != l.FontName) l.FontFamilyName = fi.Name;
        }

        private void Commit()
        {
            if (_sync) return;
            var l = DataContext as IFontEdit;
            string t = (Combo.Text ?? "").Trim();
            if (l == null || t.Length == 0 || t == l.FontName) return;
            var it = Items().FirstOrDefault(f => string.Equals(f.Name, t, StringComparison.OrdinalIgnoreCase));
            l.FontFamilyName = it != null ? it.Name : t;
        }

        // ---- size ----
        private void Step(int d)
        {
            var l = DataContext as IFontEdit;
            if (l == null) return;
            int v;
            if (!int.TryParse(l.FontSize, out v)) return;
            v = Math.Max(10, Math.Min(200, v + d));
            try { l.FontSize = v.ToString(); } catch { }
            SizeBox.Text = l.FontSize;
        }
        private void OnSizeUp(object s, RoutedEventArgs e) { Step(1); }
        private void OnSizeDown(object s, RoutedEventArgs e) { Step(-1); }
        private void OnSizeWheel(object s, MouseWheelEventArgs e)
        {
            Step(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }
        private void NewSession() { var m = DataContext as IFontSession; if (m != null) m.NewSession(); }

        private void OnSizeKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Up) { Step(1); e.Handled = true; }
            else if (e.Key == Key.Down) { Step(-1); e.Handled = true; }
            else if (e.Key == Key.Enter) { SizeBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource(); NewSession(); }
        }

        // ---- font list ----
        private static List<FontItem> Items()
        {
            if (_items != null) return _items;
            var list = new Dictionary<string, FontItem>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string dir = ThemeFontsDir;
                if (dir != null && Directory.Exists(dir))
                {
                    var baseUri = new Uri(Path.GetFullPath(dir).TrimEnd('\\') + "\\");
                    foreach (string f in Directory.GetFiles(dir))
                    {
                        string ext = Path.GetExtension(f).ToLowerInvariant();
                        if (!OpenTurzx.App.Imaging.WpfFontCatalog.IsSupportedFontExtension(f)) continue;
                        try
                        {
                            var gt = new GlyphTypeface(new Uri(f));
                            string name = null;
                            foreach (var kv in gt.Win32FamilyNames) { if (kv.Key.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase)) { name = kv.Value; break; } name = name ?? kv.Value; }
                            if (name != null && !list.ContainsKey(name))
                                list[name] = new FontItem { Name = name, Family = new FontFamily(baseUri, "./#" + name) };
                        }
                        catch { }
                    }
                }
                foreach (var sf in Fonts.SystemFontFamilies)   // replaces FontConfig.SystemFonts
                {
                    string n = sf.Source;
                    foreach (var kv in sf.FamilyNames) { if (kv.Key.IetfLanguageTag.StartsWith("en", StringComparison.OrdinalIgnoreCase)) { n = kv.Value; break; } }
                    if (!list.ContainsKey(n)) list[n] = new FontItem { Name = n, Family = sf };
                }
                using (var installed = new System.Drawing.Text.InstalledFontCollection())
                {
                    foreach (var ff in installed.Families)
                    {
                        if (!string.IsNullOrWhiteSpace(ff.Name) && !list.ContainsKey(ff.Name))
                            list[ff.Name] = new FontItem { Name = ff.Name, Family = new FontFamily(ff.Name) };
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("font list: " + ex.Message); }
            _items = list.Values.OrderBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            return _items;
        }
    }
}
