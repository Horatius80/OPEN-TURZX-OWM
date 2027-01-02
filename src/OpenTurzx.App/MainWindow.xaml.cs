// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;

namespace OpenTurzx.App;

public partial class MainWindow : System.Windows.Window
{
    // S18 sec 8 Motivy list: hover bolds only the name; wheel 120 px/notch; pick closes; above/below placement with 10-px window margins.
    private void ThemeName_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e) => ((System.Windows.Controls.TextBlock)sender).FontWeight = System.Windows.FontWeights.Bold;

    private void ThemeName_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e) => ((System.Windows.Controls.TextBlock)sender).ClearValue(System.Windows.Controls.TextBlock.FontWeightProperty);

    private bool _themeNavKey;

    private void ThemeCombo_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        _themeNavKey = e.Key is System.Windows.Input.Key.Up or System.Windows.Input.Key.Down
            or System.Windows.Input.Key.PageUp or System.Windows.Input.Key.PageDown
            or System.Windows.Input.Key.Home or System.Windows.Input.Key.End;
    }

    private void ThemeCombo_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e) => _themeNavKey = false;

    private void ThemeList_Wheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        var sv = (System.Windows.Controls.ScrollViewer)sender;
        int dir = Math.Sign(e.Delta);
        if (dir == 0) return;
        double step = sv.CanContentScroll ? 1.0 : 86.0;
        sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - dir * step));
        e.Handled = true;
    }

    private void ThemeList_BringIntoView(object sender, System.Windows.RequestBringIntoViewEventArgs e)
    {
        // Only allow BringIntoView on explicit keyboard navigation; block all hover-edge auto-scrolling.
        if (!_themeNavKey)
        {
            e.Handled = true;
        }
    }

    private void ThemeCombo_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // shortcut: closes in the same tick; spec closes one tick later, which only guards the opening mouse-up (ClickMode=Press already does).
        // A search rebuild of the list also changes the selection; only a user pick closes.
        if (e.AddedItems.Count == 0 || DataContext is ShellModel { IsSyncing: true }) return;
        if (sender is System.Windows.Controls.ComboBox cb && cb.IsDropDownOpen) cb.IsDropDownOpen = false;
    }

    private void OnThemeLike(object sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ShellModel m && sender is System.Windows.FrameworkElement { DataContext: ThemeItem item }) m.Themes.ToggleLike(item.Index);
    }

    private Views.RailView _rail = null!;
    private OpenTurzx.App.Editor.Dialogs.NewThemeDialog? _nameDialog;

    private static readonly Action<System.Windows.Window> ModalShower = w => w.ShowDialog();

    /// <summary>Shows the name dialog; production is modal (ShowDialog), tests inject a non-blocking shower.</summary>
    internal Action<System.Windows.Window> NameDialogShower { get; set; } = ModalShower;

    internal bool NameDialogShowsModal => ReferenceEquals(NameDialogShower, ModalShower);

    // S18 sec 8 "Novy motiv": modal name dialog owned by the main window, OK opens the editor with an empty theme.
    private void AskNewThemeName()
    {
        if (DataContext is not ShellModel m || _nameDialog is { IsVisible: true }) return;
        if (EditorOpener?.TargetDisplayLookup?.Invoke() is { } d)
            (OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceName, OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceW, OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceH) = d;
        _nameDialog = new OpenTurzx.App.Editor.Dialogs.NewThemeDialog(m.Themes.Names) { Owner = this };
        NameDialogShower(_nameDialog);
        if (_nameDialog.Result == true) m.Themes.NewTheme(_nameDialog.ThemeName, _nameDialog.ThemeWidth, _nameDialog.ThemeHeight);
    }

    // S18 sec 8 "Otevřít motiv...": the Motivy drop-list, anchored at the editor icon; the pick opens the editor.
    private void OpenEditorList()
    {
        if (DataContext is not ShellModel m || _rail.ActiveTrigger is not { } icon) return;
        var cb = FindVisual<System.Windows.Controls.ComboBox>(this, "DevDetail.Theme.Combo");
        if (cb is null) return;
        _editorAnchor = icon;
        m.EditorPickMode = true;
        cb.SelectedItem = null; // so picking the current theme still raises a change
        cb.IsDropDownOpen = true;
    }

    private System.Windows.FrameworkElement? _editorAnchor;

    private static T? FindVisual<T>(System.Windows.DependencyObject root, string id) where T : System.Windows.FrameworkElement
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t && System.Windows.Automation.AutomationProperties.GetAutomationId(t) == id) return t;
            if (FindVisual<T>(c, id) is { } f) return f;
        }

        return null;
    }

    private void OnRefreshThemesClick(object? sender, System.Windows.RoutedEventArgs e)
    {
        if (DataContext is ShellModel m) m.Themes.RefreshList();
    }

    private void ThemeCombo_Closed(object? sender, EventArgs e)
    {
        var anchor = _editorAnchor; // the combo re-takes focus after this event; put it back on the icon afterwards
        if (anchor is not null) Dispatcher.BeginInvoke(new Action(() => anchor.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        _editorAnchor = null;
        if (DataContext is ShellModel m)
        {
            m.EditorPickMode = false;
            if (m.Themes.SearchText.Length > 0)
            {
                m.Themes.SearchText = string.Empty;
                m.Themes.RefreshList(); // restores the per-device selection
            }

            m.RefreshActiveTheme(); // combo shows the real current theme again
        }
    }

    private void ThemeCombo_Opened(object? sender, EventArgs e)
    {
        var cb = (System.Windows.Controls.ComboBox)sender!;
        if (cb.Template.FindName("PART_Popup", cb) is not System.Windows.Controls.Primitives.Popup pop || pop.Child is not System.Windows.Controls.Border pb) return;
        var topLeft = cb.TranslatePoint(new System.Windows.Point(0, 0), this);
        var win = ((System.Windows.FrameworkElement)Content).ActualHeight;
        var winW = ((System.Windows.FrameworkElement)Content).ActualWidth;
        double above = topLeft.Y - 4 - 10, below = win - (topLeft.Y + cb.ActualHeight + 4) - 10;
        pb.Height = double.NaN;
        pb.MaxHeight = double.PositiveInfinity;
        pb.Measure(new System.Windows.Size(pb.Width, double.PositiveInfinity));
        var full = pb.DesiredSize.Height;
        var openBelow = above < 300 && below > above;
        pb.MaxHeight = Math.Max(60, Math.Min(full, openBelow ? below : above));
        pb.Height = pb.MaxHeight; // fixed while open: filtering must not detach an upward popup
        pop.VerticalOffset = openBelow ? cb.ActualHeight + 4 : -(pb.MaxHeight + 4);
        pop.HorizontalOffset = Math.Max(10 - topLeft.X, Math.Min(0, winW - 10 - pb.Width - topLeft.X));
        if (_editorAnchor is { } icon)
        {
            // Editor list: left edge 8 px right of the icon, vertically centred on it, clamped inside the window with 10-px margins.
            var ip = icon.TranslatePoint(new System.Windows.Point(0, 0), this);
            pb.MaxHeight = Math.Max(60, Math.Min(full, win - 20));
            var h = Math.Min(full, pb.MaxHeight);
            pb.Height = h;
            var top = Math.Max(10, Math.Min(win - 10 - h, ip.Y + icon.ActualHeight / 2 - h / 2));
            var left = Math.Max(10, Math.Min(winW - 10 - pb.Width, ip.X + icon.ActualWidth + 8));
            pop.VerticalOffset = top - topLeft.Y;
            pop.HorizontalOffset = left - topLeft.X;
        }
    }

    // S09 WIN-FIT (A26b): injected work area (production: Win32WorkAreaProvider, set on SourceInitialized).
    private IWorkAreaProvider? _workArea;
    private bool _fitScaled;

    public IWorkAreaProvider? WorkAreaProvider
    {
        get => _workArea;
        set
        {
            _workArea = value;
            if (System.Windows.PresentationSource.FromVisual(this) is not null)
            {
                ApplyWinFit();
            }
        }
    }

    // f = min(1, workW/1140, workH/800); f = 1 leaves no transform. Window outer size follows f.
    internal void ApplyWinFit()
    {
        if (_workArea is null)
        {
            return;
        }

        var wa = _workArea.WorkArea;
        var f = Math.Min(1.0, Math.Min(wa.Width / 1140.0, wa.Height / 800.0));
        if (!(f > 0))
        {
            return;
        }

        if (Content is System.Windows.FrameworkElement root)
        {
            if (f >= 1.0)
            {
                if (root.LayoutTransform is not null && !root.LayoutTransform.Value.IsIdentity)
                {
                    root.ClearValue(System.Windows.FrameworkElement.LayoutTransformProperty);
                }
            }
            else if (root.LayoutTransform is System.Windows.Media.ScaleTransform { IsFrozen: false } st)
            {
                st.ScaleX = f;
                st.ScaleY = f;
            }
            else
            {
                root.LayoutTransform = new System.Windows.Media.ScaleTransform(f, f);
            }
        }

        // A26b: outer = 1140f x 800f.
        if (f >= 1.0 && !_fitScaled)
        {
            return;
        }

        _fitScaled = f < 1.0;
        var w = 1140.0 * f;
        var h = 800.0 * f;
        if (Math.Abs(Width - w) > 0.01) Width = w;
        if (Math.Abs(Height - h) > 0.01) Height = h;
        UpdateLayout();
    }

    protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyWinFit();
    }

    protected override void OnLocationChanged(System.EventArgs e)
    {
        base.OnLocationChanged(e);
        // Monitor change: provider reports the new monitor's work area; unchanged values are a no-op.
        if (IsLoaded)
        {
            ApplyWinFit();
        }
    }

    public MainWindow()
        : this((ShellModel?)null)
    {
    }

    public MainWindow(
        DeviceListViewModel devices,
        ThemeLibraryViewModel themes,
        SettingsViewModel settings,
        WeatherViewModel weather)
        : this(devices, themes, settings, weather, ShellModel.LoadShipped())
    {
    }

    public MainWindow(
        DeviceListViewModel devices,
        ThemeLibraryViewModel themes,
        SettingsViewModel settings,
        WeatherViewModel weather,
        LocalizationService loc)
        : this(devices, themes, settings, weather, new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UtcNow), loc)
    {
    }

    // S09 2.5 / 4.6: banner host overload; banners render inline and never activate the window.
    public MainWindow(
        DeviceListViewModel devices,
        ThemeLibraryViewModel themes,
        SettingsViewModel settings,
        WeatherViewModel weather,
        BannerViewModel banners,
        LocalizationService loc)
        : this(new ShellModel(devices, themes, settings, weather, banners, loc))
    {
    }

    private MainWindow(ShellModel? model)
    {
        InitializeComponent();
        Closing += (_, e) => { e.Cancel = true; Hide(); }; // S32: X hides to tray; exit is tray/pipe only.
        _rail = ((System.Windows.Controls.Panel)EditMenuBorder.Parent).Children.OfType<Views.RailView>().Single();
        _rail.MenuHost = EditMenuBorder;
        if (model is not null)
        {
            model.ThemeFileExists = id =>
            {
                var path = System.IO.Path.IsPathRooted(id) ? id : ThemesRoot is null ? null : OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(ThemesRoot, id);
                return path is not null && (System.IO.File.Exists(path) || System.IO.Directory.Exists(path));
            };
            model.Themes.EditorListRequested += OpenEditorList;
            model.Themes.NewNameRequested += AskNewThemeName;
            model.ThemePicked = key => CheckThemeFontsByKey(key, true);
            model.Themes.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.Themes.EditMenuOpen) && !model.Themes.EditMenuOpen) _rail.ActiveTrigger?.Focus(); };
        }

        foreach (var page in new[] { 0, 2, 3 })
        {
            InputBindings.Add(new System.Windows.Input.KeyBinding(
                new NavCommand(() => ShowPage(page)),
                System.Windows.Input.Key.D1 + (page == 0 ? 0 : page - 1),
                System.Windows.Input.ModifierKeys.Control));
        }
        MinButton.Content = "";
        CloseButton.Content = "";
        Rail.NavRequested += (_, id) => ShowPage(Array.IndexOf(NavIds, id));
        Rail.DeviceSelected += (_, index) =>
        {
            Shell?.Devices.Select(index);
            ShowPage(1);
        };
        Rail.RenameRequested += (_, index) =>
        {
            Shell?.Devices.Select(index);
            ShowPage(1);
            RenameSelectedDevice();
        };
        Rail.MoreRequested += (_, _) => ShowAbout();
        SetChromeNames(model?.Loc);
        // No application palette (tests, early startup): fall back to Light so the root never paints transparent.
        if (TryFindResource("Brush.Window.Bg") is null)
        {
            OpenTurzx.App.Shell.ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Light, Resources);
        }

        ((KeyTextConverter)Resources["KeyText"]).Loc = model?.Loc;
        DataContext = model;
        ShowPage(0);
        if (model?.Settings.Store is OpenTurzx.App.Shell.SettingsStoreAdapter adapter)
        {
            void OnLanguageChanged(OpenTurzx.App.Shell.SettingsStoreAdapter sender, LocalizationService loc)
            {
                // The window's own dispatcher: it can differ from Application.Current's.
                if (sender == adapter && !Dispatcher.HasShutdownStarted) Dispatcher.Invoke(() => ApplyLanguage(loc));
            }

            OpenTurzx.App.Shell.SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
            Closed += (_, _) => OpenTurzx.App.Shell.SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
        }
        if (model is not null)
        {
            var os = new OpenTurzx.App.Shell.WindowsOsThemeSource();
            Closed += (_, _) => os.Dispose();
            EditorOpener = new Views.EditorWindowOpener(() => this, OpenThemeDocument, NewBlankDocument,
                new OpenTurzx.App.Shell.WindowDialogService(model.Loc!), model.Loc)
            {
                SettingsStore = model.Settings.Store,
                OsThemeSource = os,
                ThemeChanged = () => ThemeChangedHook?.Invoke(),
                AppLog = AppLog,
                SettingsRequested = () => ShowPage(2),
                NetUnitSource = () => model.Settings.NetUnitMode,
                BeforeShow = window =>
                {
                    if (window is Views.EditorWindow editor)
                    {
                        editor.Loaded += (_, _) =>
                        {
                            if (editor.Document is { } document)
                                CheckThemeFonts(editor.ThemeKey ?? "doc:" + document.Model.Name, document.Model, false, editor);
                        };
                    }

                    BeforeEditorShow?.Invoke(window);
                },
            };
            EditorOpener.FirstOpened += _ => { if (IsVisible) { _wasVisibleBeforeEditor = true; Hide(); } };
            EditorOpener.LastClosed += _ => { if (_wasVisibleBeforeEditor && !Dispatcher.HasShutdownStarted) { _wasVisibleBeforeEditor = false; Show(); } };
            // The gallery was built by the model before this line: load it again when the saved unit differs.
            var startUnit = ThemeThumbnails.NetUnitSource();
            ThemeThumbnails.NetUnitSource = () => model.Settings.NetUnitMode;
            if (startUnit != model.Settings.NetUnitMode) model.ReloadThumbnails();
            Closed += (_, _) => ThemeThumbnails.NetUnitSource = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;
            // Detail template is realized during layout; force it so the automation tree is current right after a selection change.
            model.Devices.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(DeviceListViewModel.Detail))
                {
                    // Listener order against the binding is not guaranteed: refresh the binding first.
                    DetailHost.GetBindingExpression(System.Windows.Controls.ContentControl.ContentProperty)?.UpdateTarget();
                    UpdateLayout();
                    WatchBackgroundRequest(model.Devices.Detail);
                }
            };
            WatchBackgroundRequest(model.Devices.Detail);
            BackgroundChosen = ApplyPickedBackground;
            // Subscribed after ShellModel's handler, so the theme items are already rebuilt here.
            model.Themes.PropertyChanged += (_, _) => model.RefreshBackgroundPreview();
        }
    }

    // S15 6.8: the shell owns the editor opener (settings store, OS theme source, theme and settings hooks).
    private bool _wasVisibleBeforeEditor;
    public Views.EditorWindowOpener? EditorOpener { get; private set; }

    // Folder holding the theme library (set by the composition); null = themes cannot be opened by key.
    public string? ThemesRoot { get; set; }

    internal void SetAutoImportHint(OpenTurzx.Core.Library.AutoImportResult r) => (DataContext as ShellModel)?.SetAutoImportHint(r);

    // T347: shows or hides the loading box over the page content.
    internal void SetLoading(bool loading) => (DataContext as ShellModel)?.SetLoading(loading);

    // Invoked when the editor changes the UI theme; the composition reapplies the palette.
    public System.Action? ThemeChangedHook { get; set; }

    public OpenTurzx.Core.Logging.RollingLog? AppLog { get; set; }

    // T893 missing-font window: font folder, download transport and window hooks (tests redirect all of them).
    internal string FontsRoot { get; set; } = Views.MissingFontsWindow.DefaultFontsRoot;

    internal System.Net.Http.HttpMessageHandler? FontHandler { get; set; }

    // T908: cached default handler, lazily created; FontHandler test hook wins and is not cached.
    private OpenTurzx.Core.Shell.NetworkGuardHandler? _defaultFontHandler;

    internal System.Action<Views.MissingFontsWindow>? BeforeShowMissingFonts { get; set; }

    internal System.Action<System.Windows.Window>? BeforeEditorShow { get; set; }

    // S40 sec 1: one prompt per theme id until it is picked again; never two windows for one id.
    private readonly System.Collections.Generic.HashSet<string> _fontsPrompted = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Generic.Dictionary<string, Views.MissingFontsWindow> _fontWindows = new(StringComparer.OrdinalIgnoreCase);

    internal void CheckThemeFontsByKey(string key, bool rearm)
    {
        if (ThemesRoot is not { } root) return;
        OpenTurzx.Core.OpenTheme.OpenThemeDocument theme;
        try
        {
            theme = OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(root, key));
        }
        catch (System.Exception ex) when (ex is OpenTurzx.Core.OpenTheme.OpenThemeLoadException
            or System.IO.IOException or System.UnauthorizedAccessException or System.IO.InvalidDataException)
        {
            AppLog?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "fonts", $"Theme '{key}' not checked for fonts: {ex.Message}");
            return;
        }

        CheckThemeFonts(key, theme, rearm);
    }

    internal void CheckThemeFonts(string id, OpenTurzx.Core.OpenTheme.OpenThemeDocument theme, bool rearm,
        System.Windows.Window? owner = null)
    {
        if (rearm) _fontsPrompted.Remove(id);
        if (_fontsPrompted.Contains(id) || _fontWindows.ContainsKey(id)) return;
        var catalog = new OpenTurzx.App.Imaging.WpfFontCatalog(FontsRoot);
        var families = Views.MissingFontsWindow.ThemeFamilies(theme, catalog);
        var rows = Views.MissingFontsWindow.Detect(families, catalog);
        if (rows.Count == 0 || rows.All(r => r.SubstituteInstalled)) return;

        // Same lookup as the editor opener: the window can open before any editor did.
        if (Shell?.Loc is { } loc)
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = key =>
                loc.Get(key) is var text && text != "[!" + key + "]" ? text : null!;
        var window = new Views.MissingFontsWindow(string.IsNullOrEmpty(theme.Name) ? id : theme.Name, families, catalog,
            FontsRoot, FontHandler ?? (_defaultFontHandler ??= new OpenTurzx.Core.Shell.NetworkGuardHandler(OpenTurzx.Core.Shell.NetworkPolicy.CreateDefaultTransport(), false)));
        Dialogs.ModalOwnerLock.Attach(window, owner ?? this);
        _fontsPrompted.Add(id);
        _fontWindows.Add(id, window);
        window.FontsInstalled += () => Shell?.ReloadThumbnails();
        window.Closed += (_, _) => _fontWindows.Remove(id);
        BeforeShowMissingFonts?.Invoke(window);
        window.Show();
    }

    private OpenTurzx.Editor.EditorDocument OpenThemeDocument(string key) =>
        new(OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(
            OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(ThemesRoot ?? throw new System.InvalidOperationException("ThemesRoot not set"), key)),
            new OpenTurzx.App.Views.SystemEditorClock());

    private static OpenTurzx.Editor.EditorDocument NewBlankDocument() =>
        new(new OpenTurzx.Core.OpenTheme.OpenThemeDocument
        {
            Name = "New theme",
            Canvas = new OpenTurzx.Core.OpenTheme.OpenCanvas { Width = 800, Height = 480 },
        }, new OpenTurzx.App.Views.SystemEditorClock());

    // S14 U7: feeds the Info dashboard from the real telemetry snapshot on the 1 Hz tick.
    internal IAppSettingsStore? DeviceVisibilityStore { get; set; }

    internal void AttachInfo(IInfoTelemetrySource source, IUiTick tick, OpenTurzx.App.ViewModels.SettingsViewModel? settings = null)
    {
        var vm = new InfoViewModel(source, tick, k => Shell?.Loc?.Get(k) ?? k);
        if (DataContext is ShellModel { Settings: { } st })
        {
            bool snInit = st.GetValue("Set.Display.ShortNames") == "true";
            OpenTurzx.App.Shell.ModelFilterBinding.SetLiveShortNames(snInit);
            vm.ShortNames = snInit;
            st.PropertyChanged += (_, _) =>
            {
                bool sn = st.GetValue("Set.Display.ShortNames") == "true";
                OpenTurzx.App.Shell.ModelFilterBinding.SetLiveShortNames(sn);
                vm.ShortNames = sn;
            };
        }

        vm.Refresh();
        Pages.OfType<Views.InfoView>().First().Attach(vm);
        var infoLoc = new Views.InfoLoc();
        var sys = new SysInfoViewModel(source, tick, k => infoLoc[k],
            DeviceVisibilityStore is { } dvs ? new DeviceVisibilityModel(new DeviceVisibilityStore(dvs)) : null);
        if (settings is not null)
        {
            vm.NetUnitMode = sys.NetUnitMode = settings.NetUnitMode;
            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(settings.NetUnitMode)) return;
                vm.NetUnitMode = sys.NetUnitMode = settings.NetUnitMode;
                if (Dispatcher.CheckAccess()) Shell?.ReloadThumbnails();
                else Dispatcher.BeginInvoke(new Action(() => Shell?.ReloadThumbnails()));
            };
        }
        sys.Refresh();
        Pages.OfType<Views.SysInfoView>().First().Attach(sys);
    }

    private System.Windows.Controls.UIElementCollection Pages => ((System.Windows.Controls.Grid)Content).Children.OfType<System.Windows.Controls.Grid>().First().Children;

    // Connects the side bar icon and the footer bar to the update check: the icon starts a check, and a newer
    // version or the answer to a manual check is shown in the bar. The new version text asks for the update.
    internal void AttachUpdate(Shell.UpdateCheckSeam update, Action checkNow, Action openUpdate)
    {
        _openUpdate = openUpdate;
        _rail.UpdateCheckRequested += (_, _) =>
        {
            Shell?.ForgetHiddenUpdate();
            checkNow();
        };
        update.Checked += () => Shell?.SetAvailableVersion(update.AvailableVersion);
        update.ManualAnswered += key => Shell?.ShowCheckAnswer(key);
        Shell?.SetAvailableVersion(update.AvailableVersion);
    }

    private Action? _openUpdate;

    private void OnBannerOpen(object sender, System.Windows.RoutedEventArgs e) => _openUpdate?.Invoke();

    // S14 2.3: banner chip colour by severity (Tok.Ok / Tok.Warn / Tok.Err).
    private void OnBannerLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Label { DataContext: BannerRow row } label)
        {
            var kind = row.Tone;
            label.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Tok." + kind);
            label.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "Tok." + kind + ".Bg");
        }
    }

    // T1609: the bar must not cover the end of the System list or the bottom buttons of the Device page.
    // The Device canvas keeps a free strip under its buttons; its content moves up by what the bar needs beyond it.
    private const double DeviceFreeStrip = 34;

    private void OnFooterSizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
    {
        var bar = e.NewSize.Height;
        Pages.OfType<Views.SysInfoView>().First().Margin = new System.Windows.Thickness(0, 0, 0, bar);
        DetailHost.Margin = new System.Windows.Thickness(0, -System.Math.Max(0, bar - DeviceFreeStrip), 0, 0);
    }

    private void OnEmptyHintImport(object sender, System.Windows.RoutedEventArgs e) => (DataContext as ShellModel)?.Themes.OpenImport();

    private void OnAutoImportHintDismiss(object sender, System.Windows.RoutedEventArgs e) => (DataContext as ShellModel)?.DismissAutoImportHint();

    private void OnBannerDismiss(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { DataContext: BannerRow row })
        {
            Shell?.Dismiss(row.Kind);
        }
    }

    // Rail is located structurally (no x:Name: it would leak into the UIA tree as an unregistered automation id).
    private Views.RailView Rail => ((System.Windows.Controls.Grid)Content).Children.OfType<Views.RailView>().First();

    private static readonly string[] HeaderKeys = { "ui.nav.info", "nav.device.label", "nav.settings.label", "sysinfo.nav" };
    private static readonly string[] HeaderFallbacks = { "Info", "Device", "Settings", "SysInfo" };

    // Rail nav ids by page index; the Device page (1) is reached through the rail device rows, so it has no nav button.
    private static readonly string[] NavIds = { "Nav.Info", "Nav.Device", "Nav.Settings", "Nav.SysInfo" };

    private const int GwlStyle = -16;
    private const int WsMaximizeBox = 0x00010000;
    private const int WmSysCommand = 0x0112;
    private const int ScMaximize = 0xF030;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(System.IntPtr hWnd, int nIndex);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(System.IntPtr hWnd, int nIndex, int value);

    protected override void OnSourceInitialized(System.EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (System.Windows.Interop.HwndSource)System.Windows.PresentationSource.FromVisual(this);
        SetWindowLong(src.Handle, GwlStyle, GetWindowLong(src.Handle, GwlStyle) & ~WsMaximizeBox);
        src.AddHook(NoMaximizeHook);
        src.AddHook(WorkAreaHook);
        _workArea ??= new Win32WorkAreaProvider(this);
        ApplyWinFit();
    }

    private const int WmSettingChange = 0x001A;
    private const int SpiSetWorkArea = 0x002F;

    private System.IntPtr WorkAreaHook(System.IntPtr hwnd, int msg, System.IntPtr wParam, System.IntPtr lParam, ref bool handled)
    {
        if (msg == WmSettingChange && wParam.ToInt64() == SpiSetWorkArea)
        {
            ApplyWinFit();
        }

        return System.IntPtr.Zero;
    }

    private static System.IntPtr NoMaximizeHook(System.IntPtr hwnd, int msg, System.IntPtr wParam, System.IntPtr lParam, ref bool handled)
    {
        if (msg == WmSysCommand && (wParam.ToInt64() & 0xFFF0) == ScMaximize)
        {
            handled = true;
        }

        return System.IntPtr.Zero;
    }

    private void OnWinMinimize(object sender, System.Windows.RoutedEventArgs e) => Hide(); // T312/A-007: minimise hides to tray like Closing.

    private void OnWinClose(object sender, System.Windows.RoutedEventArgs e) => Close();

    // S20: DevDetail "Zarizeni" opens the sub-page in place of the device detail; Zpet/Esc/device loss return.
    private void OnOpenSubPage(object sender, System.Windows.RoutedEventArgs e)
    {
        var vm = Shell?.Devices.CreateSubPage(k => Shell.Loc?.Get(k) ?? k);
        if (vm is null) { return; }
        var sub = SubPage();
        sub.DataContext = vm;
        sub.Visibility = System.Windows.Visibility.Visible;
        ((System.Windows.FrameworkElement)DetailHost.Parent).Visibility = System.Windows.Visibility.Collapsed;
        sub.Dispatcher.BeginInvoke(new Action(() => sub.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First))), System.Windows.Threading.DispatcherPriority.Input);
    }

    // T702: clear-buffer button; a temporary sub-page VM owns the guards, confirm dialog and device call.
    private async void OnClearDeviceCache(object sender, System.Windows.RoutedEventArgs e)
    {
        var vm = Shell?.Devices.CreateSubPage(k => Shell.Loc?.Get(k) ?? k);
        if (vm is null) { return; }
        try { await vm.ClearCacheAsync(); }
        finally { vm.Detach(); }
    }

    private void OnSubPageBack(object? sender, EventArgs e)
    {
        var sub = SubPage();
        sub.Visibility = System.Windows.Visibility.Collapsed;
        sub.DataContext = null;
        ((System.Windows.FrameworkElement)DetailHost.Parent).Visibility = System.Windows.Visibility.Visible;
    }

    private Views.DeviceSubPageView SubPage() =>
        ((System.Windows.Controls.Grid)Content).Children.OfType<System.Windows.Controls.Grid>().First().Children.OfType<Views.DeviceSubPageView>().First();

    internal void ShowSettings() => ShowPage(2);

    private int _lastShownPage = -1;

    // Only the active page stays in the layout/automation tree (0 Info, 1 Device, 2 Settings).
    private void ShowPage(int page)
    {
        if (page < 0)
        {
            return;
        }

        // T952: the newly shown page fades in; not at first start, on the same page or in a hidden window.
        var fadeIn = page != _lastShownPage && _lastShownPage >= 0 && OpenTurzx.App.Motion.UiMotion.Enabled && IsVisible;
        _lastShownPage = page;

        // Pages are located structurally: an x:Name would leak into the UIA tree as an unregistered automation id.
        var pages = ((System.Windows.Controls.Grid)Content).Children.OfType<System.Windows.Controls.Grid>().First().Children;
        var info = pages.OfType<Views.InfoView>().First();
        var dev = pages.OfType<System.Windows.Controls.GroupBox>().First();
        var set = pages.OfType<Views.SettingsView>().First();
        pages.OfType<Views.DeviceSubPageView>().First().Visibility = System.Windows.Visibility.Collapsed; // navigating resets the S20 sub-page
        Shell?.Devices.CloseNotConnectedHelp(); // T244: navigating closes the not-connected help
        System.Windows.UIElement shown = page switch { 0 => info, 1 => dev, 2 => set, _ => pages.OfType<Views.SysInfoView>().First() };
        if (fadeIn)
        {
            shown.Opacity = 0;
        }

        System.Windows.Visibility V(int i) => page == i ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        info.Visibility = V(0);
        // Interim (S14 U6 replaces the Info placeholder): the Device page content stays beneath the Info heading on the home page.
        dev.Visibility = page == 1 ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        ((System.Windows.FrameworkElement)DetailHost.Parent).Visibility = dev.Visibility; // page ScrollViewer is a sibling of the device GroupBox
        set.Visibility = V(2);
        pages.OfType<Views.SysInfoView>().First().Visibility = V(3);
        Rail.ActiveNav = NavIds[page];
        if (page != 1)
        {
            Rail.SetSelectedDevice(-1);
        }
        else if (Shell is { } sh && sh.Devices.Rows.Count > 0)
        {
            // Highlight the model's selected device (rail picks never touch DeviceListBox); row 0 when nothing is selected.
            var rows = sh.Devices.Rows;
            Rail.SetSelectedDevice(Enumerable.Range(0, rows.Count).FirstOrDefault(i => rows[i].Id == sh.Devices.SelectedDeviceId));
        }
        SetHeaderText(page);
        UpdateLayout();
        if (fadeIn)
        {
            OpenTurzx.App.Motion.UiMotion.Animate(shown, OpacityProperty, 1, TimeSpan.FromSeconds(0.15));
        }

        Shell?.RefreshBackgroundPreview();
    }

    private ShellModel? Shell => DataContext as ShellModel;

    private void SetHeaderText(int page)
    {
        var header = ((System.Windows.Controls.Grid)Content).Children.OfType<System.Windows.Controls.Grid>().First().Children.OfType<System.Windows.Controls.Border>().First();
        if (header.Child is System.Windows.Controls.TextBlock title)
        {
            var text = Shell?[HeaderKeys[page]];
            title.Text = text is null || text.StartsWith("[!", StringComparison.Ordinal) ? HeaderFallbacks[page] : text;
        }
    }

    private void SetChromeNames(LocalizationService? loc)
    {
        System.Windows.Automation.AutomationProperties.SetName(MinButton, loc?.Get("win.minimize.btn") is { } mn && !mn.StartsWith("[!", StringComparison.Ordinal) ? mn : "Minimize");
        System.Windows.Automation.AutomationProperties.SetName(CloseButton, loc?.Get("win.close.btn") is { } cl && !cl.StartsWith("[!", StringComparison.Ordinal) ? cl : "Close");
    }

    // T1057: relabel this window in place; no page navigation, so sub-pages and unsaved values stay.
    internal void ApplyLanguage(LocalizationService loc)
    {
        ((KeyTextConverter)Resources["KeyText"]).Loc = loc;
        Shell?.SetLanguage(loc);
        SetChromeNames(loc);
        SetHeaderText(_lastShownPage);
        RefreshTextBindings(this, new HashSet<System.Windows.DependencyObject>());
        Dispatcher.BeginInvoke(Pages.OfType<Views.SettingsView>().First().ApplyLeftLayout, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // InfoLoc and KeyText bindings have no change notification; only these are re-read (never user input bindings).
    private static void RefreshTextBindings(System.Windows.DependencyObject node, HashSet<System.Windows.DependencyObject> seen)
    {
        if (!seen.Add(node)) return;

        var properties = new List<System.Windows.DependencyProperty>();
        var locals = node.GetLocalValueEnumerator();
        while (locals.MoveNext()) properties.Add(locals.Current.Property);
        if (node is System.Windows.Controls.TextBlock) properties.Add(System.Windows.Controls.TextBlock.TextProperty); // template bindings are not local values

        foreach (var property in properties)
        {
            var expression = System.Windows.Data.BindingOperations.GetBindingExpression(node, property);
            if (expression?.ParentBinding is { } binding && (binding.Source is Views.InfoLoc || binding.Converter is KeyTextConverter))
            {
                expression.UpdateTarget();
            }
        }

        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(node).OfType<System.Windows.DependencyObject>())
        {
            RefreshTextBindings(child, seen);
        }

        if (node is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                RefreshTextBindings(System.Windows.Media.VisualTreeHelper.GetChild(node, i), seen);
            }
        }
    }

    // Rename icon in the rail: open themed modal TextPromptDialog (T1007 E8AC icon) and apply DisplayName on OK.
    private void RenameSelectedDevice()
    {
        if (DataContext is not ShellModel m || m.Devices.Detail is not { } detail) return;
        var loc = m.Loc;
        var title = loc?.Get("ui.rail.rename.tip") ?? "Rename";
        var prompt = loc?.Get("dev.detail.name.label") ?? "Display name";
        var dlg = new OpenTurzx.App.Editor.Dialogs.TextPromptDialog(title, prompt, detail.Name) { Owner = this };
        NameDialogShower(dlg);
        if (dlg.Result == true && !string.IsNullOrWhiteSpace(dlg.Value))
        {
            detail.Name = dlg.Value.Trim();
            m.Devices.UpdateSelectedDeviceName(detail.Name);
        }
    }

    private static System.Windows.DependencyObject? FindNamed(System.Windows.DependencyObject root, string id)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (System.Windows.Automation.AutomationProperties.GetAutomationId(child) == id)
            {
                return child;
            }

            if (FindNamed(child, id) is { } hit)
            {
                return hit;
            }
        }

        return null;
    }

    // Footer "More": the About information (version, licences, links) in its own window; no About page in the shell.
    internal Views.AboutWindow? AboutDialog { get; private set; }

    private void ShowAbout()
    {
        if (AboutDialog is { IsLoaded: true } open)
        {
            open.Activate();
            return;
        }

        AboutDialog = new Views.AboutWindow { DataContext = DataContext };
        Dialogs.ModalOwnerLock.Attach(AboutDialog, this);
        AboutDialog.Show();
    }

    private void OnDeviceSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var index = ((System.Windows.Controls.ListBox)sender).SelectedIndex;
        if (index >= 0)
        {
            Shell?.Devices.Select(index);
        }
    }

    private void OnRowSelectClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (sender is System.Windows.FrameworkElement { DataContext: RowItem row } && Shell is { } shell)
        {
            var index = row.Index;
            DeviceListBox.SelectedIndex = index;
            shell.Devices.Select(index);
        }
    }

    private const double PairStackBelowDip = 1000;

    // Narrow Device page: detail column 420 -> as wide as fits (min 300, scrolls vertically); preview shrinks to its min; paired rows stack below ~1000 DIP.
    private void OnDeviceSplitSizeChanged(object sender, System.Windows.SizeChangedEventArgs e)
    {
        double detail = Math.Max(280, Math.Min(420, e.NewSize.Width - 160 - 12));
        DetailCol.Width = new System.Windows.GridLength(detail);
        double previewCol = Math.Max(160, e.NewSize.Width - detail);
        DetailHost.LayoutUpdated -= OnDetailLayoutUpdated;
        DetailHost.LayoutUpdated += OnDetailLayoutUpdated;
        ApplyPairStacking();
    }

    private void OnDetailLayoutUpdated(object? sender, System.EventArgs e) => ApplyPairStacking();

    private void ApplyPairStacking()
    {
        bool stack = ActualWidth < PairStackBelowDip;
        StackPairs(DetailHost, stack);
    }

    private static void StackPairs(System.Windows.DependencyObject root, bool stack)
    {
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is System.Windows.Controls.Grid { Tag: "Pair" } g)
            {
                int k = 0;
                foreach (System.Windows.UIElement c in g.Children)
                {
                    if (k++ == 0) continue;
                    int row = stack ? 1 : 0, col = stack ? 0 : 2, span = stack ? 3 : 1;
                    if (System.Windows.Controls.Grid.GetRow(c) != row) System.Windows.Controls.Grid.SetRow(c, row);
                    if (System.Windows.Controls.Grid.GetColumn(c) != col) System.Windows.Controls.Grid.SetColumn(c, col);
                    System.Windows.Controls.Grid.SetColumnSpan(c, span);
                }
                continue;
            }
            StackPairs(child, stack);
        }
    }

    private void OnBrightnessRelease(object sender, System.EventArgs e) => Shell?.Devices.Detail?.ReleaseBrightness();

    /// <summary>Shows the "stop the theme first" notice; null = modal window, tests inject a capturing service.</summary>
    internal IDialogService? NoticeDialogs { get; set; }

    /// <summary>T663 test seam: non-null replaces the background file dialog; returning null = cancelled.</summary>
    internal Func<string?>? BackgroundPickOverride { get; set; }

    /// <summary>T663 hand-off: full path and isVideo for an accepted background file.</summary>
    internal Action<string, bool>? BackgroundChosen { get; set; }

    /// <summary>T808 test seam: replaces the ImgAdjustDialog (null = show it); returns the baked PNG or null on cancel.</summary>
    internal Func<System.Windows.Media.Imaging.BitmapSource, int, int, byte[]?>? BackgroundAdjustOverride { get; set; }

    /// <summary>T810 test seam: non-null replaces the ffmpeg host of a picked background video.</summary>
    internal OpenTurzx.Core.Video.IVideoToolHost? BackgroundVideoHostOverride { get; set; }

    /// <summary>T810 test seam: replaces the VideoAdjustDialog (null = show it); returns null on cancel.</summary>
    internal Func<System.Windows.Media.Imaging.BitmapSource, int, int, OpenTurzx.Core.Video.VideoTransform?>? BackgroundVideoAdjustOverride { get; set; }

    /// <summary>T810 test seam: replaces ShowDialog of the video progress window (null = show it).</summary>
    internal Func<System.Windows.Window, bool?>? BackgroundProgressShowOverride { get; set; }

    private DeviceDetailViewModel? _backgroundSource;

    // Details are cached per device: unsubscribe first so a revisit never doubles the handler.
    private void WatchBackgroundRequest(DeviceDetailViewModel? detail)
    {
        if (_backgroundSource is not null) _backgroundSource.BackgroundRequested -= OnBackgroundRequested;
        _backgroundSource = detail;
        if (_backgroundSource is not null)
        {
            _backgroundSource.BackgroundRequested += OnBackgroundRequested;
            WireDesktopMode(_backgroundSource);
        }
        Shell?.RefreshBackgroundPreview();
    }

    private void WireDesktopMode(DeviceDetailViewModel detail)
    {
        var loc = Shell?.Loc ?? ShellModel.LoadShipped();
        detail.WarnBeforeEnableRequested ??= () => ShowDesktopDialog(OpenTurzx.App.Dialogs.DialogWindow.CreateDesktopWarn(loc));
        detail.DriverInstallPromptRequested ??= () =>
        {
            if (!ShowDesktopDialogSync(OpenTurzx.App.Dialogs.DialogWindow.CreateDesktopDriverInstall(loc)))
                return Task.FromResult(false);
            var inf = System.IO.Path.Combine(AppContext.BaseDirectory, "Driver", "TURZX_display_driver.inf");
            var res = new OpenTurzx.Core.Transports.DesktopModeDriver().InstallDriver(inf);
            return Task.FromResult(res == OpenTurzx.Core.Transports.DriverInstallResult.Ok);
        };
        detail.Confirm20sRequested ??= () => ShowDesktopDialog(OpenTurzx.App.Dialogs.DialogWindow.CreateDesktop20sConfirm(loc));
        detail.FailedReturnDialogRequested ??= () => ShowDesktopDialog(OpenTurzx.App.Dialogs.DialogWindow.CreateDesktopFailedReturn(loc));
        detail.ExportDesktopLogsRequested ??= () => ExportDesktopLogs();
    }

    private Task<bool> ShowDesktopDialog(OpenTurzx.App.Dialogs.DialogWindow dlg) =>
        Task.FromResult(ShowDesktopDialogSync(dlg));

    private bool ShowDesktopDialogSync(OpenTurzx.App.Dialogs.DialogWindow dlg)
    {
        dlg.Owner = this;
        dlg.ShowDialog();
        return dlg.Result == DialogButton.Ok;
    }

    internal Action? ExportDesktopLogsOverride { get; set; }

    private void ExportDesktopLogs()
    {
        if (ExportDesktopLogsOverride is { } ov) { ov(); return; }
        var logDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTURZX", "logs");
        var zip = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"OpenTURZX-logs-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        ExportDesktopLogsTo(logDir, zip);
    }

    internal void ExportDesktopLogsTo(string logDir, string zip) =>
        OpenTurzx.App.Shell.DiagnosticsZip.CreateZip(logDir, zip, messageKey =>
        {
            var dialogs = NoticeDialogs ?? new OpenTurzx.App.Shell.WindowDialogService(Shell!.Loc!);
            dialogs.ConfirmAsync(new ConfirmRequest(OpenTurzx.App.Dialogs.DialogWindow.NoticeId, "dev.desktopMode.exportLogs", messageKey, DialogButton.Ok));
        });

    // T808/T810 (A-045): picked picture or video -> adjust step -> sink override and preview; the library theme is never written.
    private void ApplyPickedBackground(string path, bool isVideo)
    {
        if (Shell is not { } sh || sh.Devices.Detail is not { } detail) return;

        void Notice(string messageKey)
        {
            var dialogs = NoticeDialogs ?? new OpenTurzx.App.Shell.WindowDialogService(sh.Loc!);
            dialogs.ConfirmAsync(new ConfirmRequest(OpenTurzx.App.Dialogs.DialogWindow.NoticeId, "edt.tb.background", messageKey, DialogButton.Ok));
        }

        System.Windows.Media.Imaging.BitmapSource? source = null;
        if (!isVideo)
        {
            try
            {
                source = ReadPicture(path, OpenTurzx.Core.OpenTheme.OpenThemeZipGuard.MaxEntryBytes);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                // unreadable file: source stays null and the notice below reports it
            }

            if (source is null)
            {
                Notice("dev.sub.err.format");
                return;
            }
        }

        detail.Reload();
        var dir = detail.ActiveThemeId is { } id ? ThemeThumbnails.FolderOf?.Invoke(id) : null;
        if (dir is null || !System.IO.Directory.Exists(dir)) return;
        int width, height;
        try
        {
            var canvas = OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(dir).Canvas;
            (width, height) = (canvas.Width, canvas.Height);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return; // invalid theme: there is no canvas to fit the picture to
        }

        if (source is null) // video
        {
            var video = Views.VideoBackgroundImport.Run(this, path, width, height, BackgroundVideoHostOverride, BackgroundVideoAdjustOverride, BackgroundProgressShowOverride);
            if (video.ErrorKey is not null)
            {
                Notice(video.ErrorKey);
                return;
            }
            if (video.Name is null || !detail.ApplyBackgroundVideo(video.Name, video.Video!, video.Still!)) return;
        }
        else
        {
            byte[]? png;
            if (BackgroundAdjustOverride is not null)
            {
                png = BackgroundAdjustOverride(source, width, height);
            }
            else
            {
                var dialog = new OpenTurzx.App.Editor.Dialogs.ImgAdjustDialog(source, width, height) { Owner = this };
                dialog.ShowDialog();
                png = dialog.Result == true ? dialog.PngBytes : null;
            }

            if (png is null || !detail.ApplyBackground(png)) return;
        }

        sh.BackgroundPicked = true;
        sh.RefreshBackgroundPreview();
    }

    // A picture over the limit is refused before it is read into memory.
    internal static System.Windows.Media.Imaging.BitmapSource? ReadPicture(string path, long maxBytes) =>
        new System.IO.FileInfo(path).Length > maxBytes ? null : DecodeImage(System.IO.File.ReadAllBytes(path));

    internal static System.Windows.Media.Imaging.BitmapSource? DecodeImage(byte[] bytes)
    {
        try
        {
            var bi = new System.Windows.Media.Imaging.BitmapImage();
            using var ms = new System.IO.MemoryStream(bytes);
            bi.BeginInit();
            bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bi.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex) when (ex is NotSupportedException or System.IO.FileFormatException or InvalidOperationException or System.IO.IOException or ArgumentException)
        {
            return null;
        }
    }

    internal static Microsoft.Win32.OpenFileDialog CreateBackgroundDialog(ShellModel sh) =>
        new() { Title = sh.Loc!.Get("dev.bg.pick") };

    private void OnBackgroundRequested(object? sender, EventArgs e)
    {
        if (Shell is not { } sh) return;

        string? path;
        if (BackgroundPickOverride is not null)
        {
            path = BackgroundPickOverride();
        }
        else
        {
            var dialog = CreateBackgroundDialog(sh);
            path = dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        if (string.IsNullOrEmpty(path)) return;

        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        var isVideo = ext is ".mp4" or ".gif";
        string? error = null;
        if (!isVideo && ext is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
        {
            error = "dev.sub.err.format";
        }
        else if (isVideo && !System.Text.RegularExpressions.Regex.IsMatch(System.IO.Path.GetFileName(path), "^[A-Za-z0-9_.-]+$"))
        {
            error = "dev.sub.err.name";
        }

        if (error is not null)
        {
            var dialogs = NoticeDialogs ?? new OpenTurzx.App.Shell.WindowDialogService(sh.Loc!);
            dialogs.ConfirmAsync(new ConfirmRequest(OpenTurzx.App.Dialogs.DialogWindow.NoticeId, "edt.tb.background", error, DialogButton.Ok));
            return;
        }

        BackgroundChosen?.Invoke(path, isVideo);
    }

    private void OnThemeShift(object sender, System.Windows.RoutedEventArgs e)
    {
        if (Shell is { } sh && ((System.Windows.FrameworkElement)sender).Tag is string tag && int.TryParse(tag, out var step))
        {
            sh.ShiftTheme(step);
        }
    }

    private void OnRotationChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var detail = Shell?.Devices.Detail;
        if (detail is not null && ((System.Windows.Controls.ComboBox)sender).SelectedItem is int degrees && degrees != detail.Rotation)
        {
            detail.SetRotation(degrees);
        }
    }
}

