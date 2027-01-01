// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenTurzx.App.Motion;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App.Views;

// S14 sec 2.2 navigation rail. Texts come from the DataContext indexer (lang keys); English fallbacks when none is set.
public partial class RailView : UserControl
{
    // Reference rail colours (sampled from the TURZX-OWM look): solid blue to mid-height, then fading to lilac.

    private StateTextConverter StateText => (StateTextConverter)Resources["StateTextC"];

    private readonly (RailNavButton Button, TextBlock Label, string Key, string Fallback)[] _items;
    private string _active = "Nav.Info";
    private SettingsStoreAdapter? _langAdapter;

    public RailView()
    {
        InitializeComponent();
        _items = new[]
        {
            (NavInfo, LblInfo, "ui.nav.info", "Info"),
            (NavSettings, LblSettings, "nav.settings.label", "Settings"),
            (NavSysInfo, LblSysInfo, "sysinfo.nav", "SysInfo"),
        };
        Brand.Text = "TURZX";
        BrandOpen.Text = "Open";
        BrandOwm.Text = "OWM";
        AutomationProperties.SetName(Brand, Brand.Text);
        IcoSettings.Text = "";
        // x:Name doubles as UIA AutomationId when none is set: drop names that are not registered ids (fields stay assigned).
        foreach (var named in new FrameworkElement[]
        {
            RailRoot, NavPanel, Created, UpdateLayer, UpdateText, UpdateStatus, UpdateIcon, LblInfo, IcoSettings, LblSettings, IcoSysInfo, LblSysInfo, BrandOpen, BrandOwm,
        })
        {
            named.ClearValue(FrameworkElement.NameProperty);
        }

        Loaded += (_, _) => { Refresh(); HookMenuDismiss(); SubscribeLanguage(); };
        Unloaded += (_, _) => { UnhookMenuDismiss(); UnsubscribeLanguage(); };
        DataContextChanged += (_, _) => Refresh();
        LayoutUpdated += (_, _) => PlaceUpdateIcon();
        Refresh();
    }

    // Raised when the refresh icon beside the version is clicked.
    public event EventHandler? UpdateCheckRequested;

    // Raised when the new version link is clicked.
    public event EventHandler? UpdateOpenRequested;

    private string? _available;

    // Lang key of the answer to a manual check, until it is closed or a newer version is known.
    private string? _answer;

    // Shows the link for a newer version; null or empty brings the refresh icon back.
    public void SetAvailableVersion(string? version)
    {
        _available = string.IsNullOrWhiteSpace(version) ? null : version;
        if (_available is not null) _answer = null;
        ShowUpdateState();
    }

    // Shows the answer of a manual check in place of the refresh icon; a newer version wins over it.
    public void ShowCheckAnswer(string key)
    {
        if (_available is not null) return;
        _answer = key;
        ShowUpdateState();
    }

    private void ShowUpdateState()
    {
        var found = _available is not null;
        var text = found ? T("update.available.link", "Version {version} is available").Replace("{version}", _available, StringComparison.Ordinal) : string.Empty;
        UpdateText.Text = text;
        AutomationProperties.SetName(UpdateOpen, text);
        UpdateOpen.Visibility = found ? Visibility.Visible : Visibility.Hidden;
        var answered = _answer is not null;
        UpdateStatus.Text = _answer switch
        {
            "banner.update.latest" => T(_answer, "You have the latest version."),
            null => string.Empty,
            _ => T(_answer, "Update check failed."),
        };
        UpdateStatus.Visibility = answered ? Visibility.Visible : Visibility.Hidden;
        UpdateDismiss.Visibility = answered ? Visibility.Visible : Visibility.Collapsed;
        var close = T("common.close.btn", "Close");
        AutomationProperties.SetName(UpdateDismiss, close);
        UpdateDismiss.ToolTip = close;
        UpdateCheck.Visibility = found || answered ? Visibility.Collapsed : Visibility.Visible;
        Credits.Margin = new Thickness(0, found || answered ? 12 : 3, 0, 0);
        Created.Margin = new Thickness(0, 0, 0, found || answered ? 15 : 24);
    }

