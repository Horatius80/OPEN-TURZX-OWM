// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Views;

// Set page (S09 sec 4): controls forward to SettingsViewModel.TrySet; errors show in the <id>.Error label (R6).
public partial class SettingsView : UserControl
{
    private bool _init;
    private bool _subscribed;

    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Init();
        // Root cause of the 1140x800 scrollbar: the section cards below the ref block make the content taller than the
        // viewport. Show the bar only when the ref block itself does not fit (pseudo-200 960x600); wheel/UIA scrolling stays.
        PageScroll.SizeChanged += (_, _) => UpdateScrollBar();
        RefBox.SizeChanged += (_, _) => UpdateScrollBar();
        Loaded += (_, _) => ApplyLeftLayout();
        // T697: the stored key and saved city can change outside this page (Weather window): re-read them when shown.
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) { RefreshCity(); } };
        Loaded += (_, _) =>
        {
            if (Window.GetWindow(this) is not { } host) { return; }
            host.Activated -= OnHostActivated;
            host.Activated += OnHostActivated;
        };
    }

    private void OnHostActivated(object? sender, EventArgs e) => RefreshCity();

    private void RefreshCity() => Shell?.Settings.RefreshCityState();

    // S10: native names, sorted by tag after auto; never translated. Persists key "language" as the former Settings combo did.
    internal static readonly (string Tag, string Name)[] UiLanguages =
    {
        ("cs", "Čeština"), ("de", "Deutsch"), ("en", "English"), ("fr", "Français"), ("hu", "Magyar"),
        ("it", "Italiano"), ("ja", "日本語"), ("ko", "한국어"), ("pl", "Polski"), ("sk", "Slovenčina"),
        ("ua", "Українська"), ("zh-Hans", "简体中文"), ("zh-Hant", "繁體中文"),
    };

    // T1063: opened list row = native name + " (translated name)"; no bracket for auto, the UI language itself or equal names.
    // uiTag = resolved interface language (null = unknown).
    internal static string LanguageRowText(string? uiTag, string rowTag, string native, string? translated) =>
        uiTag is null || rowTag == "auto" || rowTag == uiTag || string.IsNullOrEmpty(translated) || string.Equals(native, translated, StringComparison.Ordinal)
            ? native
            : native + " (" + translated + ")";

    // No italic CJK face is bundled, and a simulated slant is never used.
    internal static bool LanguageBracketItalic(string uiTag) =>
        !(uiTag is "ja" or "ko" || uiTag.StartsWith("zh", StringComparison.Ordinal));

    // Item template of a bracketed row; the item content stays the native name, so a closed combo shows only that.
    internal static DataTemplate LanguageRowTemplate(string translated, bool italic)
    {
        var row = new FrameworkElementFactory(typeof(LanguageRowBlock));
        row.SetBinding(LanguageRowBlock.NativeProperty, new System.Windows.Data.Binding());
        row.SetValue(LanguageRowBlock.TranslatedProperty, translated);
        row.SetValue(LanguageRowBlock.ItalicProperty, italic);
        var template = new DataTemplate { VisualTree = row };
        template.Seal();
        return template;
    }

    // Family, size, weight and colour are inherited, so the row follows the font weight slider.
    internal sealed class LanguageRowBlock : TextBlock
    {
        internal static readonly DependencyProperty NativeProperty = Register(nameof(Native), typeof(string), "");
        internal static readonly DependencyProperty TranslatedProperty = Register(nameof(Translated), typeof(string), "");
        internal static readonly DependencyProperty ItalicProperty = Register(nameof(Italic), typeof(bool), true);

        internal string Native { get => (string)GetValue(NativeProperty); set => SetValue(NativeProperty, value); }
        internal string Translated { get => (string)GetValue(TranslatedProperty); set => SetValue(TranslatedProperty, value); }
        internal bool Italic { get => (bool)GetValue(ItalicProperty); set => SetValue(ItalicProperty, value); }

        private static DependencyProperty Register(string name, Type type, object value) =>
            DependencyProperty.Register(name, type, typeof(LanguageRowBlock),
                new PropertyMetadata(value, (d, _) => ((LanguageRowBlock)d).Rebuild()));

        // The italic face depends on the inherited family.
        static LanguageRowBlock() => FontFamilyProperty.OverrideMetadata(typeof(LanguageRowBlock), new FrameworkPropertyMetadata(
            SystemFonts.MessageFontFamily,
            FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits,
            (d, _) => ((LanguageRowBlock)d).Rebuild()));

        private void Rebuild()
        {
            Inlines.Clear();
            Inlines.Add(new Run(Native));
            var bracket = new Run(" (" + Translated + ")");
            if (Italic) { SetItalic(bracket, FontFamily); }
            Inlines.Add(bracket);
        }

        // T1061: WPF pins '#Roboto Condensed' and '#Roboto Condensed Light' to one upright face, so their italic files
        // are reached through '#Roboto' + Condensed stretch + the upright's own weight (also in a bold row).
        private static void SetItalic(Run run, FontFamily family)
        {
            run.FontStyle = FontStyles.Italic;
            var source = family.Source;
            var hash = source.IndexOf('#');
            if (hash < 0) { return; }
            var comma = source.IndexOf(',', hash);
            var face = source[(hash + 1)..(comma < 0 ? source.Length : comma)].Trim();
            if (face is not ("Roboto Condensed" or "Roboto Condensed Light")) { return; }
            run.FontFamily = new FontFamily(family.BaseUri, source[..(hash + 1)] + "Roboto" + (comma < 0 ? "" : source[comma..]));
            run.FontStretch = FontStretches.Condensed;
            run.FontWeight = face.EndsWith("Light", StringComparison.Ordinal) ? FontWeights.Light : FontWeights.Normal;
        }
    }

    // user decision 2026-12-26: the opened language list grows to the left, same 8 px on both sides of the widest row.
    private const double RowPadding = 8, PopupBorder = 2;

    // Popup right edge = combo right edge; Custom placement ignores the Windows menu drop alignment setting.
    private void UpdateLanguagePopup()
    {
        LanguageBox.ApplyTemplate();
        if (LanguageBox.Template?.FindName("DropDownBorder", LanguageBox) is not Border border ||
            LogicalTreeHelper.GetParent(border) is not Popup popup)
        {
            return;
        }

        popup.CustomPopupPlacementCallback = (size, target, _) =>
            new[] { new CustomPopupPlacement(new Point(target.Width - size.Width, target.Height), PopupPrimaryAxis.Horizontal) };
        popup.Placement = PlacementMode.Custom;
        var widest = 0d;
        foreach (var item in LanguageBox.Items.OfType<ComboBoxItem>())
        {
            // Bold too: the light theme draws the hovered and selected row bold, the width must not jump.
            foreach (var weight in new[] { FontWeights.Normal, FontWeights.Bold })
            {
                widest = Math.Max(widest, RowWidth(item, weight));
            }
        }

        var combo = double.IsNaN(LanguageBox.Width) ? LanguageBox.ActualWidth : LanguageBox.Width;
        border.Width = Math.Max(combo, Math.Ceiling(widest) + 2 * (RowPadding + PopupBorder));
    }

    private double RowWidth(ComboBoxItem item, FontWeight weight)
    {
        var native = item.Content as string ?? "";
        TextBlock probe = item.ContentTemplate?.VisualTree is null
            ? new TextBlock { Text = native }
            : (TextBlock)item.ContentTemplate.LoadContent();
        probe.FontFamily = LanguageBox.FontFamily;
        probe.FontSize = 17;
        probe.FontWeight = weight;
        if (probe is LanguageRowBlock row) { row.Native = native; }
        TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(LanguageBox));
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return probe.DesiredSize.Width;
    }

    private const double LabelLeft = 31, Gap = 12, ComboRight = 458, MinCombo = 220, AutoMaxW = 130, AutoGap = 12;

    // S21d 1+3: label column = widest left label (measured, bold live font, +2), combo/text boxes start at label right + gap;
    // combo right edge is fixed (divider - 12); min combo width 220, below that labels wrap (word wrap only).
    // Auto stacks (checkbox above its label) sit at the combo right edge; text box ends 12 px before the stack.
    internal void ApplyLeftLayout()
    {
        if (RefBox.Child is not Canvas canvas)
        {
            return;
        }

        var kids = canvas.Children.OfType<FrameworkElement>().ToList();
        var labels = kids.OfType<TextBlock>().Where(t => Equals(t.Tag, "LblCol")).ToList();
        if (labels.Count == 0)
        {
            return;
        }

        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var widest = 0.0;
        var netUnitTextW = 0.0;
        foreach (var t in labels)
        {
            t.Width = double.NaN;
            t.Measure(inf);
            widest = Math.Max(widest, t.DesiredSize.Width);
            if (ReferenceEquals(t, NetUnitLabel))
            {
                netUnitTextW = t.DesiredSize.Width;
            }
        }

        var comboLeft = LabelLeft + Math.Ceiling(widest) + 2 + Gap;
        if (ComboRight - comboLeft < MinCombo)
        {
            comboLeft = ComboRight - MinCombo; // capped: labels wrap inside (comboLeft - gap - start), min 40
        }

        var labelW = Math.Max(40, comboLeft - Gap - LabelLeft);
        foreach (var t in labels)
        {
            t.Width = labelW;
        }

        // Vertical: label text centre = centre of the control that follows it (single- or multi-line).
        for (var i = 0; i < kids.Count; i++)
        {
            if (kids[i] is not TextBlock lb || !Equals(lb.Tag, "LblCol"))
            {
                continue;
            }

            var ctl = kids.Skip(i + 1).FirstOrDefault(k => Equals(k.Tag, "ComboCol") || Equals(k.Tag, "ModelBox") || Equals(k.Tag, "FansBtn"));
            if (ctl is null)
            {
                continue;
            }

            lb.Measure(inf);
            var ctlH = double.IsNaN(ctl.Height) ? ctl.ActualHeight : ctl.Height;
            Canvas.SetTop(lb, Canvas.GetTop(ctl) + (ctlH - lb.DesiredSize.Height) / 2);
        }

        // T1118: place info icon right after NetUnitLabel text (or after its last line if wrapped), vertically centred.
        if (NetUnitLabel is not null && NetUnitInfoBtn is not null)
        {
            var iconW = NetUnitInfoBtn.Width;
            var iconH = NetUnitInfoBtn.Height;
            var iconLeft = LabelLeft + Math.Ceiling(netUnitTextW) + 4;
            if (iconLeft + iconW > comboLeft - 2)
            {
                iconLeft = Math.Max(LabelLeft + 4, comboLeft - 2 - iconW);
            }
            Canvas.SetLeft(NetUnitInfoBtn, iconLeft);
            Canvas.SetTop(NetUnitInfoBtn, Canvas.GetTop(NetUnitLabel) + (NetUnitLabel.DesiredSize.Height - iconH) / 2);
        }

        foreach (var c in kids.OfType<ComboBox>().Where(c => Equals(c.Tag, "ComboCol")))
        {
            Canvas.SetLeft(c, comboLeft);
            c.Width = ComboRight - comboLeft;
        }

        // S33: Fans [Nastavení] button left edge = combo column left edge (runtime value).
        Canvas.SetLeft(FansBtn, comboLeft);

        // user decision 2026-12-26 (K2): Galerie and Uložit (same size) share LabelLeft..ComboRight with three equal gaps.
        var buttonGap = Math.Round((ComboRight - LabelLeft - GalleryButton.Width - SaveButton.Width) / 3);
        Canvas.SetLeft(GalleryButton, LabelLeft + buttonGap);
        Canvas.SetLeft(SaveButton, LabelLeft + (2 * buttonGap) + GalleryButton.Width);
        CentreThemeHeading();

        var autos = kids.OfType<CheckBox>().Where(c => Equals(c.Tag, "AutoStack")).ToList();
        var autoW = 13.0;
        foreach (var a in autos)
        {
            a.Width = double.NaN;
            a.MaxWidth = AutoMaxW;
            a.Measure(inf);
            autoW = Math.Max(autoW, a.DesiredSize.Width);
        }

        autoW = Math.Ceiling(autoW);
        var boxes = kids.OfType<TextBox>().Where(c => Equals(c.Tag, "ModelBox")).ToList();
        for (var i = 0; i < boxes.Count && i < autos.Count; i++)
        {
            var tb = boxes[i];
            var a = autos[i];
            Canvas.SetLeft(tb, comboLeft);
            tb.Width = Math.Max(60, ComboRight - autoW - AutoGap - comboLeft);
            a.Width = autoW + 2; // T1045: ceil rounds slightly below what the caption needs ("Aut/o" wrap); +2 keeps one line, centre unchanged
            Canvas.SetLeft(a, ComboRight - autoW - 1);
            a.Measure(inf);
            Canvas.SetTop(a, Math.Round(Canvas.GetTop(tb) + Math.Max(0, (tb.Height - a.DesiredSize.Height) / 2)) + AutoInkDrop[Math.Min(i, AutoInkDrop.Length - 1)]); // T13C: stack ink (box above caption) sits high; drop it so ink centre == box centre
        }

        ApplyPseudoFit();
    }

    private static readonly double[] AutoInkDrop = { 1.5, 2, 1 }; // per row CPU/GPU/RAM, measured by S27_ModelAutoInk (T1066: K2 rows, caption one line)

    // T21 (A12 pseudo-200): fit text only when it exceeds its column; packs that fit keep the approved look unchanged.
    private void ApplyPseudoFit()
    {
        var inf = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var fe in Descendants(this))
        {
            var id = AutomationProperties.GetAutomationId(fe);
            if (fe is TextBlock && id is "Set.Weather.CityInput.Label" or "Set.Weather.CitySelect.Label" or "Set.Weather.CityCurrent.Label" or "Set.General.AutostartDelay.Label")
            {
                var tb = (TextBlock)fe;
                var col = id == "Set.General.AutostartDelay.Label" ? 190.0 : 140.0; // right column: label left 502 -> control left 643
                tb.Width = double.NaN;
                tb.TextTrimming = TextTrimming.None;
                tb.ClearValue(FrameworkElement.ToolTipProperty);
                tb.Measure(inf);
                var natural = tb.DesiredSize.Width;
                if (natural > col)
                {
                    tb.Width = col;
                    tb.TextTrimming = TextTrimming.CharacterEllipsis;
                    tb.ToolTip = tb.Text;
                }
                else if (id == "Set.General.AutostartDelay.Label")
                {
                    tb.Width = col;
                }
            }
            else if (fe is CheckBox box && id.StartsWith("Set.", StringComparison.Ordinal) && !id.EndsWith(".Auto", StringComparison.Ordinal))
            {
                // T21 it2: content text that exceeds the box (XAML MaxHeight 50, clipped) -> trim the inner TextBlock, full text in ToolTip.
                box.ApplyTemplate();
                box.Measure(inf);
                TextBlock? inner = null;
                var todo = new Stack<DependencyObject>();
                todo.Push(box);
                while (inner is null && todo.Count > 0)
                {
                    var node = todo.Pop();
                    for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    {
                        var child = VisualTreeHelper.GetChild(node, i);
                        inner = child as TextBlock;
                        if (inner is not null)
                        {
                            break;
                        }

                        todo.Push(child);
                    }
                }

                if (inner is null)
                {
                    continue;
                }

                inner.ClearValue(FrameworkElement.MaxHeightProperty);
                inner.ClearValue(TextBlock.TextTrimmingProperty);
                inner.ClearValue(FrameworkElement.ToolTipProperty);
                box.Measure(inf);
                inner.Measure(new Size(inner.DesiredSize.Width, double.PositiveInfinity)); // natural height: the box measure above is clamped to its MaxHeight
                if (inner.DesiredSize.Height > box.MaxHeight)
                {
                    var line = inner.FontFamily.LineSpacing * inner.FontSize;
                    inner.MaxHeight = Math.Max(line, Math.Floor(box.MaxHeight / line) * line);
                    inner.TextTrimming = TextTrimming.CharacterEllipsis;
                    inner.ToolTip = inner.Text;
                }
            }
            else if (id == "Set.RestartNote" && fe is TextBlock note)
            {
                var w = note.Width;
                note.Width = double.NaN;
                note.TextWrapping = TextWrapping.NoWrap;
                note.Measure(inf);
                var wide = note.DesiredSize.Width > w;
                note.Width = w;
                note.TextWrapping = wide ? TextWrapping.Wrap : TextWrapping.NoWrap;
            }
        }
    }

    private void UpdateScrollBar()
    {
        // Loop-proof: use only the child's unscaled size and the control's full size (bar-independent), not RefBox.ActualHeight.
        if (RefBox.Child is not FrameworkElement c || c.DesiredSize.Width <= 0 || PageScroll.ActualHeight <= 0)
        {
            return;
        }

        var scale = Math.Min(1.0, PageScroll.ActualWidth / c.DesiredSize.Width);
        var need = c.DesiredSize.Height * scale > PageScroll.ActualHeight + 0.5;
        PageScroll.VerticalScrollBarVisibility = need ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
    }

    private ShellModel? Shell => DataContext as ShellModel;

    private static string IdOf(object sender) => AutomationProperties.GetAutomationId((DependencyObject)sender);

    private void Init()
    {
        if (Shell is not { } shell)
        {
            return;
        }

        _init = true;
        try
        {
            FillSensors(shell);
            FillLanguages(shell);
            NetUnitBox.SelectedIndex = Array.IndexOf(NetUnitOrder, shell.Settings.NetUnitMode);
            LoadValues(shell.Settings);
            ReloadLanguage(shell.Settings);
            ReloadFontWeight(shell);
            ReloadDisplayFps(shell);
            if (!_subscribed)
            {
                _subscribed = true;
                // A language change (ShellModel.SetLanguage) enables or dims the font weight block and rebuilds the list brackets.
                shell.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == "Item[]")
                    {
                        ReloadFontWeight(shell);
                        ReloadDisplayFps(shell);
                        RebuildLanguageRows(shell);
                        Dispatcher.BeginInvoke(new Action(ApplyLeftLayout), System.Windows.Threading.DispatcherPriority.Loaded);
                    }
                };
                LanguageBox.DropDownOpened += (_, _) => UpdateLanguagePopup();
                shell.Settings.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == "Item[]")
                    {
                        RefreshEnabled(shell.Settings);
                        RefreshStatus();
                        ReloadAutostart(shell.Settings);
                        ReloadLanguage(shell.Settings);
                        ReloadFontWeight(shell);
                        ReloadDisplayFps(shell);
                        Dispatcher.BeginInvoke(new Action(ApplyLeftLayout), System.Windows.Threading.DispatcherPriority.Loaded);
                    }
                };
            }

            RefreshStatus();
            Dispatcher.BeginInvoke(new Action(ApplyLeftLayout), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        finally
        {
            _init = false;
        }
    }

    private static IEnumerable<FrameworkElement> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is FrameworkElement fe)
            {
                yield return fe;
            }

            foreach (var deeper in Descendants(child))
            {
                yield return deeper;
            }
        }
    }

    // Generic binding keyed by AutomationId: value + enabled state come from SettingsViewModel.
    private void LoadValues(SettingsViewModel vm)
    {
        foreach (var el in Descendants(this))
        {
            var id = AutomationProperties.GetAutomationId(el);
            if (id.EndsWith(".Auto", StringComparison.Ordinal) && el is CheckBox ab)
            {
                ab.IsChecked = vm.IsModelAuto(id.Replace(".Auto", string.Empty));
                OnModelAuto(ab, new RoutedEventArgs());
                continue;
            }
            if (el is RadioButton { Uid: { Length: > 0 } mode } rb && id.StartsWith("Set.General.Theme.", StringComparison.Ordinal))
            {
                rb.IsChecked = vm.GetValue("Set.General.Theme") == mode;
                continue;
            }
            if (id.Length == 0 || el is ComboBox && id.StartsWith("Set.Sensors.", StringComparison.Ordinal) || vm.GetValue(id) is not { } value)
            {
                continue;
            }

            switch (el)
            {
                case CheckBox box when id.EndsWith(".Auto", StringComparison.Ordinal):
                    box.IsChecked = vm.IsModelAuto(id.Replace(".Auto", string.Empty));
                    OnModelAuto(box, new RoutedEventArgs());
                    break;
                case CheckBox box:
                    box.IsChecked = id == "Set.Display.Units" ? value == "imperial" : value == "true";
                    break;
                case TextBox text:
                    text.Text = value;
                    break;
                case ComboBox combo:
                    RefreshCombo(combo, value);
                    break;
            }
        }

        RefreshEnabled(vm);
    }

    // A-095: a refused Save reverts autostart in the VM; only this box is reloaded so other edits survive.
    private void ReloadAutostart(SettingsViewModel vm)
    {
        if (FindById<CheckBox>(this, "Set.General.Autostart") is not { } box) { return; }
        var wasInit = _init;
        _init = true; // showing the VM value must not queue it again
        box.IsChecked = vm.GetValue("Set.General.Autostart") == "true";
        _init = wasInit;
    }

    // Item texts are bound to the language pack; the selection box caches the content from selection time,
    // so refresh the bindings and re-select to make the current value visible.
    private static void RefreshCombo(ComboBox combo, string value)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            item.GetBindingExpression(ContentControl.ContentProperty)?.UpdateTarget();
        }

        var target = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value)) ?? combo.SelectedItem;
        combo.SelectedItem = null;
        combo.SelectedItem = target;
    }

    private void RefreshEnabled(SettingsViewModel vm)
    {
        foreach (var el in Descendants(this).Where(e => e is CheckBox or TextBox or ComboBox or Button))
        {
            var id = AutomationProperties.GetAutomationId(el);
            if (id.Length > 0 && !id.StartsWith("Set.Model.", StringComparison.Ordinal))
            {
                el.IsEnabled = vm.IsEnabled(id);
            }
        }
    }

    private static T? FindById<T>(DependencyObject root, string id) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T hit && AutomationProperties.GetAutomationId(child) == id)
            {
                return hit;
            }

            var deeper = FindById<T>(child, id);
            if (deeper is not null)
            {
                return deeper;
            }
        }

        return null;
    }

    private string? _lastDialogErrorKey;

    private void RefreshStatus()
    {
        if (Shell is not { } shell)
        {
            return;
        }

        var key = shell.Settings.SaveMessage;
        if (key is null || !key.StartsWith("set.error.", StringComparison.Ordinal))
        {
            _lastDialogErrorKey = null;
            SetText("Set.Save.Message", key is { } m ? shell[m] : string.Empty);
            return;
        }

        var owner = Window.GetWindow(this);
        if (owner is { IsVisible: true, Left: > -5000 })
        {
            SetText("Set.Save.Message", string.Empty);
            if (!string.Equals(_lastDialogErrorKey, key, StringComparison.Ordinal))
            {
                _lastDialogErrorKey = key;
                var msg = shell[key];
                var title = shell["app.name"];
                Dispatcher.BeginInvoke(new Action(() =>
                    MessageBox.Show(owner, msg, title, MessageBoxButton.OK, MessageBoxImage.Warning)));
            }
            return;
        }

        SetText("Set.Save.Message", shell[key]);
    }

    private void SetText(string id, string text)
    {
        if (FindById<TextBlock>(this, id) is { } tb) { tb.Text = text; }
    }

    private void ShowResult(FrameworkElement source, InputResult result)
    {
        if (FindById<Label>(this, IdOf(source) + ".Error") is not { } error)
        {
            return;
        }

        if (result.Accepted)
        {
            error.Content = string.Empty;
            error.Visibility = Visibility.Collapsed;
        }
        else
        {
            error.Content = Shell?[result.ErrorKey ?? "set.error.unknown"] ?? string.Empty;
            error.Visibility = Visibility.Visible;
        }
    }

    private void OnCheckChanged(object sender, RoutedEventArgs e)
    {
        if (_init || Shell is not { } shell)
        {
            return;
        }

        var box = (CheckBox)sender;
        var id = IdOf(box);
        shell.Settings.TrySet(id, id == "Set.Display.Units" ? (box.IsChecked == true ? "imperial" : "metric") : (box.IsChecked == true ? "true" : "false"));
        // T034: the update opt-in lives on this page now (the update window used to flush on close): persist it at once.
        if (id == "Set.Update.Enabled") { shell.Settings.FlushAsync().GetAwaiter().GetResult(); }
    }

    private void OnFieldChanged(object sender, TextChangedEventArgs e)
    {
        if (_init || Shell is not { } shell)
        {
            return;
        }

        var box = (TextBox)sender;
        var id = IdOf(box);
        if (id.StartsWith("Set.Weather.City", StringComparison.Ordinal)) { return; } // city search text is bound to the view model; the Search button runs it
        var pending = id is "Set.General.AutostartDelay" || id.StartsWith("Set.Model.", StringComparison.Ordinal);
        var result = pending ? shell.Settings.SetPending(id, box.Text) : shell.Settings.TrySet(id, box.Text);
        if (!result.Accepted && id == "Set.General.AutostartDelay")
        {
            box.Text = "0"; // A-094: invalid delay resets the field (re-enters this handler and holds 0)
            box.SelectAll(); // the next typed digit replaces the 0
        }

        ShowResult(box, result);
    }

    // S21 sec 2: Auto on = no override (text empty, read-only); off = free text written on Save.
    private void OnModelAuto(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        var id = IdOf(box).Replace(".Auto", string.Empty);
        if (FindById<TextBox>(this, id) is not { } text) { return; }
        text.IsEnabled = box.IsChecked != true;
        if (_init || Shell is not { } shell) { return; }
        if (id is "Set.Model.Cpu" or "Set.Model.Gpu" or "Set.Model.Ram")
        {
            shell.Settings.SetModelAuto(id, box.IsChecked == true);
            text.Text = shell.Settings.GetValue(id) ?? string.Empty;
        }
        else if (box.IsChecked == true)
        {
            text.Text = string.Empty;
            shell.Settings.SetPending(id, string.Empty);
        }
    }

    // S21 sec 6: theme mode radios; pending until Save.
    // S26: role-first fan popup. Rows are rebuilt on every open from the stored values; roles are unique.
    private bool _fansBusy;

    private static string FanControlId(string role) => role switch
    {
        "cpu.fan" => "Set.Sensors.CpuFan",
        "fan.cpuopt" => "Set.Sensors.CpuOpt",
        "fan.pump" => "Set.Sensors.Pump",
        _ => "Set.Sensors.CaseFan" + role.Substring("fan.case".Length),
    };

    private void OnFansOpen(object sender, RoutedEventArgs e)
    {
        if (Shell is not { } shell) return;
        BuildFanRows(shell);
        FansScroll.MaxHeight = double.PositiveInfinity;
        var child = (FrameworkElement)FansPopup.Child;
        child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var win = Window.GetWindow(this);
        double winH = win?.ActualHeight ?? 800;
        double btnTop = win is null ? 0 : FansBtn.TransformToAncestor(win).Transform(new Point(0, 0)).Y;
        double h = child.DesiredSize.Height;
        const double margin = 8;
        if (h > winH - 2 * margin)
        {
            FansScroll.MaxHeight = Math.Max(60, FansScroll.DesiredSize.Height - (h - (winH - 2 * margin)));
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            h = child.DesiredSize.Height;
        }
        double top = btnTop + FansBtn.ActualHeight / 2 - h / 2;
        top = Math.Max(margin, Math.Min(top, winH - margin - h));
        FansPopup.HorizontalOffset = FansBtn.ActualWidth + 12;
        FansPopup.VerticalOffset = top - btnTop;
        FansPopup.IsOpen = true;
    }

    private void BuildFanRows(ShellModel shell)
    {
        var vm = shell.Settings;
        var sensors = vm.FanSensors().ToList();
        var names = vm.FanSensorNames();
        var roles = new List<(string Key, string Label, string? Tip)>
        {
            ("cpu.fan", shell["set.fans.role.cpu"], null),
        };
        if (sensors.Count > 1)
        {
            bool hasOpt = names.Any(n => n.Contains("opt", StringComparison.OrdinalIgnoreCase));
            bool hasPump = names.Any(n => n.Contains("pump", StringComparison.OrdinalIgnoreCase));
            if (hasOpt || sensors.Count >= 4) roles.Add(("fan.cpuopt", "CPU OPT", null));
            if (hasPump || sensors.Count >= 3) roles.Add(("fan.pump", shell["set.fans.role.pump"], null));
            int sys = Math.Clamp(sensors.Count - roles.Count, 0, 8);
            for (int n = 1; n <= sys; n++)
                roles.Add(("fan.case" + n, "SYS #" + n, shell["set.fans.sys.tip"].Replace("{n}", n.ToString(System.Globalization.CultureInfo.CurrentCulture), System.StringComparison.Ordinal)));
        }
        var explicitVal = roles.ToDictionary(r => r.Key, r => vm.GetValue(FanControlId(r.Key)) ?? "auto");
        var taken = new HashSet<string>(explicitVal.Values.Where(v => v is not ("auto" or "none")));
        FansRows.Children.Clear();
        _fansBusy = true;
        foreach (var (key, label, tip) in roles)
        {
            var v = explicitVal[key];
            if (v == "auto") v = ResolveAutoDisplay(shell, key, explicitVal) ?? "none";
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(131) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tb = new TextBlock { Text = label, FontSize = 14.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Popup.Role");
            if (tip is not null) ToolTipService.SetToolTip(tb, tip);
            var combo = new ComboBox { Height = 26, Style = (Style)FindResource("S20.Combo"), Tag = key };
            AutomationProperties.SetAutomationId(combo, "Set.Fans.Role." + key);
            AutomationProperties.SetName(combo, label);
            if (tip is not null) ToolTipService.SetToolTip(combo, tip);
            combo.Items.Add(new ComboBoxItem { Tag = "none", Content = shell["set.fans.unassigned"] });
            var all = sensors.ToList();
            foreach (var s in all) combo.Items.Add(new ComboBoxItem { Tag = s, Content = FanName(shell, s) });
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, v)) ?? combo.Items[0];
            combo.SelectionChanged += OnFanRoleChanged;
            Grid.SetColumn(combo, 1);
            row.Children.Add(tb);
            row.Children.Add(combo);
            FansRows.Children.Add(row);
        }
        _fansBusy = false;
    }

    // T268: display-only mirror of FanRoleProvider.ResolveAuto, so the popup shows the sensor the provider reads for "auto".
    private static string? ResolveAutoDisplay(ShellModel shell, string role, IReadOnlyDictionary<string, string> explicitVal)
    {
        var vm = shell.Settings;
        var sensors = vm.FanSensors().ToList();
        var names = vm.FanSensorNames();
        static string NameOf(IReadOnlyList<string> sensors, IReadOnlyList<string> names, int i) =>
            i < names.Count && !string.IsNullOrWhiteSpace(names[i]) ? names[i] : sensors[i];
        static bool Has(string name, string part) => name.Contains(part, StringComparison.OrdinalIgnoreCase);
        static int? Pick(string r, List<string> sensors, IReadOnlyList<string> names)
        {
            int? First(Func<int, bool> pred)
            {
                for (int i = 0; i < sensors.Count; i++) if (pred(i)) return i;
                return null;
            }
            return r switch
            {
                "cpuFan" => First(i => Has(NameOf(sensors, names, i), "CPU") && !Has(NameOf(sensors, names, i), "opt") && !Has(NameOf(sensors, names, i), "pump"))
                    ?? First(i => !Has(NameOf(sensors, names, i), "opt") && !Has(NameOf(sensors, names, i), "pump"))
                    ?? First(_ => true),
                "pump" => First(i => Has(NameOf(sensors, names, i), "pump")),
                "cpuOpt" => First(i => Has(NameOf(sensors, names, i), "opt")),
                _ => null,
            };
        }

        static string RoleOf(string key) => key switch
        {
            "cpu.fan" => "cpuFan",
            "fan.pump" => "pump",
            "fan.cpuopt" => "cpuOpt",
            _ => "caseFan" + key.Substring("fan.case".Length),
        };

        var providerRole = RoleOf(role);
        if (!providerRole.StartsWith("caseFan", StringComparison.Ordinal))
        {
            var idx = Pick(providerRole, sensors, names);
            return idx is null ? null : sensors[idx.Value];
        }
        var claimed = new HashSet<string>();
        // Claim pass: every other role (in provider order) with a stored value claims its sensor; "auto" claims its resolved one.
        foreach (var key in new[] { "cpu.fan", "fan.pump", "fan.cpuopt" })
        {
            var stored = explicitVal.TryGetValue(key, out var sv) ? sv : null;
            if (string.IsNullOrEmpty(stored) || stored == "none") continue;
            if (stored != "auto") { claimed.Add(stored); continue; }
            var idx = Pick(RoleOf(key), sensors, names);
            if (idx is not null) claimed.Add(sensors[idx.Value]);
        }
        var pool = sensors.Where(s => !claimed.Contains(s)).ToList();
        var index = int.Parse(providerRole["caseFan".Length..], System.Globalization.CultureInfo.InvariantCulture) - 1;
        return index >= 0 && index < pool.Count ? pool[index] : null;
    }

    private static string FanName(ShellModel shell, string id)
    {
        var vm = shell.Settings;
        var sensors = vm.FanSensors();
        var names = vm.FanSensorNames();
        int idx = -1;
        for (int i = 0; i < sensors.Count; i++)
        {
            if (sensors[i] == id) { idx = i; break; }
        }
        if (idx >= 0 && idx < names.Count && !string.IsNullOrWhiteSpace(names[idx]))
            return names[idx];
        return id;
    }

    private IEnumerable<ComboBox> FanCombos() => FansRows.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<ComboBox>());

    private void OnFanRoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_fansBusy || Shell is not { } shell || sender is not ComboBox { Tag: string role } combo || combo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _fansBusy = true;
        try
        {
            shell.Settings.TrySet(FanControlId(role), tag);
            if (tag == "none") return;
            foreach (var other in FanCombos().Where(c => !ReferenceEquals(c, combo) && c.SelectedItem is ComboBoxItem { Tag: string t } && t == tag))
            {
                other.SelectedItem = other.Items[0];
                shell.Settings.TrySet(FanControlId((string)other.Tag), "none");
            }
        }
        finally { _fansBusy = false; }
    }

    private void OnFansReset(object sender, MouseButtonEventArgs e)
    {
        if (Shell is not { } shell) return;
        foreach (var c in FanCombos().ToList()) shell.Settings.TrySet(FanControlId((string)c.Tag), "auto");
        BuildFanRows(shell);
    }

    // Order of the NetUnitBox items (differs from the enum order).
    private static readonly OpenTurzx.Core.Telemetry.NetUnitMode[] NetUnitOrder =
    {
        OpenTurzx.Core.Telemetry.NetUnitMode.Bytes, OpenTurzx.Core.Telemetry.NetUnitMode.Bits1024,
        OpenTurzx.Core.Telemetry.NetUnitMode.Bytes1000, OpenTurzx.Core.Telemetry.NetUnitMode.Bits,
    };

    private bool _suppressNetUnitOpen;
    private bool _suppressFpsOpen;

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && NetUnitPopup.IsOpen)
        {
            NetUnitPopup.IsOpen = false;
            NetUnitInfoBtn.Focus();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private void OnNetUnitInfoPreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (NetUnitPopup.IsOpen)
        {
            _suppressNetUnitOpen = true;
        }
    }

    private void OnNetUnitInfoClick(object sender, RoutedEventArgs e)
    {
        if (_suppressNetUnitOpen)
        {
            _suppressNetUnitOpen = false;
            NetUnitInfoBtn.Focus();
            return;
        }
        if (NetUnitPopup.IsOpen)
        {
            NetUnitPopup.IsOpen = false;
            NetUnitInfoBtn.Focus();
            return;
        }
        NetUnitPopup.HorizontalOffset = NetUnitInfoBtn.Width + 6;
        NetUnitPopup.VerticalOffset = -4;
        NetUnitInfoBtn.Focus();
        NetUnitPopup.IsOpen = true;
    }

    private void OnNetUnitPopupClosed(object? sender, EventArgs e)
    {
        if (!_suppressNetUnitOpen && NetUnitPopup.IsKeyboardFocusWithin)
        {
            NetUnitInfoBtn.Focus();
        }
    }

    private void OnNetUnitPopupKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            NetUnitPopup.IsOpen = false;
            NetUnitInfoBtn.Focus();
            e.Handled = true;
        }
    }

    private void OnFpsInfoPreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FpsInfoPopup.IsOpen) _suppressFpsOpen = true;
    }

    private void OnFpsInfoClick(object sender, RoutedEventArgs e)
    {
        if (_suppressFpsOpen)
        {
            _suppressFpsOpen = false;
            FpsInfoBtn.Focus();
            return;
        }
        if (FpsInfoPopup.IsOpen)
        {
            FpsInfoPopup.IsOpen = false;
            FpsInfoBtn.Focus();
            return;
        }
        FpsInfoPopup.HorizontalOffset = -90;
        FpsInfoPopup.VerticalOffset = -4;
        FpsInfoBtn.Focus();
        FpsInfoPopup.IsOpen = true;
    }

    private void OnFpsPopupClosed(object? sender, EventArgs e)
    {
        if (!_suppressFpsOpen && FpsInfoPopup.IsKeyboardFocusWithin) FpsInfoBtn.Focus();
    }

    private void OnFpsPopupKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            FpsInfoPopup.IsOpen = false;
            FpsInfoBtn.Focus();
            e.Handled = true;
        }
    }

    private void ReloadDisplayFps(ShellModel shell)
    {
        var raw = shell.Settings.GetValue("Set.Display.RefreshMs");
        bool is4Fps = raw != "1000";
        var wasInit = _init;
        _init = true;
        try { FpsSlider.Value = is4Fps ? 2 : 1; }
        finally { _init = wasInit; }
        FpsValueText.Text = is4Fps ? "4 FPS" : "1 FPS";
    }

    private void OnFpsSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Shell is not { } shell || FpsValueText is null) return;
        bool is4Fps = (int)e.NewValue >= 2;
        FpsValueText.Text = is4Fps ? "4 FPS" : "1 FPS";
        if (!_init)
        {
            shell.Settings.TrySet("Set.Display.RefreshMs", is4Fps ? "250" : "1000");
        }
    }

    private void OnNetUnitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_init || Shell is not { } shell || NetUnitBox.SelectedIndex < 0)
        {
            return;
        }

        shell.Settings.NetUnitMode = NetUnitOrder[NetUnitBox.SelectedIndex];
    }

    // K2: heading centred over the right column (canvas 497..869), 1 px lines 12 px from the text.
    private void CentreThemeHeading()
    {
        const double Left = 497, Right = 869, TextGap = 12;
        ThemeHeading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = ThemeHeading.DesiredSize.Width;
        var textLeft = Math.Round((Left + Right - width) / 2);
        Canvas.SetLeft(ThemeHeading, textLeft);
        HeadLineLeft.Width = Math.Max(0, textLeft - TextGap - Left);
        var rightStart = Math.Round(textLeft + width + TextGap);
        Canvas.SetLeft(HeadLineRight, rightStart);
        HeadLineRight.Width = Math.Max(0, Right - rightStart);
    }

    private void FillLanguages(ShellModel shell)
    {
        LanguageBox.Items.Clear();
        var auto = new ComboBoxItem { Tag = "auto" };
        auto.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding("[set.common.auto.label]") { Source = shell });
        LanguageBox.Items.Add(auto);
        AutomationProperties.SetName(auto, shell["set.common.auto.label"]);
        var uiTag = shell.Loc?.ResolvedTag;
        foreach (var (tag, name) in UiLanguages)
        {
            var translated = uiTag is null ? null : shell["lang.name." + tag];
            var text = LanguageRowText(uiTag, tag, name, translated);
            var item = new ComboBoxItem { Tag = tag, Content = name };
            if (text != name) { item.ContentTemplate = LanguageRowTemplate(translated!, LanguageBracketItalic(uiTag!)); }
            AutomationProperties.SetName(item, text);
            LanguageBox.Items.Add(item);
        }
    }

    private void RebuildLanguageRows(ShellModel shell)
    {
        var wasInit = _init;
        _init = true;
        try
        {
            FillLanguages(shell);
            ReloadLanguage(shell.Settings);
        }
        finally
        {
            _init = wasInit;
        }
    }

    // Save / revert from the view model: show the stored (or pending) language again.
    private void ReloadLanguage(SettingsViewModel vm)
    {
        var wasInit = _init;
        _init = true;
        try
        {
            var value = Convert.ToString(vm.GetValue("Set.General.Language"));
            LanguageBox.SelectedItem = LanguageBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, value)) ?? LanguageBox.Items[0];
        }
        finally
        {
            _init = wasInit;
        }
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_init && Shell is { } shell && LanguageBox.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            shell.Settings.TrySet("Set.General.Language", tag);
        }
    }

    private void OnThemeRadio(object sender, RoutedEventArgs e)
    {
        if (!_init && Shell is { } shell && sender is RadioButton { Uid: { Length: > 0 } mode })
        {
            shell.Settings.TrySet("Set.General.Theme", mode);
        }
    }

    // T1052: show the stored (or pending) step; ja/ko/zh* show the default step, dimmed, and keep the stored one.
    private void ReloadFontWeight(ShellModel shell)
    {
        var language = shell.Loc?.ResolvedTag ?? "en";
        _ = int.TryParse(shell.Settings.GetValue("Set.General.FontWeight"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stored);
        var supported = FontWeightManager.EffectiveStep(4, language) == 4; // the language list lives in FontWeightManager only
        var wasInit = _init;
        _init = true;
        try
        {
            FontWeightSlider.Value = FontWeightManager.EffectiveStep(stored, language);
        }
        finally
        {
            _init = wasInit;
        }

        FontWeightBlock.IsEnabled = supported;
        FontWeightBlock.Opacity = supported ? 1 : 0.5; // same disabled look as S21.Check / S21.RadioSquare
        FontWeightStepName.Text = shell["set.general.fontweight." + (int)FontWeightSlider.Value];
    }

    private void OnFontWeightSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Shell is not { } shell || FontWeightStepName is null) { return; }
        var step = ((int)e.NewValue).ToString(CultureInfo.InvariantCulture);
        FontWeightStepName.Text = shell["set.general.fontweight." + step];
        if (!_init)
        {
            shell.Settings.TrySet("Set.General.FontWeight", step);
        }
    }

    private void OnSensorChanged(object sender, SelectionChangedEventArgs e)
    {
        var combo = (ComboBox)sender;
        if (!_init && Shell is { } shell && combo.SelectedItem is ComboBoxItem { Tag: string tag })
        {
            shell.Settings.TrySet(IdOf(combo), tag);
        }
    }

    private void FillSensors(ShellModel shell)
    {
        foreach (var combo in Descendants(this).OfType<ComboBox>().Where(c => IdOf(c).StartsWith("Set.Sensors.", StringComparison.Ordinal)))
        {
            combo.SelectionChanged -= OnSensorChanged;
            combo.Items.Clear();
            var opts = shell.Settings.SensorOptions(IdOf(combo));
            foreach (var o in opts)
            {
                combo.Items.Add(new ComboBoxItem { Tag = o, Content = o == "auto" ? shell["set.common.auto.label"] : o });
            }
            var cur = shell.Settings.GetValue(IdOf(combo));
            combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, cur)) ?? combo.Items[0];
            combo.SelectionChanged += OnSensorChanged;
        }
    }

    private void OnIgnoreChanged(object sender, TextChangedEventArgs e)
    {
    }
}