// Read-only projection of the view models plus localized texts; no logic beyond key lookup.
internal sealed class ShellModel : System.ComponentModel.INotifyPropertyChanged
{
    private LocalizationService? _loc;
    private static readonly string[] LoadingTipKeys =
    {
        "shell.loading.tip1", "shell.loading.tip2", "shell.loading.tip3", "shell.loading.tip4", "shell.loading.tip5",
    };
    private int _tipIndex;
    private System.Windows.Threading.DispatcherTimer? _tipTimer;

    public ShellModel(
        DeviceListViewModel devices,
        ThemeLibraryViewModel themes,
        SettingsViewModel settings,
        WeatherViewModel weather,
        BannerViewModel banners,
        LocalizationService? loc)
    {
        Banners = banners;
        _loc = loc;
        SyncBanners();
        Banners.PropertyChanged += (_, _) => SyncBanners();
        Devices = devices;
        Themes = themes;
        Settings = settings;
        Weather = weather;
        if (loc is not null) { OpenTurzx.App.Views.InfoLoc.Shared = loc; }
        Sync();
        SyncThemes();
        Themes.SetTargetDevice(Devices.SelectedDeviceId);
        Themes.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ThemeLibraryViewModel.IsLiked))
            {
                // No list rebuild and no full refresh: a re-pushed selection would act as a pick.
                foreach (var item in ThemeItems) item.IsLiked = Themes.IsLiked(item.Index);
                return;
            }

            if (e.PropertyName == nameof(ThemeLibraryViewModel.Names))
            {
                SyncThemes();
            }

            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(null));
        };
        Devices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DeviceListViewModel.Rows))
            {
                Sync();
            }

            if (e.PropertyName is nameof(DeviceListViewModel.Rows) or nameof(DeviceListViewModel.Detail))
            {
                // S19 4.4: each device shows its own list; the build may write the fallback id back, so re-read the detail.
                Themes.SetListDevice(Devices.SelectedDeviceId);
                Themes.SetTargetDevice(Devices.SelectedDeviceId);
                Devices.Detail?.Reload();
            }

            UpdateActive();
            if (e.PropertyName == nameof(DeviceListViewModel.Detail))
            {
                RaiseEditorGates();
            }
        };
    }

    private void RaiseEditorGates()
    {
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanEditCurrent)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanOpenFromList)));
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(CanNewTheme)));
    }

    // Stable collection so the list's automation peers follow row changes (a replaced ItemsSource leaves stale peers).
    public ObservableCollection<RowItem> Rows { get; } = new();

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public BannerViewModel Banners { get; }

    public ObservableCollection<BannerRow> BannerItems { get; } = new();

    public string BannerDismissText => T("banner.dismiss.btn");

    private void SyncBanners()
    {
        BannerItems.Clear();
        // T1609: one message at a time, error over warning over success. The import hint is a warning,
        // so it hides a success message until it is dismissed.
        var top = Banners.Banners.Concat(UpdateMessages())
            .Select(b => new BannerRow(b.Kind, T(b.TextKey).Replace("{version}", b.Detail ?? "", StringComparison.Ordinal)))
            .OrderBy(r => r.Tone switch { "Err" => 0, "Warn" => 1, _ => 2 })
            .FirstOrDefault();
        if (top is not null && (top.Tone != "Ok" || _autoImport is null))
        {
            BannerItems.Add(top);
        }

        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(HasAutoImportHint)));
    }

    // T1610: the update messages live here and not in Banners, which would also raise a tray balloon.
    private string? _newVersion;
    private string? _hiddenVersion;
    private string? _checkAnswer;

    private IEnumerable<BannerItem> UpdateMessages()
    {
        if (_checkAnswer is not null)
        {
            yield return new BannerItem(_checkAnswer == "banner.update.latest" ? "CheckLatest" : "CheckFailed", _checkAnswer, null);
        }

        if (_newVersion is not null && _newVersion != _hiddenVersion)
        {
            yield return new BannerItem("NewVersion", "update.available.link", _newVersion);
        }
    }

    // A newer version replaces the answer of a manual check; null or empty removes the message.
    internal void SetAvailableVersion(string? version)
    {
        _newVersion = string.IsNullOrWhiteSpace(version) ? null : version;
        if (_newVersion is not null) _checkAnswer = null;
        SyncBanners();
    }

    internal void ShowCheckAnswer(string key)
    {
        if (_newVersion is not null) return;
        _checkAnswer = key;
        SyncBanners();
    }

    // A manual check shows a hidden new version again.
    internal void ForgetHiddenUpdate()
    {
        _hiddenVersion = null;
        _checkAnswer = null;
        SyncBanners();
    }

    // Hides the message until the next check.
    internal void Dismiss(string kind)
    {
        if (kind == "NewVersion") _hiddenVersion = _newVersion;
        else if (kind is "CheckLatest" or "CheckFailed") _checkAnswer = null;
        else
        {
            Banners.Dismiss(kind);
            return;
        }

        SyncBanners();
    }

    // T1057: _syncing guards selections re-pushed by the full refresh from acting as picks.
    internal void SetLanguage(LocalizationService loc)
    {
        _loc = loc;
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        _syncing = true;
        try
        {
            SyncBanners();
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(string.Empty));
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        }
        finally
        {
            _syncing = false;
        }
    }

    public ObservableCollection<ThemeItem> ThemeItems { get; } = new();

    // S18 sec 8 editor menu enable rules (read when the menu opens).
    public System.Func<string, bool>? ThemeFileExists { get; set; }

    public bool CanEditCurrent => Devices.ActiveThemeIdForGallery is { Length: > 0 } id && (ThemeFileExists?.Invoke(id) ?? (System.IO.File.Exists(id) || System.IO.Directory.Exists(id)));

    public bool CanOpenFromList => ThemeItems.Count > 0;

    public bool CanNewTheme => true;

    // True while the shared drop-list is open for the editor: the next pick opens that theme in the editor instead of applying it.
    public bool EditorPickMode { get; set; }

    // S18 Motivy combo: the selected device's active theme; choosing one applies it.
    public ThemeItem? ActiveThemeItem
    {
        // While searching, the first hit must not pose as selected (picking it has to raise a change); a rebuild during an editor pick must not count as a pick.
        get => Themes.SearchText.Length == 0 ? ThemeItems.FirstOrDefault(i => i.IsActive) ?? ThemeItems.FirstOrDefault()
            : EditorPickMode ? null : ThemeItems.FirstOrDefault(i => i.IsActive);
        set
        {
            if (value is null || _syncing) return;
            if (EditorPickMode)
            {
                EditorPickMode = false;
                Themes.EditThemeAt(value.Index);
                return;
            }

            // Only a real change is a pick: a re-pushed selection must not prompt for fonts again.
            var picked = value.Index != Themes.SelectedIndex ? Themes.Keys[value.Index] : null;
            Themes.ActiveIndex = value.Index;
            // The applier saved the pick: re-read it, or the shown theme stays stale and a later setting save overwrites it.
            Devices.Detail?.Reload();
            _syncing = true;
            try { UpdateActive(); }
            finally { _syncing = false; }
            RefreshBackgroundPreview();
            if (picked is not null) ThemePicked?.Invoke(picked);
        }
    }

    // Raised after the user applied another theme; carries its key.
    internal System.Action<string>? ThemePicked { get; set; }

    // Preview chevrons: previous/next theme with wrap-around, same path as choosing in the Motivy combo.
    public void ShiftTheme(int step)
    {
        var n = ThemeItems.Count;
        if (n == 0) return;
        var cur = Themes.ActiveIndex >= 0 ? Themes.ActiveIndex : Math.Max(0, ThemeItems.ToList().FindIndex(i => i.IsActive));
        ActiveThemeItem = ThemeItems[(((cur + step) % n) + n) % n];
    }

    public void RefreshActiveTheme() => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ActiveThemeItem)));

    public bool DeleteEnabled => Themes.SelectedIndex >= 0 && Themes.SelectedIndex < Themes.Names.Count;

    // Set while ThemeItems is rebuilt: a combo pushing a transient selection must not apply a theme.
    private bool _syncing;

    internal bool IsSyncing => _syncing;

    private void SyncThemes()
    {
        _syncing = true;
        try
        {
            ThemeItems.Clear();
            var names = Themes.Names;
            var keys = Themes.Keys;
            var liked = Themes.LikedKeys();
            for (var i = 0; i < names.Count; i++)
            {
                var key = keys.Count > i ? keys[i] : names[i];
                var item = new ThemeItem(i, names[i]) { IsLiked = liked.Contains(key) };
                ThemeItems.Add(item);
                ThemeThumbnails.Load(item, key);
            }
            UpdateActive();
        }
        finally { _syncing = false; }
    }

    private void UpdateActive()
    {
        var active = Devices.ActiveThemeIdForGallery;
        var keys = Themes.Keys;
        foreach (var t in ThemeItems)
        {
            var key = keys.Count > t.Index ? keys[t.Index] : t.Name;
            t.IsActive = active is not null && (active == key || active == t.Name);
        }
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(ActiveThemeItem)));
    }

    // T808: set once a background picture was applied; until then the preview is never touched.
    internal bool BackgroundPicked { get; set; }

    // Shows the selected device's held background on its active theme item, the library image everywhere else.
    // Loads the gallery and detail pictures again; the old picture stays until the new one is ready.
    internal void ReloadThumbnails()
    {
        var keys = Themes.Keys;
        foreach (var t in ThemeItems) ThemeThumbnails.Load(t, keys.Count > t.Index ? keys[t.Index] : t.Name);
        RefreshBackgroundPreview();
    }

    internal void RefreshBackgroundPreview()
    {
        if (!BackgroundPicked) return;
        Devices.Detail?.Reload();
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            UpdateActive();
            var png = Devices.Detail?.CurrentBackground();
            var id = Devices.Detail?.ActiveThemeId;
            var keys = Themes.Keys;
            foreach (var t in ThemeItems)
            {
                var key = keys.Count > t.Index ? keys[t.Index] : t.Name;
                t.PreviewOverride = png is not null && id is not null && (id == key || id == t.Name) ? RenderPreview(id, png) : null;
            }
        }
        finally { _syncing = wasSyncing; }
    }

    // Same size as ThemeThumbnails.Load. A new renderer each time: its cache key ignores asset bytes.
    private static System.Windows.Media.ImageSource? RenderPreview(string id, byte[] png)
    {
        var dir = ThemeThumbnails.FolderOf?.Invoke(id);
        if (dir is null || !System.IO.Directory.Exists(dir)) return null;
        try
        {
            var doc = OpenTurzx.App.Shell.SessionLiveDeviceSink.WithBackground(OpenTurzx.Core.OpenTheme.OpenThemeLoader.LoadFolder(dir), png);
            var portrait = doc.Canvas.Height > doc.Canvas.Width;
            var h = portrait ? 2 * ThemeThumbnails.PortraitHeight : (int)Math.Round(400.0 * doc.Canvas.Height / doc.Canvas.Width);
            var w = portrait ? (int)Math.Round(h * (double)doc.Canvas.Width / doc.Canvas.Height) : 400;
            using var text = new OpenTurzx.App.Imaging.WpfTextRasterizer();
            var renderer = new OpenTurzx.App.Imaging.ThemeThumbnailRenderer(
                new OpenTurzx.Core.Render.OpenThemeRenderer(new OpenTurzx.App.Imaging.WicImageDecoder(), text) { DrawVideoStill = true, NetModeSource = ThemeThumbnails.NetUnitSource },
                new OpenTurzx.Editor.TelemetrySampleSource(OpenTurzx.Editor.TelemetrySourceMode.Fake), DateTime.Now);
            return ThemeThumbnails.ToBitmap(renderer.Get(doc, w, h));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return null; // invalid theme keeps the library image
        }
    }

    private void Sync()
    {
        var src = Devices.Rows;
        if (Rows.Count == src.Count)
        {
            for (var i = 0; i < src.Count; i++)
            {
                Rows[i].Update(src[i]);
            }

            return;
        }

        Rows.Clear();
        for (var i = 0; i < src.Count; i++)
        {
            Rows.Add(new RowItem(i, src[i]));
        }
    }

    internal LocalizationService? Loc => _loc;

    public DeviceListViewModel Devices { get; }
    public ThemeLibraryViewModel Themes { get; }
    public SettingsViewModel Settings { get; }
    public WeatherViewModel Weather { get; }

    public string this[string key] => T(key);

    /// <summary>Plural-family lookup (`key.one/few/other`) with the `{count}` placeholder filled.</summary>
    public string Plural(string key, int n) =>
        (_loc?.Get(key, n) ?? "[!" + key + "]").Replace("{count}", n.ToString(System.Globalization.CultureInfo.CurrentCulture));

    private OpenTurzx.Core.Library.AutoImportResult? _autoImport;

    /// <summary>S19 2: one-time first-start hint ("none found" / "N imported"); null until the import ran. Keys themes.autoImport.none / imp.summary.count.*.</summary>
    public string? AutoImportHint => _autoImport is { } r
        ? (r.Imported > 0 ? Plural(OpenTurzx.App.Shell.LibraryMaintenance.HintKey(r), r.Imported) : T(OpenTurzx.App.Shell.LibraryMaintenance.HintKey(r)))
        : null;

    public bool IsLoading { get; private set; }

    public void SetLoading(bool loading)
    {
        IsLoading = loading;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsLoading)));
        if (!loading)
        {
            _tipTimer?.Stop();
            _tipTimer = null;
        }
        else if (_tipTimer is null)
        {
            _tipIndex = 0;
            _tipTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _tipTimer.Tick += (_, _) => AdvanceLoadingTip();
            _tipTimer.Start();
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(LoadingTip)));
        }
    }

    public string LoadingTip => T(LoadingTipKeys[_tipIndex]);

    internal System.Windows.Threading.DispatcherTimer? LoadingTipTimer => _tipTimer;

    internal void AdvanceLoadingTip()
    {
        if (_tipTimer is null) return;
        _tipIndex = (_tipIndex + 1) % LoadingTipKeys.Length;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(LoadingTip)));
    }

    public bool HasAutoImportHint => _autoImport is not null && BannerItems.Count == 0;

    public void SetAutoImportHint(OpenTurzx.Core.Library.AutoImportResult r)
    {
        _autoImport = r;
        SyncBanners();
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AutoImportHint)));
    }

    /// <summary>Dismisses the one-time hint line (no persistence: it is shown once per run).</summary>
    public void DismissAutoImportHint()
    {
        _autoImport = null;
        SyncBanners();
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(AutoImportHint)));
    }

    public string Title => T("app.title");
    public string NavDevice => T("nav.device.label");
    public string NavTheme => T("nav.theme.label");
    public string NavSettings => T("nav.settings.label");
    public string NavAbout => T("nav.about.label");
    public string EmptyText => T("dev.empty.label");
    public string EmptyHint => T("dev.empty.hint");
    public string RefreshText => T("dev.refresh.btn");
    public string ApplyText => T("thm.apply.btn");
    public string ApplyReasonText => Themes.ApplyEnabled ? string.Empty : T(Themes.ApplyDisabledReason);
    public string PreviewStateText => T(Themes.PreviewLiveStateKey);
    public string SearchLabel => T("thm.search.label");
    public string SearchPlaceholder => T("thm.search.placeholder");
    public string ActiveText => T("thm.item.active.chip");
    public string LikeText => T("thm.item.like.btn");
    public string BrokenText => T("thm.item.broken.state");
    public string TargetLabel => T("thm.target.label");
    public string NewText => T("thm.new.btn");
    public string EditText => T("thm.edit.btn");
    public string DuplicateText => T("thm.duplicate.btn");
    public string ExportText => T("thm.export.btn");
    public string ImportText => T("thm.import.btn");

    internal static LocalizationService LoadShipped() =>
        new(new LocalizationOptions { ShippedDir = Path.Combine(AppContext.BaseDirectory, "lang"), Setting = "auto" });

    private string T(string key) => _loc?.Get(key) ?? "[!" + key + "]";
}