    private void PlaceUpdateIcon()
    {
        if (!Version.IsArrangeValid || Version.ActualWidth <= 0 || !UpdateLayer.IsAncestorOf(UpdateCheck) || !RailRoot.IsAncestorOf(Version)) return;
        var origin = Version.TransformToVisual(UpdateLayer).Transform(default);
        var end = Version.ContentEnd.GetCharacterRect(System.Windows.Documents.LogicalDirection.Backward);
        if (end.IsEmpty) return;
        var left = Math.Round(origin.X + end.Right + 1);
        var top = Math.Round(origin.Y + (Version.ActualHeight / 2) - 11);
        if (Canvas.GetLeft(UpdateCheck) != left) Canvas.SetLeft(UpdateCheck, left);
        if (Canvas.GetTop(UpdateCheck) != top) Canvas.SetTop(UpdateCheck, top);
        PlaceDismiss();
    }

    private void PlaceDismiss()
    {
        if (_answer is null || !UpdateStatus.IsArrangeValid || UpdateStatus.ActualWidth <= 0 || !RailRoot.IsAncestorOf(UpdateStatus)) return;
        var origin = UpdateStatus.TransformToVisual(UpdateLayer).Transform(default);
        // The 8 px mark sits in the middle of its 20 px button: 6 px after the text, level with the capitals.
        var left = Math.Round(origin.X + UpdateStatus.ActualWidth);
        var top = Math.Round(origin.Y + (UpdateStatus.ActualHeight / 2) - 9.3);
        if (Canvas.GetLeft(UpdateDismiss) != left) Canvas.SetLeft(UpdateDismiss, left);
        if (Canvas.GetTop(UpdateDismiss) != top) Canvas.SetTop(UpdateDismiss, top);
    }

    private void OnUpdateDismissClick(object sender, RoutedEventArgs e)
    {
        _answer = null;
        ShowUpdateState();
    }

    private void OnUpdateCheckClick(object sender, RoutedEventArgs e) => UpdateCheckRequested?.Invoke(this, EventArgs.Empty);

    private void OnUpdateOpenClick(object sender, RoutedEventArgs e) => UpdateOpenRequested?.Invoke(this, EventArgs.Empty);

    // Raised with the nav AutomationId (Nav.Info ... Nav.About) when a nav item is clicked.
    public event EventHandler<string>? NavRequested;

    // Raised with the row index when a device in the rail list is selected by the user.
    public event EventHandler<int>? DeviceSelected;

    // Raised with the row index when the rename icon of a device row is clicked.
    public event EventHandler<int>? RenameRequested;

    // Raised when the footer "More" link is clicked (opens the About information).
    public event EventHandler? MoreRequested;

    private bool _suppressSelection;

    // Selects (or clears with -1) the device row without raising DeviceSelected.
    public void SetSelectedDevice(int index)
    {
        _suppressSelection = true;
        try
        {
            DeviceList.SelectedIndex = index;
            if (index < 0) CloseEditMenu();
        }
        finally
        {
            _suppressSelection = false;
        }
    }

    // AutomationId of the active nav item; its 3 px marker is shown.
    public string ActiveNav
    {
        get => _active;
        set
        {
            var previous = ButtonOf(_active);
            _active = value;
            foreach (var item in _items)
            {
                item.Button.Tag = AutomationProperties.GetAutomationId(item.Button) == value ? "Active" : null;
            }

            SlideMarker(previous, ButtonOf(value));
        }
    }

    private RailNavButton? ButtonOf(string id) => _items.FirstOrDefault(i => AutomationProperties.GetAutomationId(i.Button) == id).Button;

