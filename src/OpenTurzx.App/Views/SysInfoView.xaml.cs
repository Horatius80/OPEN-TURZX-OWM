// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App.Views;

// S25 SysInfo page (Layout v3). Cards are rebuilt from SysInfoViewModel.Groups; a group without rows is a Collapsed card.
// All colours come from the Info.* theme tokens via DynamicResource so light and dark both work.
public partial class SysInfoView : UserControl
{
    // S25b final: left CPU, GPU, FANS; right RAM, STORAGE, NETWORK. Hue token = Info page colour of the card.
    private static readonly (string Title, string Id, bool Right, string Hue)[] Cards =
    {
        ("sysinfo.group.cpu", "SysInfo.Card.Cpu", false, "Info.HdrCpu"),
        ("sysinfo.group.gpu", "SysInfo.Card.Gpu", false, "Info.HdrGpu"),
        ("sysinfo.group.fans", "SysInfo.Card.Fans", false, "Info.HdrSys"),
        ("sysinfo.group.mb", "SysInfo.Card.Mb", true, "Info.HdrSys"),
        ("sysinfo.group.ram", "SysInfo.Card.Ram", true, "Info.HdrRam"),
        ("sysinfo.group.storage", "SysInfo.Card.Storage", true, "Info.HdrSys"),
        ("sysinfo.group.network", "SysInfo.Card.Net", true, "Info.HdrSys"),
    };

    // S25c v2: per column pitch in [22, 32] (whole-pixel steps); everything else derives from the pitch.
    private sealed record Density(double Font, double Line, double Slot, double Bar, double Gap);

    private const double PitchMax = 32;
    private const double PitchMin = 22;

    private static Density ForPitch(double p)
    {
        var bar = p >= 27 ? 6 : 4;
        var font = p >= 26 ? 15 : p >= 24 ? 14 : 13;
        var gap = p >= 28 ? 8 : p >= 24 ? 6 : 4;
        var line = Math.Min(font == 15 ? 22 : font == 14 ? 20 : 18, p - bar);
        return new Density(font, line, p - line, bar, gap);
    }

    private const double UnitColumnWidth = 44;

    private Density _d = ForPitch(PitchMax);
    private double _tightened;
    private double _lastHeight = -1;

    private readonly InfoLoc _loc = new();
    private SysInfoViewModel? _vm;
    private SettingsStoreAdapter? _langAdapter;
    private string _structKey = "";
    private readonly Dictionary<(string, int), (TextBlock Label, TextBlock Number, TextBlock Unit, Grid? Bar)> _live = new();
    private string _curTitle = "";
    private int _curRow;
    private string? _openCard; // S25d: card whose picker popup is open (survives page rebuilds)
    private readonly Dictionary<string, Popup> _popups = new();

    // Titles of the cards that carry a device picker -> VM card key + automation suffix.
    private static readonly Dictionary<string, (string Card, string Suffix)> Pickers = new()
    {
        ["sysinfo.group.storage"] = ("storage", "Storage"),
        ["sysinfo.group.network"] = ("network", "Network"),
        ["sysinfo.group.fans"] = ("fans", "Fans"),
    };

    private const string FunnelGlyph = "";

    private static ControlTemplate FlatButton() => (ControlTemplate)XamlReader.Parse(
        "<ControlTemplate TargetType=\"Button\" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
        + "<Border x:Name=\"B\" CornerRadius=\"3\" BorderThickness=\"{TemplateBinding BorderThickness}\" BorderBrush=\"{TemplateBinding BorderBrush}\" Background=\"{TemplateBinding Background}\" Padding=\"{TemplateBinding Padding}\">"
        + "<ContentPresenter HorizontalAlignment=\"Center\" VerticalAlignment=\"Center\"/></Border>"
        + "<ControlTemplate.Triggers><Trigger Property=\"IsMouseOver\" Value=\"True\"><Setter TargetName=\"B\" Property=\"Background\" Value=\"#33FFFFFF\"/></Trigger>"
        + "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"B\" Property=\"BorderThickness\" Value=\"2\"/></Trigger></ControlTemplate.Triggers></ControlTemplate>");