// One list row: view-model row plus its position-derived automation ids ("Dev.Row.<n>[.suffix]").
internal sealed class RowItem : System.ComponentModel.INotifyPropertyChanged
{
    private DeviceRowViewModel _row;

    public RowItem(int index, DeviceRowViewModel row)
    {
        Index = index;
        _row = row;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public void Update(DeviceRowViewModel row)
    {
        _row = row;
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(null));
    }

    public int Index { get; }
    public string Name => _row.Name;
    public string StateKey => _row.StateKey;
    public bool ControlsEnabled => _row.ControlsEnabled;
    public string RowId => "Dev.Row." + Index.ToString(CultureInfo.InvariantCulture);
    public string NameId => RowId + ".Name";
    public string StateId => RowId + ".State";
    public string SelectId => RowId + ".Select";
}

// Localizes a resource key bound from a view model; unknown service yields the marked key.
internal sealed class KeyTextConverter : IValueConverter
{
    public LocalizationService? Loc { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value as string ?? string.Empty;
        return Loc?.Get(key) ?? "[!" + key + "]";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

// One theme list entry with position-derived automation ids ("Thm.Item.<n>[.suffix]").
internal sealed class ThemeItem : System.ComponentModel.INotifyPropertyChanged
{
    private System.Windows.Media.ImageSource _thumbnail;
    private bool _isActive;

    public override string ToString() => Name;

    public ThemeItem(int index, string name)
    {
        Index = index;
        Name = name;
        _thumbnail = ThemeThumbnails.PlaceholderImage;
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    public int Index { get; }
    public string Name { get; }
    public string ItemId => "Thm.Item." + Index.ToString(CultureInfo.InvariantCulture);
    public string SelectId => ItemId + ".Select";
    public string LikeId => ItemId + ".Like";
    public string BrokenId => ItemId + ".Broken";
    public string ActiveId => ItemId + ".Active";

    private System.Windows.Media.ImageSource? _previewOverride;

    // T808: the picked background shown instead of the library render; null = library image.
    public System.Windows.Media.ImageSource? PreviewOverride
    {
        get => _previewOverride;
        set
        {
            _previewOverride = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    public System.Windows.Media.ImageSource Thumbnail
    {
        get => _previewOverride ?? _thumbnail;
        set
        {
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }

    private bool _isLiked;

    public bool IsLiked
    {
        get => _isLiked;
        set
        {
            if (_isLiked == value) return;
            _isLiked = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsLiked)));
        }
    }

    private bool _isPortrait;

    public bool IsPortrait
    {
        get => _isPortrait;
        set
        {
            if (_isPortrait == value) return;
            _isPortrait = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsPortrait)));
        }
    }