    // T951: the marker of the new item starts at the old position and slides to its own place.
    private void SlideMarker(RailNavButton? from, RailNavButton? to)
    {
        if (from is null || to is null || from == to || !UiMotion.Enabled || !IsVisible
            || to.Template?.FindName("Marker", to) is not FrameworkElement marker)
        {
            return;
        }

        if (marker.RenderTransform is not TranslateTransform shift || shift.IsFrozen)
        {
            marker.RenderTransform = shift = new TranslateTransform();
        }

        // A run that is still going would hide the new start value.
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        shift.Y = from.TransformToAncestor(this).Transform(default).Y - to.TransformToAncestor(this).Transform(default).Y;
        UiMotion.Animate(shift, TranslateTransform.YProperty, 0, TimeSpan.FromMilliseconds(300), new ExponentialEase { Exponent = 4, EasingMode = EasingMode.EaseOut });
    }

    private static string AppVersion()
    {
        var assembly = typeof(RailView).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = !string.IsNullOrWhiteSpace(info) ? info : assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }

    private string T(string key, string fallback)
    {
        if (DataContext is not null && DataContext.GetType().GetProperty("Item", new[] { typeof(string) }) is { } indexer)
        {
            var text = indexer.GetValue(DataContext, new object[] { key }) as string;
            if (!string.IsNullOrEmpty(text) && !text.StartsWith("[!", StringComparison.Ordinal))
            {
                return text;
            }
        }

        return fallback;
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
            Dispatcher.BeginInvoke(DispatcherPriority.Send, Refresh);
            return;
        }