    public SysInfoView()
    {
        InitializeComponent();
        AutomationProperties.SetName(this, _loc["sysinfo.nav"]);
        Scroller.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged && Math.Abs(Scroller.ActualHeight - _lastHeight) > 0.5)
            {
                Rebuild();
            }
        };
        Loaded += (_, _) => SubscribeLanguage();
        Unloaded += (_, _) => UnsubscribeLanguage();
        Rebuild();
    }

    public void Attach(SysInfoViewModel viewModel)
    {
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmChanged;
        }

        _vm = viewModel;
        DataContext = viewModel;
        viewModel.PropertyChanged += OnVmChanged;
        Rebuild();
    }

    // T1068: subscribed on Loaded, i.e. after MainWindow subscribed, so InfoLoc and ShellModel already hold the new language.
    private void SubscribeLanguage()
    {
        if (_langAdapter is null && Window.GetWindow(this) is { DataContext: ShellModel { Settings.Store: SettingsStoreAdapter a } } window)
        {
            _langAdapter = a;
            SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
            window.Closed += (_, _) => UnsubscribeLanguage();
        }
    }

    private void UnsubscribeLanguage()
    {
        SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
        _langAdapter = null;
    }

    private void OnLanguageChanged(SettingsStoreAdapter s, LocalizationService loc)
    {
        if (s != _langAdapter || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Send, () => ApplyLanguage(loc));
            return;
        }

        ApplyLanguage(loc);
    }

    private void ApplyLanguage(LocalizationService loc)
    {
        AutomationProperties.SetName(this, loc.Get("sysinfo.nav"));
        Rebuild();
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SysInfoViewModel.Groups))
        {
            var key = StructureKey();
            if (key != _structKey)
            {
                Rebuild();
            }
            else
            {
                UpdateValues();
            }
        }
    }

    // S25e: groups, row keys/labels, Text, bar presence and entry-line text; values are excluded.
    private string StructureKey()
    {
        var sb = new System.Text.StringBuilder();
        foreach (var g in _vm?.Groups ?? Array.Empty<SysInfoGroup>())
        {
            sb.Append('|').Append(g.TitleKey);
            foreach (var r in g.Rows)
            {
                sb.Append('\n').Append(r.LabelKey).Append('\u0001').Append(r.LabelKey is null ? r.Text : null).Append('\u0001').Append(r.Fraction.HasValue);
                if (r.LabelKey is null && r.Text is null)
                {
                    sb.Append('\u0001').Append(r.Value);
                }
            }
        }

        return sb.ToString();
    }

    private void UpdateValues()
    {
        foreach (var g in _vm?.Groups ?? Array.Empty<SysInfoGroup>())
        {
            for (var i = 0; i < g.Rows.Count; i++)
            {
                var row = g.Rows[i];
                if (!_live.TryGetValue((g.TitleKey, i), out var live))
                {
                    continue;
                }

                if (row.LabelKey is not null && row.Text is not null)
                {
                    live.Label.Text = row.Text;
                    live.Label.ToolTip = row.Text;
                }

                live.Number.Text = row.Number;
                live.Number.ToolTip = row.Value;
                live.Unit.Text = row.Unit;
                if (live.Bar is { } bar && row.Fraction is { } f)
                {
                    SetFraction(bar, Math.Clamp(f, 0, 1));
                }
            }
        }
    }

    private static void SetFraction(Grid inner, double fraction)
    {
        inner.ColumnDefinitions[0].Width = new GridLength(fraction, GridUnitType.Star);
        inner.ColumnDefinitions[1].Width = new GridLength(1 - fraction, GridUnitType.Star);
    }

    // Measure-based density: each column independently takes the largest pitch that fits the viewport (no layout loops).
    private void Rebuild()
    {
        foreach (var old in _popups.Values) old.IsOpen = false;
        _popups.Clear();
        _lastHeight = Scroller.ActualHeight;
        _structKey = StructureKey();
        _live.Clear();
        var left = FitColumn(false, _lastHeight);
        var right = FitColumn(true, _lastHeight);
        if (_openCard is { } openCard && _popups.TryGetValue(openCard, out var openPopup))
        {
            openPopup.IsOpen = true;
        }
        Host.Margin = new Thickness(Host.Margin.Left, Host.Margin.Top, Host.Margin.Right, BottomMargin(Math.Min(left, right)));
        var tag = "density:L" + left.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "/R" + right.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        Tag = tag;
        AutomationProperties.SetItemStatus(this, tag);
    }

    // Bottom page margin shrinks with the pitch (30 at 32 = today's look, 4 at 24 and below) so a dense column still fits without a scrollbar.
    private static double BottomMargin(double pitch) => 4 + Math.Max(0, pitch - 24) * 3.25;

    private double FitColumn(bool right, double viewport)
    {
        var column = right ? RightColumn : LeftColumn;
        var pitch = PitchMax;
        for (; ; pitch -= 1)
        {
            BuildColumn(right, pitch);
            var avail = viewport - Host.Margin.Top - BottomMargin(pitch);
            if (viewport <= 0 || pitch <= PitchMin)
            {
                return pitch;
            }

            column.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            // Height freed by the tighter RAM/storage lists must not raise the pitch (the other cards keep their size).
            if (column.DesiredSize.Height + Math.Max(0, _tightened) <= avail + 0.01)
            {
                return pitch;
            }
        }
    }

    private void BuildColumn(bool right, double pitch)
    {
        _d = ForPitch(pitch);
        _tightened = 0;
        var column = right ? RightColumn : LeftColumn;
        foreach (var k in _live.Keys.Where(k => Cards.Any(c => c.Right == right && c.Title == k.Item1)).ToList())
        {
            _live.Remove(k);
        }

        column.Children.Clear();
        foreach (var (title, id, isRight, hue) in Cards)
        {
            if (isRight != right)
            {
                continue;
            }

            var group = _vm?.Groups.FirstOrDefault(g => g.TitleKey == title);
            var card = BuildCard(title, id, hue, group);
            if (group is null)
            {
                card.Visibility = Visibility.Collapsed;
            }
            else
            {
                var visibleBefore = column.Children.OfType<FrameworkElement>().Any(c => c.Visibility == Visibility.Visible);
                card.Margin = new Thickness(0, visibleBefore ? 10 : 0, 0, 0);
            }

            column.Children.Add(card);
        }
    }

    private FrameworkElement BuildCard(string titleKey, string id, string hue, SysInfoGroup? group)
    {
        var title = new TextBlock { Text = _loc[titleKey].ToUpper(System.Globalization.CultureInfo.CurrentUICulture), Tag = "StripTitle", FontSize = 16, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "TitleFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, "Info.OnHueText");
        var strip = new Border { Height = 34, CornerRadius = new CornerRadius(10, 10, 0, 0), Padding = new Thickness(20, 0, 20, 0), Child = title };
        strip.SetResourceReference(Border.BackgroundProperty, hue);
        if (titleKey == "sysinfo.group.fans" && _vm is { FanSensorsMissing: true })
        {
            title.ToolTip = _loc["sysinfo.fans.driverHint"];
        }

        if (Pickers.TryGetValue(titleKey, out var picker) && _vm?.Visibility is not null && group is not null)
        {
            strip.Padding = new Thickness(20, 0, 10, 0);
            strip.Child = null;
            strip.Child = BuildStripWithPicker(title, picker.Card, picker.Suffix, hue, group);
        }

        var rows = new StackPanel { Margin = new Thickness(20, 8, 20, 7) };
        var devices = group?.Devices;
        var devIndex = 0;
        var devLeft = 0;
        StackPanel? dev = null;
        Pickers.TryGetValue(titleKey, out var pk);
        void Flush()
        {
            if (dev is not null)
            {
                rows.Children.Add(dev);
                dev = null;
            }
        }

        // Rows of one device go into one wrapper (SysInfo.Row.<id>); the layout is the same vertical stack as before.
        Panel Target()
        {
            if (devices is null)
            {
                return rows;
            }

            if (devLeft == 0 && devIndex < devices.Count)
            {
                Flush();
                var (id, count) = devices[devIndex++];
                devLeft = count;
                dev = new StackPanel();
                AutomationProperties.SetAutomationId(dev, "SysInfo.Row." + id);
                var live = _vm?.Candidates(pk.Card ?? string.Empty).FirstOrDefault(c => c.Id == id)?.LiveValue;
                if (!string.IsNullOrEmpty(live))
                {
                    // Collapsed copy of the picker's live value (the row shows it split into number + unit).
                    dev.Children.Add(new TextBlock { Text = live, Visibility = Visibility.Collapsed });
                }
            }

            devLeft--;
            return (Panel?)dev ?? rows;
        }

        // Uniform rhythm: every text line is 32 px pitch (22 line + 10 bar slot, empty when no bar); one GroupGap before each block start after the first.
        StackPanel? disk = null;
        StackPanel? diskBlock = null;
        _curTitle = titleKey;
        _curRow = -1;
        foreach (var row in group?.Rows ?? Array.Empty<SysInfoRow>())
        {
            _curRow++;
            if (row.LabelKey is null && row.Text is not null)
            {
                var target = Target();
                var top = 0.0;
                if (rows.Children.Count > 0)
                {
                    // user decision 2027-01-01: disk blocks sit half a group gap apart.
                    top = titleKey == "sysinfo.group.storage" && diskBlock is not null ? CloseBlock(diskBlock, _d.Gap / 2) : _d.Gap;
                    _tightened += _d.Gap - top;
                }

                disk = new StackPanel { Margin = new Thickness(0, top, 0, 0) };
                disk.Children.Add(BuildRow(row, hue));
                target.Children.Add(disk);
                diskBlock = disk;
            }
            else if (row.LabelKey == "sysinfo.disk.free" && disk is not null)
            {
                Target();
                disk.Children.Add(BuildRow(row, hue));
                disk = null;
            }
            else
            {
                var target = Target();
                var element = BuildRow(row, hue);
                if (row.LabelKey is null && row.Text is null && rows.Children.Count > 0)
                {
                    ((FrameworkElement)element).Margin = new Thickness(0, _d.Gap + 1, 0, _d.Slot - 1);
                }

                target.Children.Add(element);
            }
        }

        Flush();
        if (titleKey == "sysinfo.group.ram")
        {
            // user decision 2027-01-01: modules sit half a group gap apart, clearly apart from the usage row below them.
            var names = rows.Children.OfType<TextBlock>().ToList();
            for (var i = 0; i < names.Count; i++)
            {
                var margin = new Thickness(0, i == 0 ? 1 : _d.Gap / 2, 0, i == names.Count - 1 ? _d.Slot + _d.Gap + 1 : 0);
                _tightened += names[i].Margin.Top + names[i].Margin.Bottom - margin.Top - margin.Bottom;
                names[i].Margin = margin;
            }
        }

        if (group is { Rows.Count: 0, HiddenCount: > 0 })
        {
            var empty = Text(_loc["sysinfo.filter.allHidden"], "BodyFontRegular");
            empty.Margin = new Thickness(0, 1, 0, _d.Slot - 1);
            AutomationProperties.SetAutomationId(empty, "SysInfo.EmptyState." + (Pickers.TryGetValue(titleKey, out var ek) ? ek.Suffix : titleKey));
            rows.Children.Add(empty);
        }

        var stack = new StackPanel();
        stack.Children.Add(strip);
        stack.Children.Add(rows);
        var card = new Border { CornerRadius = new CornerRadius(10), SnapsToDevicePixels = true, Child = stack };
        card.SetResourceReference(Border.BackgroundProperty, "Info.Body");
        AutomationProperties.SetAutomationId(card, id);
        AutomationProperties.SetName(card, _loc[titleKey]);
        return card;
    }

    // A disk block ends in an empty bar slot: shrink it to the wanted space; returns what the next block still has to add on top.
    private double CloseBlock(Panel block, double space)
    {
        var last = block.Children[^1];
        if (last is Grid row)
        {
            _tightened += row.Margin.Bottom - space;
            row.Margin = new Thickness(0, 0, 0, space);
            return 0;
        }

        var track = (Border)((Panel)last).Children[^1];
        return Math.Max(0, space - track.Margin.Bottom);
    }

    // S25d: title | hidden-count badge | funnel button (option B), plus the popup checklist opening upward.
    private UIElement BuildStripWithPicker(TextBlock title, string card, string suffix, string hue, SysInfoGroup group)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(title);

        var badgeText = new TextBlock { Text = "−" + group.HiddenCount, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
        badgeText.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, hue);
        var badge = new Border
        {
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(8, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText,
            Visibility = group.HiddenCount > 0 ? Visibility.Visible : Visibility.Collapsed,
            ToolTip = _loc["sysinfo.filter.hiddenCount"].Replace("{count}", group.HiddenCount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        badge.SetResourceReference(Border.BackgroundProperty, "Info.OnHueText");
        AutomationProperties.SetAutomationId(badge, "SysInfo.FilterBadge." + suffix);
        Grid.SetColumn(badge, 1);
        grid.Children.Add(badge);

        var glyph = new TextBlock { Text = FunnelGlyph, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Info.OnHueText");
        var button = new SyncButton
        {
            Width = 28,
            Height = 24,
            Template = FlatButton(),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(1),
            Content = glyph,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = _loc["sysinfo.filter.tooltip"],
        };
        button.SetResourceReference(Control.BorderBrushProperty, "Info.OnHueText");
        AutomationProperties.SetAutomationId(button, "SysInfo.Filter." + suffix);
        AutomationProperties.SetName(button, _loc["sysinfo.filter.tooltip"]);
        Grid.SetColumn(button, 2);
        grid.Children.Add(button);

        var popup = BuildPopup(card, suffix, button);
        _popups[card] = popup;
        button.Click += (_, _) =>
        {
            _openCard = popup.IsOpen ? null : card;
            popup.IsOpen = _openCard == card;
        };
        grid.Children.Add(popup);
        return grid;
    }

    // Free space above/below the funnel button inside the window content (8 px gap each side).
    private static (double Above, double Below) FunnelSpace(FrameworkElement button)
    {
        var root = Window.GetWindow(button)?.Content as FrameworkElement;
        if (root is null || root.ActualHeight <= 0)
        {
            return (double.PositiveInfinity, double.PositiveInfinity);
        }

        var top = button.TranslatePoint(new Point(), root).Y;
        return (top - 8, root.ActualHeight - (top + button.ActualHeight) - 8);
    }

    private Popup BuildPopup(string card, string suffix, ButtonBase button)
    {
        var vm = _vm!;
        var model = vm.Visibility!;
        var candidates = vm.Candidates(card);
        var list = new Grid { Margin = new Thickness(12, 8, 12, 8), MinWidth = 280 };
        list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        list.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var items = new StackPanel();
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = items };
        items.Margin = new Thickness(0, 0, 28, 0); // app ScrollBar style Width 24 + 4 px gap
        var syncing = false;
        Grid.SetRow(scroll, 1);
        var tail = new StackPanel();
        Grid.SetRow(tail, 2);
        var head = new TextBlock { Text = _loc["sysinfo.filter.tooltip"].ToUpper(System.Globalization.CultureInfo.CurrentUICulture), FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
        head.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        head.SetResourceReference(TextBlock.ForegroundProperty, "Info.Text");
        list.Children.Add(head);
        list.Children.Add(scroll);
        list.Children.Add(tail);
        foreach (var c in candidates)
        {
            var name = new TextBlock { Text = c.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            var value = new TextBlock { Text = c.LiveValue, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var t in new[] { name, value })
            {
                t.FontSize = 14;
                t.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFontRegular");
                t.SetResourceReference(TextBlock.ForegroundProperty, "Info.Text");
            }

            var line = new Grid { MinWidth = 256 };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(value, 1);
            line.Children.Add(name);
            line.Children.Add(value);
            var item = new CheckBox { Content = line, IsChecked = model.IsVisible(c.Id), Margin = new Thickness(0, 3, 0, 3), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            item.SetResourceReference(StyleProperty, "S21.Check");
            item.Tag = c.Id;
            AutomationProperties.SetAutomationId(item, "SysInfo.FilterItem." + c.Id);
            AutomationProperties.SetName(item, c.Name);
            var id = c.Id;
            void OnChanged(object s, RoutedEventArgs e)
            {
                if (syncing)
                {
                    return;
                }

                model.SetChoice(id, ((CheckBox)s).IsChecked == true ? DeviceVisibilityChoice.Shown : DeviceVisibilityChoice.Hidden);
                vm.Refresh();
            }

            item.Checked += OnChanged;
            item.Unchecked += OnChanged;
            items.Children.Add(item);
        }

        var sep = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
        sep.SetResourceReference(Border.BackgroundProperty, "Brush.Popup.Border");
        tail.Children.Add(sep);
        var resetText = new TextBlock { Text = _loc["sysinfo.filter.reset"], FontSize = 13, TextDecorations = TextDecorations.Underline };
        resetText.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFontRegular");
        resetText.SetResourceReference(TextBlock.ForegroundProperty, "Tok.Accent");
        var reset = new SyncButton { Template = FlatButton(), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Content = resetText, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0, 2, 0, 2) };
        AutomationProperties.SetAutomationId(reset, "SysInfo.FilterReset." + suffix);
        AutomationProperties.SetName(reset, _loc["sysinfo.filter.reset"]);
        reset.Click += (_, _) =>
        {
            model.ResetCard(card, candidates.Select(c => c.Id).ToList());
            vm.Refresh();
            Rebuild(); // checkmarks must follow even when the card structure did not change
        };
        tail.Children.Add(reset);

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = list };
        frame.SetResourceReference(Border.BackgroundProperty, "Brush.Popup.Bg");
        frame.SetResourceReference(Border.BorderBrushProperty, "Brush.Popup.Border");
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetAutomationId(frame, "SysInfo.FilterPopup." + suffix);
        var popup = new Popup
        {
            Child = frame,
            PlacementTarget = button,
            Placement = PlacementMode.Custom,
            CustomPopupPlacementCallback = (popupSize, target, _) =>
            {
                var (above, below) = FunnelSpace(button);
                var x = target.Width - popupSize.Width;
                var chooseAbove = above > below; // tie -> below
                var up = new CustomPopupPlacement(new Point(x, -popupSize.Height), PopupPrimaryAxis.Vertical);
                var down = new CustomPopupPlacement(new Point(x, target.Height), PopupPrimaryAxis.Vertical);
                return chooseAbove ? new[] { up, down } : new[] { down, up };
            },
            StaysOpen = false,
            AllowsTransparency = true,
        };
        frame.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                popup.IsOpen = false;
                button.Focus();
                e.Handled = true;
            }
        };
        popup.Opened += (_, _) =>
        {
            var (above, below) = FunnelSpace(button);
            frame.MaxHeight = Math.Max(120, Math.Max(above, below));
            syncing = true;
            foreach (var cur in vm.Candidates(card))
            {
                var box = items.Children.OfType<CheckBox>().FirstOrDefault(b => Equals(b.Tag, cur.Id));
                if (box is null)
                {
                    continue;
                }

                box.IsChecked = model.IsVisible(cur.Id);
                if (box.Content is Grid g && g.Children.OfType<TextBlock>().LastOrDefault() is { } v)
                {
                    v.Text = cur.LiveValue;
                }
            }

            syncing = false;
            Dispatcher.BeginInvoke(new Action(() => items.Children.OfType<CheckBox>().FirstOrDefault()?.Focus()));
        };
        popup.Closed += (_, _) =>
        {
            if (_popups.TryGetValue(card, out var cur) && ReferenceEquals(cur, popup) && _openCard == card)
            {
                _openCard = null;
            }
        };
        return popup;
    }

    // Entry line (no label): full card inner width, max 2 lines then ellipsis, full string in the tooltip.
    // Metric row (layout A): label left, Number right-aligned + Unit left-aligned in a fixed column, bar UNDER the line when Fraction is set.
    private UIElement BuildRow(SysInfoRow row, string hue)
    {
        if (row.LabelKey is null && row.Text is null)
        {
            var name = Wrapped(row.Value, "BodyFontRegular");
            name.Margin = new Thickness(0, 1, 0, _d.Slot - 1);
            return name;
        }

        var grid = new Grid { Height = _d.Line };
        var literal = row.Text is not null;
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = literal ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = literal ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(UnitColumnWidth) });
        var label = literal
            ? Text(row.Text!, row.LabelKey is null ? "BodyFontRegular" : "BodyFont")
            : Text(_loc[row.LabelKey!].ToUpperInvariant(), "BodyFont");
        if (literal)
        {
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.ToolTip = row.Text;
        }

        label.Margin = new Thickness(0, 0, 12, 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        var number = Text(row.Number, "BodyFont");
        number.Tag = "Number";
        number.TextTrimming = TextTrimming.CharacterEllipsis;
        number.ToolTip = row.Value;
        number.HorizontalAlignment = HorizontalAlignment.Right;
        number.TextAlignment = TextAlignment.Right;
        number.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(number, 1);
        var unit = Text(row.Unit, "BodyFont");
        unit.Tag = "Unit";
        unit.Margin = new Thickness(4, 0, 0, 0);
        unit.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(unit, 2);
        grid.Children.Add(label);
        grid.Children.Add(number);
        grid.Children.Add(unit);
        if (row.Fraction is not { } fraction)
        {
            _live[(_curTitle, _curRow)] = (label, number, unit, null);
            grid.Margin = new Thickness(0, 0, 0, _d.Slot);
            return grid;
        }

        var stack = new StackPanel();
        stack.Children.Add(grid);
        var bar = BuildBar(Math.Clamp(fraction, 0, 1), hue, _d);
        _live[(_curTitle, _curRow)] = (label, number, unit, (Grid)bar.Child);
        stack.Children.Add(bar);
        return stack;
    }

    private static Border BuildBar(double fraction, string hue, Density d)
    {
        var fill = new Border { Tag = "BarFill", CornerRadius = new CornerRadius(4) };
        fill.SetResourceReference(Border.BackgroundProperty, hue);
        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fraction, GridUnitType.Star) });
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - fraction, GridUnitType.Star) });
        inner.Children.Add(fill);
        var track = new Border { Tag = "Bar", Height = d.Bar, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, (d.Slot - d.Bar) / 2, 0, (d.Slot - d.Bar) / 2), Child = inner };
        track.SetResourceReference(Border.BackgroundProperty, "SysInfo.Track");
        return track;
    }

    private TextBlock Wrapped(string text, string fontKey)
    {
        var t = Text(text, fontKey);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.LineHeight = _d.Line;
        t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        t.MaxHeight = _d.Line;
        t.ToolTip = text;
        return t;
    }

    private TextBlock Text(string text, string fontKey)
    {
        var t = new TextBlock { Text = text, FontSize = _d.Font };
        t.SetResourceReference(TextBlock.FontFamilyProperty, fontKey);
        t.SetResourceReference(TextBlock.ForegroundProperty, "Info.Text");
        return t;
    }
}

// Button whose UIA Invoke runs the click synchronously (the stock peer defers it to the dispatcher queue).
internal sealed class SyncButton : Button
{
    internal void PerformClick() => OnClick();

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new SyncButtonPeer(this);

    private sealed class SyncButtonPeer : System.Windows.Automation.Peers.ButtonAutomationPeer, System.Windows.Automation.Provider.IInvokeProvider
    {
        public SyncButtonPeer(SyncButton owner) : base(owner) { }

        public override object? GetPattern(System.Windows.Automation.Peers.PatternInterface pattern) =>
            pattern == System.Windows.Automation.Peers.PatternInterface.Invoke ? this : base.GetPattern(pattern);

        void System.Windows.Automation.Provider.IInvokeProvider.Invoke()
        {
            if (!IsEnabled())
            {
                throw new System.Windows.Automation.ElementNotEnabledException();
            }

            ((SyncButton)Owner).PerformClick();
        }
    }
}