    // Thumbnail DIP size follows the panel aspect exactly (portrait 70x280 for 480x1920); card width follows the thumbnail.
    public double ThumbWidth { get; private set; } = 70;
    public double ThumbHeight { get; private set; } = 280;
    public double CardWidth => Math.Max(132, ThumbWidth + 8 + 16);

    public void SetPanelSize(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (height > width) { ThumbHeight = 280; ThumbWidth = Math.Round(280.0 * width / height); }
        else { ThumbWidth = 200; ThumbHeight = Math.Round(200.0 * height / width); }
        foreach (var n in new[] { nameof(ThumbWidth), nameof(ThumbHeight), nameof(CardWidth) })
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(n));
    }

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsActive)));
        }
    }

    private System.Collections.Generic.IReadOnlyList<string> _chips = new[] { string.Empty };

    // Empty-text chip while loading: the card keeps its chip slot, collapsed (see ThemeLibraryView DataTrigger).
    public System.Collections.Generic.IReadOnlyList<string> Chips
    {
        get => _chips;
        set { _chips = value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Chips))); }
    }

    // Theme format (tooltip on the resolution chip).
    public string FormatTip { get; } = "OpenTheme";
}

// One banner: kind-derived automation ids ("Banner.<kind>[.Dismiss]") and localized text.
internal sealed record BannerRow(string Kind, string Text)
{
    public string BannerId => "Banner." + Kind;
    public string DismissId => BannerId + ".Dismiss";
    public string OpenId => IsLink ? BannerId + ".Open" : "";
    public bool IsLink => Kind == "NewVersion";
    public string Tone => Kind switch { "Update" or "Updated" or "CheckLatest" => "Ok", "Error" or "Crash" or "UpdateFailed" or "CheckFailed" => "Err", _ => "Warn" };
}

internal sealed class NullBalloonSink : IBalloonSink
{
    public void Show(string kind, string text)
    {
    }
}

internal sealed class NavCommand(System.Action action) : System.Windows.Input.ICommand
{
    public event System.EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => action();
}