        Refresh();
    }

    private void Refresh()
    {
        foreach (var item in _items)
        {
            var text = T(item.Key, item.Fallback);
            item.Label.Text = text;
            AutomationProperties.SetName(item.Button, text);
        }

        ActiveNav = _active;
        Version.Text = T("ui.rail.build", "Open TURZX v{version} | {date}").Replace("{version}", AppVersion(), StringComparison.Ordinal).Replace("{date}", BuildDate().ToString("d", CultureInfo.CurrentCulture), StringComparison.Ordinal);
        Credits.Text = T("ui.rail.credits", "Architect: Rikhaartti");
        Created.Text = T("ui.rail.created", "Created with AI Claude Code");
        Unofficial.Text = T("ui.rail.unofficial", "Unofficial community project");
        MoreText.Text = T("ui.rail.more", "More");
        var check = T("set.update.enabled.label", "Check for updates");
        UpdateCheck.ToolTip = check;
        AutomationProperties.SetName(UpdateCheck, check);
        ShowUpdateState();
        var cache = new Dictionary<string, string>();
        StateText.Lookup = key => cache.TryGetValue(key, out var v) ? v : key;
        foreach (var k in new[] { "connecting", "reconnecting", "busy", "disconnected", "off", "connected" }.Select(n => "dev.state." + n)) cache[k] = T(k, k);
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        NavRequested?.Invoke(this, AutomationProperties.GetAutomationId((DependencyObject)sender));
    }

    private static DateTime BuildDate()
    {
        try
        {
            return System.IO.File.GetLastWriteTime(typeof(RailView).Assembly.Location);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return DateTime.Today;
        }
    }

    private void OnDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_suppressSelection && DeviceList.SelectedIndex >= 0)
        {
            DeviceSelected?.Invoke(this, DeviceList.SelectedIndex);
        }
    }

    private int RowIndexOf(object sender) =>
        DeviceList.ItemContainerGenerator.IndexFromContainer(ItemsControl.ContainerFromElement(DeviceList, (DependencyObject)sender));

    private void OnRenameClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var index = RowIndexOf(sender);
        if (index >= 0 && DeviceList.SelectedIndex == index)
        {
            RenameRequested?.Invoke(this, index);
        }
    }

    private async void OnForgetClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var index = RowIndexOf(sender);
        if (index >= 0 && DataContext is ShellModel shell)
        {
            await shell.Devices.ForgetAsync(index);
        }
    }

    // S18 sec 4: the menu is a Popup in the row template, bound to Themes.EditMenuOpen; Click (not Command) so the sync UIA peer works.
    private void OnEditorClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var index = RowIndexOf(sender);
        if (index < 0 || DeviceList.SelectedIndex != index) return;
        var themes = (DataContext as ShellModel)?.Themes;
        ActiveTrigger = sender as FrameworkElement;
        themes?.ToggleEditMenuCommand.Execute(null);
        if (themes?.EditMenuOpen == true) PositionMenu(sender as Visual);
    }

    /// <summary>Editor icon that opened the menu last (anchor of the editor drop-list).</summary>
    public FrameworkElement? ActiveTrigger { get; private set; }

    /// <summary>Overlay that hosts the editor menu; set by MainWindow. Its Margin is moved under the clicked trigger.</summary>
    public FrameworkElement? MenuHost { get; set; }

    // Menu opens directly under the clicked icon: left edge = editor glyph ink left (5 px in from the 26 px button), gap below its bottom edge.
    private const double MenuDx = 5, MenuGap = 3;

    private void PositionMenu(Visual? trigger)
    {
        if (trigger is null || MenuHost is null || VisualTreeHelper.GetParent(MenuHost) is not Visual parent) return;
        var h = (trigger as FrameworkElement)?.ActualHeight ?? 0;
        var p = trigger.TransformToAncestor(parent).Transform(new Point(0, h));
        MenuHost.Margin = new Thickness(p.X + MenuDx, p.Y + MenuGap, 0, 0);
    }

    private Window? _dismissWin;

    private void HookMenuDismiss()
    {
        if (_dismissWin is not null || Window.GetWindow(this) is not { } w) return;
        _dismissWin = w;
        w.PreviewKeyDown += OnWinKeyDown;
        w.PreviewMouseDown += OnWinMouseDown;
    }

    private void UnhookMenuDismiss()
    {
        if (_dismissWin is null) return;
        _dismissWin.PreviewKeyDown -= OnWinKeyDown;
        _dismissWin.PreviewMouseDown -= OnWinMouseDown;
        _dismissWin = null;
    }

    private void CloseEditMenu()
    {
        if (DataContext is ShellModel m && m.Themes.EditMenuOpen) m.Themes.EditMenuOpen = false;
    }

    private void OnWinKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) CloseEditMenu();
    }

    private void OnWinMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // a trigger click toggles itself; a click inside the menu runs its item, which closes it
        if (e.OriginalSource is DependencyObject d && !IsInside(d, MenuHost) && !IsTrigger(d)) CloseEditMenu();
    }

    private static bool IsTrigger(DependencyObject d)
    {
        for (; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (AutomationProperties.GetAutomationId(d) == "DevDetail.EditMenu.Trigger") return true;
        return false;
    }

    private static bool IsInside(DependencyObject d, DependencyObject? root)
    {
        for (; d is not null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (ReferenceEquals(d, root)) return true;
        return false;
    }

    private void OnMoreClick(object sender, RoutedEventArgs e) => MoreRequested?.Invoke(this, EventArgs.Empty);
}

public sealed class StateTextConverter : IValueConverter
{
    public Func<string, string>? Lookup { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string key ? (Lookup?.Invoke(key) ?? key) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

// Nav item whose UIA Invoke clicks synchronously: the stock peer defers the click, leaving the active marker stale for UIA clients that read right after Invoke.
public sealed class RailNavButton : Button
{
    protected override AutomationPeer OnCreateAutomationPeer() => new SyncPeer(this);

    private sealed class SyncPeer : ButtonAutomationPeer, System.Windows.Automation.Provider.IInvokeProvider
    {
        private readonly RailNavButton _owner;

        public SyncPeer(RailNavButton owner)
            : base(owner) => _owner = owner;

        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

        void System.Windows.Automation.Provider.IInvokeProvider.Invoke()
        {
            if (!IsEnabled())
            {
                throw new System.Windows.Automation.ElementNotEnabledException();
            }

            _owner.OnClick(); // Click + Command, synchronously
        }
    }
}
