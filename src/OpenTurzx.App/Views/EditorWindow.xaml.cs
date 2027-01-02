// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace OpenTurzx.App.Views;

// S11 E5 editor window: a thin view over OpenTurzx.Editor. Every edit is an editor command on the document;
// this class only builds controls, forwards clicks and re-reads the document (S09 palette, S10 text keys).
public partial class EditorWindow : Window
{
    // Autosave recovery folder; app tests point it at a temp folder.
    internal static string DefaultRecoveryFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenTURZX", "recovery");

    private readonly Dictionary<string, ToggleButton> _layerToggles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToggleButton> _layerLockToggles = new(StringComparer.Ordinal);
    private string? _layersSignature;
    private sealed record LayerGroupHeaderTag(string LayerId);
    private readonly Dictionary<string, TextBlock> _layerKinds = new(StringComparer.Ordinal);

    private readonly DirtyTracker _dirty;
    private readonly ViewTransform _view = new();
    private readonly TimeScrub _scrub = new();
    private readonly TelemetrySampleSource _telemetry = new(TelemetrySourceMode.Fake);
    private readonly WpfTextRasterizer _text = new();
    private readonly PreviewRenderer _renderer;
    private readonly IEditorFileSystem _fs = new DiskEditorFileSystem();
    private readonly AutosaveService _autosave;
    private string? _autosaveWarning;
    private readonly string _recoveryKey;
    private readonly Validator _validator = new();
    private readonly BindingPicker _picker;
    private readonly AssetManager _assets;
    private readonly List<Button> _buttons = new();
    private IReadOnlyList<ValidationItem> _items = Array.Empty<ValidationItem>();
    private IReadOnlyList<RecoveryEntry> _recovery = Array.Empty<RecoveryEntry>();
    private WriteableBitmap? _bitmap;
    private string? _path;
    private bool _refreshing;
    private readonly List<string> _diskNames = new();
    private string? _subValue;
    private string? _selectedBindingCategory;
    private string? _bindingElementId;
    private bool _forceClose; // set by ForceClose (app-exit paths, T45d)
    private bool _closed;
    private Func<DependencyObject, IEditUndo?>? _undoProvider; // _text is disposed; a RefreshAll still queued on the dispatcher must not run (T843)
    private readonly EditorViewModel _vm;
    private MultiFontEdit _multiFont = null!;
    private readonly CanvasInput _canvasInput;
    private (int, int) _canvasSize;

    public EditorWindow(EditorDocument document, string? themeKey)
    {
        Document = document;
        ThemeKey = themeKey;
        _canvasInput = new CanvasInput(document, () => GeometryContext());
        _canvasInput.Changed += () => { RefreshCanvas(); RefreshSelectionOverlay(); RefreshLayers(); RefreshProps(); FillBindingBox(); UpdateStatusStrip(); };
        _canvasInput.CursorChanged += () => StatusStrip?.SetCursor(_canvasInput.CursorText);
        _dirty = new DirtyTracker(document);
        _renderer = new PreviewRenderer(new WicImageDecoder(), _text) { NetModeSource = () => NetUnitSource(), CultureSource = () => UiCulture() ?? System.Globalization.CultureInfo.CurrentCulture, WindNameSource = WindName, MoonPhaseNameSource = key => { var v = T("data.weather.moon." + key); return v.StartsWith("[!", StringComparison.Ordinal) ? string.Empty : v; }, FeelsWordSource = () => { var v = T("weather.feels.short"); return v.StartsWith("[!", StringComparison.Ordinal) ? "Feels" : v; }, FahrenheitSource = IsImperial };
        _telemetry.WindNameSource = WindName;
        _telemetry.LevelWordSource = () => { var v = T("data.weather.level.label"); return v.StartsWith("[!", StringComparison.Ordinal) ? "Level" : v; };
        _telemetry.SampleConditionSource = () => { var v = T("edt.sample.weather.sunny"); return v.StartsWith("[!", StringComparison.Ordinal) ? null : v; };
        _telemetry.FahrenheitSource = IsImperial;
        _assets = new AssetManager(document, new WicImageDecoder());
        _picker = new BindingPicker(k => _telemetry.GetValue(k)?.ToString("0") ?? string.Empty, new HashSet<string>(),
            () => ExtraSensorsSource?.Invoke() ?? Array.Empty<OpenTurzx.Core.Telemetry.Providers.ExtraSensor>(),
            id => ExtraSensorValueLookup?.Invoke(id),
            () => SupportedHardwareKeysSource?.Invoke());
        _recoveryKey = themeKey ?? "new-" + Guid.NewGuid().ToString("N");
        _autosave = new AutosaveService(_fs, new SystemEditorClock(), DefaultRecoveryFolder);
        _vm = new EditorViewModel(document, new ClipboardService(new WpfClipboardStore()), new SaveService(_fs, _autosave), _view, themeKey ?? string.Empty);
        _vm.GeometryContext = GeometryContext;
        _vm.ActionRequested += OnVmAction;
        _vm.FitRequested += OnFitRequested;
        _vm.SaveFailed += msg => { _pendingSaveError = msg; StatusStrip.SetMessage(msg); ReportBox.Text = msg; };
        _vm.MessageRaised += OnVmMessage;
        _vm.Restored += OnThemeRestored;
        _vm.Lookup = T;
        _vm.PropertyChanged += (_, _) => RefreshAll();
        DataContext = _vm;
        ApplyTheme = () => (IsLibraryTheme ? _vm.ThemePath : _libraryId) is { } id ? LibraryReload?.Invoke(id) : null;
        LoadXaml();
        _multiFont = new MultiFontEdit(_vm);
        MultiFont.DataContext = _multiFont;
        MultiFontColour.ValueChanged += OnMultiColourChanged;
        MultiFontColour.SelectionStarted += (_, _) => _vm.NewFontSession();
        HookColourPicker(MultiFontColour, () => _vm.MultiFontColor is null);
        MultiFontColourHost.IsKeyboardFocusWithinChanged += (_, e) => { if (!(bool)e.NewValue) _vm.NewFontSession(); };
        LayersList.AllowDrop = true;
        LayersList.PreviewMouseLeftButtonDown += OnLayerDown;
        LayersList.PreviewMouseMove += OnLayerMove;
        LayersList.DragOver += OnLayerDragOver;
        LayersList.DragLeave += (_, _) => MarkDropTarget(null, false);
        LayersList.Drop += OnLayerDrop;
        _imperialSeen = IsImperial();
        SamplePanelHost.Attach(_telemetry, IsImperial, () => NetUnitSource());
        Activated += (_, _) => FollowNetUnit();
        // T608: wire once at construction so any toggle path (Click or UIA Toggle peer) refreshes the canvas.
        SamplePanelHost.Changed += RefreshCanvas;
        InitToolbar();
        WireStatusBar();
        BuildButtons();
        Loaded += (_, _) => { RefreshAll(); AutoFit(); };
        Viewport.SizeChanged += (_, _) => AutoFit();
        Viewport.PreviewMouseWheel += OnCanvasWheel;
        PreviewKeyDown += OnEditorPreviewKeyDown;
        Closing += OnClosing;
        Closed += (_, _) => { _closed = true; _text.Dispose(); if (ReferenceEquals(LiveEditBehavior.UndoProvider, _undoProvider)) LiveEditBehavior.UndoProvider = null; };
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = AutosaveService.Interval };
        timer.Tick += (_, _) => AutosaveTick();
        timer.Start();
        Closed += (_, _) => timer.Stop();
        Shell.SettingsStoreAdapter.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => Shell.SettingsStoreAdapter.LanguageChanged -= OnLanguageChanged;
        RefreshAll();
    }

    // T43: Studio dead keys (copy/cut/paste/duplicate, rename, order); never while a text field has focus.
    private void OnEditorPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (OpenColourPicker is not null || TextFocused()) return;
        var mods = e.KeyboardDevice.Modifiers;
        var ctrl = mods == System.Windows.Input.ModifierKeys.Control;
        var ctrlShift = mods == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift);
        var name = e.Key switch
        {
            System.Windows.Input.Key.C when ctrl => "Edit.Copy",
            System.Windows.Input.Key.X when ctrl => "Edit.Cut",
            System.Windows.Input.Key.V when ctrl => "Edit.Paste",
            System.Windows.Input.Key.D when ctrl => "Edit.Duplicate",
            System.Windows.Input.Key.F2 when mods == System.Windows.Input.ModifierKeys.None => "Edit.Rename",
            System.Windows.Input.Key.OemCloseBrackets when ctrl => "Edit.BringForward",
            System.Windows.Input.Key.OemCloseBrackets when ctrlShift => "Edit.BringToFront",
            System.Windows.Input.Key.OemOpenBrackets when ctrl => "Edit.SendBackward",
            System.Windows.Input.Key.OemOpenBrackets when ctrlShift => "Edit.SendToBack",
            _ => null
        };
        if (name is null || !_vm.MenuCommands.TryGetValue(name, out var cmd) || cmd is null || !cmd.CanExecute(null)) return;
        var depth = _vm.Document.History.UndoDepth;
        cmd.Execute(null);
        // Order commands on an already extreme element are no-ops (no undo step): leave the key unhandled.
        e.Handled = !name.StartsWith("Edit.Bring", StringComparison.Ordinal) && !name.StartsWith("Edit.Send", StringComparison.Ordinal)
            || _vm.Document.History.UndoDepth != depth;
    }

    private static bool TextFocused() =>
        System.Windows.Input.Keyboard.FocusedElement is TextBox or ComboBox or PasswordBox;

    public EditorDocument? Document { get; }

    // S15 P6: pointer/keyboard seam for canvas gestures (tests drive it directly; WPF handlers translate into it).
    internal CanvasInput CanvasInput => _canvasInput;

    public string? ThemeKey { get; }

    public (int Width, int Height) CanvasPixelSize => _canvasSize;

    public LocalizationService? Loc
    {
        get => _locPack;
        set { _locPack = value; DataNames.Pack = value; SamplePanelHost?.RefreshNames(); RefreshLayerToggleText(); if (Document is not null) { RefreshLayersForLanguage(); FillBindingBox(); FillSubBox(); } }
    }

    private LocalizationService? _locPack;

    // T579: physical disk names in disk-number order (entry 0 = disk 1); unset = number-only sub list.
    public Func<IReadOnlyList<string>>? DiskNamesSource
    {
        set { _diskNames.Clear(); if (value is not null) _diskNames.AddRange(value()); FillSubBox(); }
    }

    // T973: plain auto-property; the picker's ctor argument reads it lazily per Rows() call (opener sets it after the ctor).
    public Func<IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.ExtraSensor>>? ExtraSensorsSource { get; set; }
    public Func<string, string?>? ExtraSensorValueLookup { get; set; }
    public Func<IReadOnlySet<string>?>? SupportedHardwareKeysSource { get; set; }

    // T366: app UI language as render culture (same mapping as Shell UiLanguage.Culture); null = CurrentCulture.
    internal System.Globalization.CultureInfo? UiCulture()
    {
        if (Loc is null) return null;
        var tag = Loc.ResolvedTag;
        var name = tag switch { "zh-Hans" => "zh-CN", "zh-Hant" => "zh-TW", _ => tag };
        try { return System.Globalization.CultureInfo.GetCultureInfo(name); }
        catch (System.Globalization.CultureNotFoundException) { return System.Globalization.CultureInfo.GetCultureInfo("en-US"); }
    }

    // T606: wind direction in the UI language; raw compass code when no Loc.
    private string WindName(string code) => Loc?.WindName(code) ?? code;

    // S15 6.8: status-bar seams. SettingsStore receives "language"/"ui.theme" (same keys the Settings page writes).
    public IAppSettingsStore? SettingsStore { get; set; }

    public Shell.IOsThemeSource? OsThemeSource { get; set; }

    // App file log (null = preview errors are dropped).
    public OpenTurzx.Core.Logging.RollingLog? AppLog { get; set; }
    // S29: net unit source supplied by the opener (settings); default Bytes.
    public Func<OpenTurzx.Core.Telemetry.NetUnitMode> NetUnitSource { get; set; } = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;

    // Production hook: reapply the app palette after ui.theme changed (ThemeController.Reapply).
    public Action? ThemeChanged { get; set; }

    // Raised by the status-bar Settings button; the app shows the S09 Settings page (no new window).
    public event Action? SettingsRequested;

    private void OnSampleDataToggleClick(object sender, RoutedEventArgs e) => _vm.MenuCommands["Data.SampleToggle"]?.Execute(null);

    // S15 P8: the sample-panel button opens the floating sample panel; units come from global display.units.
    private void OnSamplePanelToggleClick(object sender, RoutedEventArgs e)
    {
        SamplePanelHost.Attach(_telemetry, () => string.Equals(SettingsStore?.Read("display.units"), "imperial", StringComparison.OrdinalIgnoreCase), () => NetUnitSource());
        SamplePanelHost.Toggle();
        ((ToggleButton)sender).IsChecked = SamplePanelHost.Visibility == Visibility.Visible;
    }

    private bool _statusWired;

    private void WireStatusBar()
    {
        if (_statusWired || StatusStrip is null) return;
        _statusWired = true;
        StatusStrip.LangOpening += FillStatusLanguages;
        StatusStrip.ThemeOpening += () => StatusStrip.SetThemeRows(
            T("set.general.theme.dark"), T("set.general.theme.light"), T("set.general.theme.system"),
            SettingsStore is not null && OsThemeSource?.HighContrast != true);
        StatusStrip.SettingsClicked += () => SettingsRequested?.Invoke();
        StatusStrip.LanguagePicked += OnLanguagePicked;
        StatusStrip.ThemePicked += OnThemePicked;
    }

    // T1064: same rows as the Settings language list (shared builder and native names).
    private void FillStatusLanguages()
    {
        var uiTag = Loc?.ResolvedTag;
        StatusStrip.SetLanguages((Loc?.LoadedTags ?? Array.Empty<string>()).Select(tag =>
        {
            var native = Array.Find(SettingsView.UiLanguages, n => n.Tag == tag).Name ?? tag;
            var key = "lang.name." + tag;
            var translated = Loc?.Get(key) is { } t && t != "[!" + key + "]" ? t : null;
            var text = SettingsView.LanguageRowText(uiTag, tag, native, translated);
            var template = text == native ? null : SettingsView.LanguageRowTemplate(translated!, SettingsView.LanguageBracketItalic(uiTag!));
            return (tag, native, text, template);
        }));
    }

    private void OnLanguagePicked(string tag)
    {
        SettingsStore?.Write("language", tag);
        ApplyLanguage(new LocalizationService(new LocalizationOptions
        {
            ShippedDir = System.IO.Path.Combine(AppContext.BaseDirectory, "lang"),
            Setting = tag,
        }));
    }

    // T1069: a language written elsewhere (SettingsStore is assigned after the ctor, so the sender is checked here).
    private void OnLanguageChanged(Shell.SettingsStoreAdapter sender, LocalizationService loc)
    {
        if (sender == SettingsStore && !Dispatcher.HasShutdownStarted) Dispatcher.Invoke(() => ApplyLanguage(loc));
    }

    // Relabels in place; the document (and its unsaved changes) is not reloaded.
    private void ApplyLanguage(LocalizationService loc)
    {
        Loc = loc;
        // Same null-on-missing contract as EditorWindowOpener.Show (en.json fallback).
        OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = key => loc.Get(key) is var text && text != "[!" + key + "]" ? text : null!;
        ReapplyXamlText();
        ApplyText(); // also rebuilds the property rows: their pickers resolve {l:T} when created
        TbRemeasure(); // T772: new labels change the toolbar widths
        if (StatusStrip is { IsLanguageMenuOpen: true }) FillStatusLanguages();
    }

    // T760: {l:T} resolves only once, at XAML load. These are the properties it set, with the key behind each.
    private readonly List<(DependencyObject Node, DependencyProperty Property, string Key, string Value)> _xamlTexts = new();

    // Every lookup during the load returns its own string instance, which identifies the property (and key) it ended up in.
    private void LoadXaml()
    {
        var previous = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        var keys = new Dictionary<string, string>(ReferenceEqualityComparer.Instance);
        string Tracked(string key)
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previous;
            var copy = new string(OpenTurzx.App.Editor.Infrastructure.DialogHelper.T(key).AsSpan());
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = Tracked;
            keys[copy] = key;
            return copy;
        }
        OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = Tracked;
        try { InitializeComponent(); }
        finally { OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previous; }
        RecordXamlText(this, keys);
    }

    private void RecordXamlText(DependencyObject node, Dictionary<string, string> keys)
    {
        var values = node.GetLocalValueEnumerator();
        while (values.MoveNext())
            if (values.Current.Value is string value && keys.TryGetValue(value, out var key))
                _xamlTexts.Add((node, values.Current.Property, key, value));
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) RecordXamlText(child, keys);
    }

    private void ReapplyXamlText()
    {
        for (var i = 0; i < _xamlTexts.Count; i++)
        {
            var (node, property, key, value) = _xamlTexts[i];
            if (!ReferenceEquals(node.GetValue(property), value)) continue; // code has replaced the text since
            var text = OpenTurzx.App.Editor.Infrastructure.DialogHelper.T(key);
            node.SetValue(property, text);
            _xamlTexts[i] = (node, property, key, text);
        }
    }

    private void OnThemePicked(string mode)
    {
        if (SettingsStore is null || OsThemeSource?.HighContrast == true) return;
        SettingsStore.Write("ui.theme", mode);
        ThemeChanged?.Invoke();
    }

    public IDialogService? Dialogs { get; set; }

    public Action<string, int, int, string, string>? NewRequested { get; set; }

    // Test seam: replaces the modal New dialog.
    internal Func<NewThemeDialog?>? NewDialogFactory { get; set; }
    // Target display of the edited device; File.New offers its resolution (null = unknown device, dialog statics unchanged).
    public (string Name, int Width, int Height)? TargetDisplay { get; set; }
    internal Func<int>? SaveChoiceOverride { get; set; }
    // T404: tests capture the save-check notice instead of showing it modally.
    internal Action<OpenTurzx.App.Dialogs.DialogWindow>? ShowNoticeOverride { get; set; }

    // T403: File.Apply = save, then reload the running theme. The statics are wired by the composed main window.
    internal Func<string?>? ApplyTheme { get; set; } // null = ok, else error text
    internal static Func<string, OpenThemeDocument, string?>? LibrarySave { get; set; } // null = ok, else error text
    internal static Func<string, string?>? LibraryReload { get; set; } // null = ok, else error text
    internal static Func<string, (string? Id, string? Error)>? LibraryAdd { get; set; } // arg = saved file path
    internal static Func<string, string>? LibraryFreeName { get; set; } // T723: name -> name not yet in the library
    internal static Action<OpenThemeDocument>? PreviewRefresh { get; set; } // T722: new preview before a save
    // T801: restore copy of a library theme, by id.
    internal static Func<string, string?>? LibraryKeepRestoreCopy; // null = ok, else error text
    internal static Func<string, bool>? LibraryHasRestoreCopy;
    internal static Func<string, (OpenThemeDocument? Model, string? Error)>? LibraryRestore; // (null, null) = no usable copy
    private bool _addToLibrary; // T719: this window saved a never-saved theme, so its saves also go to the library
    private string? _libraryId;

    // A bare folder id is a library theme (<ThemesRoot>/<id>/theme.json); anything else is a file path.
    private bool IsLibraryTheme => _vm.ThemePath.Length > 0 && _vm.ThemePath == Path.GetFileName(_vm.ThemePath) && LibrarySave != null;

    public Action<EditorDocument, string?>? DocumentRequested { get; set; }

    // T46: opens the document in a window that takes over this one's geometry; this window then closes (CloseReplaced).
    public Action<EditorDocument, string>? ReplaceRequested { get; set; }

    // Opens a library theme by id (set by the opener).
    internal Action<string>? LibraryThemeRequested { get; set; }

    // Test seam: replaces the OpenFileDialog (null = picker cancelled).
    internal Func<string?>? OpenPathOverride { get; set; }

    // Test seam: replaces the SaveFileDialog (null = cancelled).
    internal Func<string?>? SavePathOverride { get; set; }

    // Test seam: replaces the export SaveFileDialog (null = cancelled).
    internal Func<string?>? ExportPathOverride { get; set; }
    internal Func<string, bool>? ExportLossConfirmOverride { get; set; }

    private const string NoBinding = "none";

    internal IReadOnlyList<string> DiskNamesForTests { get => _diskNames; }

    private EditorDocument Doc => Document!;

    private string T(string key) => Loc?.Get(key) ?? "[!" + key + "]";

    // T1091: null when there is no pack or no such key, so callers keep their English text.
    private string? Translated(string key) => Loc?.Get(key) is { } t && t != "[!" + key + "]" ? t : null;

    private string SeverityText(ValidationSeverity severity) =>
        Translated("edt.vmsg.severity." + (severity == ValidationSeverity.Error ? "error" : "warning")) ?? severity.ToString();

    // T1085: translated property names and element kinds; AutomationIds and model paths stay raw.
    private string PropText(string id) => T("edt.prop." + id);

    private string KindText(string kind) => T("edt.kind." + kind);

    // Applies all S10 strings and accessible names. Called by the opener after Loc is set.
    internal void ApplyText()
    {
        Title = T("edt.title") + " - " + (ThemeKey ?? (Document?.Model.Name is { Length: > 0 } name ? name : T("edt.untitled")));
        AutomationProperties.SetName(this, Title);
        Label(LayersLabel, "edt.layers.label", LayersList);
        if (AddLayerButton is not null)
        {
            AddLayerButton.Content = T("edt.layer.add");
            AutomationProperties.SetName(AddLayerButton, T("edt.layer.add"));
        }
        Label(PropsLabel, "edt.props.label", PropsHost);
        AlignRefLabel.Text = T("edt.multi.alignref");
        AutomationProperties.SetName(AlignRefBox, AlignRefLabel.Text);
        AlignRefSel.Content = T("edt.multi.alignref.sel");
        AlignRefKey.Content = T("edt.multi.alignref.key");
        AlignRefCanvas.Content = T("edt.multi.alignref.canvas");
        MultiGrpAlign.Text = T("edt.multi.grp.align");
        MultiGrpDist.Text = T("edt.multi.grp.dist");
        MultiGrpSame.Text = T("edt.multi.grp.same");
        MultiFontLabel.Text = T("edt.multi.grp.font");
        MultiColourLabel.Text = T("edt.multi.grp.colour");
        AutomationProperties.SetName(MultiFont, MultiFontLabel.Text);
        AutomationProperties.SetName(MultiFontColourHost, MultiColourLabel.Text);
        Label(BindingLabel, "edt.binding.pick.label", BindingBox);
        Label(AssetsLabel, "edt.assets.label", AssetsList);
        Label(ValidationLabel, "edt.validation.label", ValidationList);
        Label(ReportLabel, "edt.report.label", ReportBox);
        Label(ZoomLabel, "edt.zoom.label", ZoomSlider);
        Label(ScrubLabel, "edt.scrub.label", ScrubSlider);
        AutomationProperties.SetName(CanvasImage, T("edt.canvas.label"));
        RecoverButton.Content = T("edt.recover.label");
        AutomationProperties.SetName(RecoverButton, T("edt.recover.label"));
        RestoreButton.Content = T("edt.restore.label");
        AutomationProperties.SetName(RestoreButton, T("edt.restore.label"));
        foreach (var b in _buttons)
        {
            var text = T((string)b.Tag);
            b.Content = text;
            AutomationProperties.SetName(b, text);
        }
        UpdateState();
        RefreshAll(); // T1085: layer kinds, canvas placeholders and property names (rows built by the ctor predate Loc)
        Dispatcher.BeginInvoke(new Action(TbRemeasure), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void Label(TextBlock block, string key, DependencyObject target)
    {
        block.Text = T(key);
        AutomationProperties.SetName(target, block.Text);
    }

    private Button Make(Panel host, string id, string key, RoutedEventHandler click)
    {
        var b = new Button { Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6), Tag = key };
        // user decision 2026-12-27: same look as the other fields (T1109). InspectorButton is not focusable by itself.
        b.Style = (Style)FindResource("InspectorButton");
        b.Focusable = true;
        // Accent focus ring of the CheckBox style: the default black dashes do not show on the dark surface.
        b.FocusVisualStyle = (Style)((Style)FindResource(typeof(CheckBox))).Setters.OfType<Setter>().First(s => s.Property == FocusVisualStyleProperty).Value;
        AutomationProperties.SetAutomationId(b, id);
        b.Click += click;
        host.Children.Add(b);
        _buttons.Add(b);
        return b;
    }

    private void BuildButtons()
    {
        Make(AssetButtons, "Edt.Assets.Import", "edt.assets.import.btn", (_, _) => AddAsset());
        Make(AssetButtons, "Edt.Assets.RemoveUnused", "edt.assets.removeunused.btn", (_, _) => { _assets.RemoveUnused(); RefreshAll(); });
    }

    // View-only glue: popup items close their popup; toolbar commands re-read the document after they ran.
    private void OnPopupClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button b) return;
        DependencyObject? d = b;
        while (d is not null && d is not System.Windows.Controls.Primitives.Popup)
        {
            d = LogicalTreeHelper.GetParent(d) ?? VisualTreeHelper.GetParent(d);
        }
        if (d is System.Windows.Controls.Primitives.Popup popup) popup.IsOpen = false;
        Dispatcher.BeginInvoke(new Action(RefreshAll), System.Windows.Threading.DispatcherPriority.Background);
    }

    private void OnToolbarClick(object sender, RoutedEventArgs e) =>
        Dispatcher.BeginInvoke(new Action(RefreshAll), System.Windows.Threading.DispatcherPriority.Background);

    private void SyncZoom()
    {
        var pct = (int)Math.Round(_view.Zoom * 100);
        ToolbarZoomText.Text = pct + "%";
        if ((int)ZoomSlider.Value != pct) ZoomSlider.Value = Math.Clamp(pct, ZoomSlider.Minimum, ZoomSlider.Maximum);
    }

    private bool _autoFit = true;
    private bool _fitting;

    // Fit percent for a given area; T758: area = CanvasScroll (canvas only, no scrub strip).
    private int FitPercent(double w, double h)
    {
        if (_bitmap is null || w < 1 || h < 1) return 0;
        var pct = (int)Math.Floor(Math.Min((w - 4) / _bitmap.PixelWidth, (h - 4) / _bitmap.PixelHeight) * 100);
        return (int)Math.Clamp(pct, ZoomSlider.Minimum, ZoomSlider.Maximum);
    }

    // Keep the canvas fitted to the viewport until the user picks a zoom explicitly.
    private void AutoFit()
    {
        UpdateScrollBars();
        if (!_autoFit || _bitmap is null || CanvasScroll.ActualWidth < 1 || CanvasScroll.ActualHeight < 1) return;
        var pct = FitPercent(CanvasScroll.ActualWidth, CanvasScroll.ActualHeight);
        if ((int)ZoomSlider.Value == pct) return;
        _fitting = true;
        try { ZoomSlider.Value = pct; } finally { _fitting = false; }
    }

    // T207 (S41 sec 8.02): scrollbars only while zoom is above fit-to-window.
    private void UpdateScrollBars()
    {
        var zoomed = _bitmap is not null && CanvasScroll.ActualWidth >= 1 && ZoomSlider.Value > FitPercent(CanvasScroll.ActualWidth, CanvasScroll.ActualHeight);
        var vis = zoomed ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        CanvasScroll.HorizontalScrollBarVisibility = vis;
        CanvasScroll.VerticalScrollBarVisibility = vis;
    }

    private void OnFitRequested()
    {
        _vm.FitTo((int)CanvasScroll.ActualWidth, (int)CanvasScroll.ActualHeight); // keep VM state in sync
        var pct = FitPercent(CanvasScroll.ActualWidth, CanvasScroll.ActualHeight);
        if ((int)ZoomSlider.Value == pct) { SyncZoom(); return; }
        _fitting = true;
        try { ZoomSlider.Value = pct; } finally { _fitting = false; }
    }

    // ActionRequested -> the copied Studio dialogs. Dialog results go back through EditorViewModel / editor commands.
    private string? _pendingSaveError;
    private string? _restoreCopyWarning; // shown by MarkSavedClean after the "saved" message

    private void MarkSavedClean()
    {
        _pendingSaveError = null;
        StatusStrip.SetMessage("");
        _dirty.MarkSaved();
        OnVmMessage("edt.msg.saved", ("file", System.IO.Path.GetFileName(_vm.ThemePath)));
        if (_restoreCopyWarning is { } warning) StatusStrip.SetMessage(warning);
    }

    private bool SaveTheme()
    {
        _restoreCopyWarning = null; // belongs to one save
        PreviewRefresh?.Invoke(Doc.Model);
        if (_vm.ThemePath.Length == 0 && _vm.ValidateSave() == null) // never saved: ask for the file first
        {
            if (PickSavePath() is not { } chosen) return false;
            _path = chosen;
            _addToLibrary = true;
            if (!_vm.SaveAs(chosen)) return false;
            _autosave.Discard(_recoveryKey);
            return SyncLibrary();
        }
        if (!IsLibraryTheme || _vm.ValidateSave() != null) return _vm.Save() && SyncLibrary(); // Save says why an invalid theme is refused
        if (LibrarySave!(_vm.ThemePath, Doc.Model) is { } error)
        {
            _pendingSaveError = error;
            StatusStrip.SetMessage(error);
            ReportBox.Text = error;
            return false;
        }
        Doc.History.MarkSaved();
        _autosave.Discard(_recoveryKey);
        KeepLibraryRestoreCopy(_vm.ThemePath);
        return true;
    }

    // T801: runs after a successful library write; a failed copy is a warning, the save stands.
    private void KeepLibraryRestoreCopy(string id)
    {
        if (LibraryKeepRestoreCopy?.Invoke(id) is { } error) OnVmMessage("edt.msg.restorecopyfail", ("error", error));
    }

    // T719: adds the saved file to the library once, later saves update that entry.
    private bool SyncLibrary()
    {
        if (!_addToLibrary) return true;
        string? error;
        if (_libraryId is null)
        {
            if (LibraryAdd is not { } add) return true;
            (_libraryId, error) = add(_vm.ThemePath);
        }
        else error = LibrarySave?.Invoke(_libraryId, Doc.Model);
        if (error is null)
        {
            if (_libraryId is { } id) KeepLibraryRestoreCopy(id);
            return true;
        }
        _pendingSaveError = error;
        StatusStrip.SetMessage(error);
        ReportBox.Text = error;
        return false;
    }

    private void OnVmMessage(string key, params (string Name, object Value)[] args)
    {
        var text = T(key);
        foreach (var (name, value) in args) text = text.Replace("{" + name + "}", Convert.ToString(value, System.Globalization.CultureInfo.CurrentCulture));
        // T404: save-check errors are modal like the original; everything else goes to the status strip.
        if (key == "edt.msg.restorecopyfail") _restoreCopyWarning = text;
        if (key.StartsWith("edt.msg.save.", StringComparison.Ordinal)) ShowSaveNotice(text);
        else StatusStrip.SetMessage(text);
    }

    private void ShowSaveNotice(string message)
    {
        var dlg = OpenTurzx.App.Dialogs.DialogWindow.CreateNotice(T("edt.title"), message, Loc!, OpenTurzx.App.Shell.ThemeMode.Light);
        if (ShowNoticeOverride is { } show) { show(dlg); return; }
        dlg.Owner = this;
        dlg.ShowDialog();
    }

    // The opener hands a replacement window the text its predecessor formatted (opened / new theme).
    internal void ShowMessage(string text) => StatusStrip.SetMessage(text);

    private void OnVmAction(string key)
    {
        // T1598: no file action while a colour is still only a preview; closing cancels the popup itself.
        if (OpenColourPicker is not null && key.StartsWith("File.", StringComparison.Ordinal)) return;
        switch (key)
        {
            case "Add.Animation.Exists":
                _pendingSaveError = null;
                StatusStrip.SetMessage(T("edt.msg.animexists"));
                break;
            case "File.New":
                if (TargetDisplay is { } disp) { NewThemeDialog.DeviceName = disp.Name; NewThemeDialog.DeviceW = disp.Width; NewThemeDialog.DeviceH = disp.Height; }
                var nd = NewDialogFactory?.Invoke() ?? new NewThemeDialog { Owner = this };
                nd.ShowDialog();
                if (nd.Result == true && ConfirmUnsaved())
                {
                    NewRequested?.Invoke(nd.ThemeName, nd.ThemeWidth, nd.ThemeHeight, $"#FF{nd.BackColor.R:X2}{nd.BackColor.G:X2}{nd.BackColor.B:X2}",
                        T("edt.msg.newtheme").Replace("{w}", nd.ThemeWidth.ToString(System.Globalization.CultureInfo.CurrentCulture)).Replace("{h}", nd.ThemeHeight.ToString(System.Globalization.CultureInfo.CurrentCulture)));
                    CloseReplaced();
                }
                break;
            case "File.Open": ImportTur(); break;
            case "File.Save":
                int choice;
                if (SaveChoiceOverride is { } ov) choice = ov();
                else { var sd = new SaveChoiceDialog { Owner = this }; sd.ShowDialog(); choice = sd.Choice; }
                if (choice == 0) break;
                if (SaveTheme()) MarkSavedClean();
                else break;
                if (choice == 2) _vm.MenuCommands["File.Apply"]!.Execute(null);
                RefreshAll();
                break;
            case "File.SaveAs": Save(true); break;
            case "File.Export": ExportTur(); break;
            case "File.Apply":
                if (SaveTheme())
                {
                    MarkSavedClean();
                    if (ApplyTheme?.Invoke() is { } applyError)
                    {
                        _pendingSaveError = applyError;
                        StatusStrip.SetMessage(applyError);
                        ReportBox.Text = applyError;
                    }
                    RefreshAll();
                }
                break;
            case "Edit.Rename":
                if (Doc.Selection.Ids.FirstOrDefault() is { } id)
                {
                    var td = new TextPromptDialog(T("edt.tb.edit.rename"), T("edt.tb.edit.rename"), Doc.Find(id)?.Title ?? id) { Owner = this };
                    td.ShowDialog(); if (td.Result == true) _vm.Rename(id, td.Value);
                }
                break;
            case "Data.Preview":
                if (_preview is { IsLoaded: true }) { _preview.Activate(); break; }
                _preview = new PreviewWindow(Doc, _telemetry, PreviewLocalNow, T("edt.tb.data.preview"), AppLog) { Owner = this, NetUnitSource = NetUnitSource, CultureSource = UiCulture, WindNameSource = WindName };
                _preview.Closed += (_, _) => _preview = null;
                _preview.Show();
                break;
            case "Background.Colour":
                var bd = new BgColorDialog { Owner = this };
                bd.ShowDialog();
                if (bd.Result == true)
                {
                    if (bd.Value.A == 0) _vm.SetBackgroundTransparent();
                    else _vm.SetBackgroundColour($"#{bd.Value.A:X2}{bd.Value.R:X2}{bd.Value.G:X2}{bd.Value.B:X2}");
                }
                break;
            case "Background.Image":
            case "Background.Video":
                string? picked;
                if (key == "Background.Image" && PickImageOverride is not null) picked = PickImageOverride();
                else if (key == "Background.Video" && PickBackgroundVideoOverride is not null) picked = PickBackgroundVideoOverride();
                else
                {
                    var fd = new Microsoft.Win32.OpenFileDialog();
                    picked = fd.ShowDialog(this) == true ? fd.FileName : null;
                }
                if (picked is null) break;
                if (key == "Background.Video")
                {
                    if (RunVideoAdjust(picked) is not { } turn) break;
                    if (ImportVideoWithProgress(picked, turn, extractStill: true) is var (vname, vbytes, vstill, vstillBytes))
                    {
                        _vm.SetBackgroundVideo(vname, vbytes, vstill, vstillBytes);
                        if (Doc.Elements.Count > 0 && Doc.Layers.Count > 0) { Doc.Elements[0].LayerId = EditorDocument.BackgroundLayerId; Doc.SyncElementOrderToLayers(); }
                        _adjustSources[vname] = picked;
                    }
                    break;
                }
                var name = Path.GetFileName(picked);
                byte[] bytes;
                try { bytes = File.ReadAllBytes(picked); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    OnVmMessage("edt.msg.imgfail", new (string, object)[] { ("file", name), ("error", ex.Message) });
                    break;
                }
                AdjustBackgroundImage(name, bytes, picked);
                break;
            case "Background.Adjust":
                if (Doc.Model.Elements.Count > 0 && Doc.Model.Elements[0] is OpenVideoElement) ReadjustBackgroundVideo();
                else ReadjustBackground();
                break;
            case "Add.Image":
                AddPickedImage();
                break;
            case "Add.Animation":
                AddPickedVideo();
                break;
        }
    }

    /// <summary>Test seam: replaces the modal image pick (null = show the file dialog).</summary>
    internal Func<string?>? PickImageOverride { get; set; }

    /// <summary>Test seam: replaces the ImgAdjustDialog (null = show it); returns the baked PNG or null on cancel.</summary>
    internal Func<BitmapSource, int, int, byte[]?>? AdjustOverride { get; set; }

    // Asset name -> original picked file, so Adjust can re-fit from the original (file name must still match).
    private readonly Dictionary<string, string> _adjustSources = new(StringComparer.Ordinal);

    private static BitmapSource? DecodeImage(byte[] bytes)
    {
        try
        {
            var bi = new BitmapImage();
            using var ms = new MemoryStream(bytes);
            bi.BeginInit(); bi.CacheOption = BitmapCacheOption.OnLoad; bi.CreateOptions = BitmapCreateOptions.PreservePixelFormat; bi.StreamSource = ms; bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or IOException or ArgumentException)
        {
            return null;
        }
    }

    private byte[]? RunAdjust(BitmapSource src)
    {
        var (w, h) = (Doc.Model.Canvas.Width, Doc.Model.Canvas.Height);
        if (AdjustOverride is not null) return AdjustOverride(src, w, h);
        var dlg = new ImgAdjustDialog(src, w, h) { Owner = this };
        dlg.ShowDialog();
        return dlg.Result == true ? dlg.PngBytes : null;
    }

    private void AdjustBackgroundImage(string fileName, byte[] bytes, string sourcePath)
    {
        var src = DecodeImage(bytes);
        if (src is null) { OnVmMessage("edt.msg.imgfail", new (string, object)[] { ("file", fileName), ("error", T("edt.msg.imgbad")) }); return; }
        var baked = RunAdjust(src);
        if (baked is null) return;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var asset = stem + ".png";
        for (int n = 2; Doc.Model.Assets.ContainsKey(asset); n++) asset = $"{stem}-{n}.png";
        _vm.SetBackgroundImage(asset, baked);
        if (Doc.Elements.Count > 0 && Doc.Layers.Count > 0) { Doc.Elements[0].LayerId = EditorDocument.BackgroundLayerId; Doc.SyncElementOrderToLayers(); }
        _adjustSources[asset] = sourcePath;
    }

    private void AddPickedImage()
    {
        string? path;
        if (PickImageOverride is not null) path = PickImageOverride();
        else
        {
            var fd = new Microsoft.Win32.OpenFileDialog { Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|All files|*.*" };
            path = fd.ShowDialog(this) == true ? fd.FileName : null;
        }
        if (path is null) return;
        var fileName = Path.GetFileName(path);
        void Fail(string error) => OnVmMessage("edt.msg.imgfail", new (string, object)[] { ("file", fileName), ("error", error) });
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(ex.Message); return; }
        var src = DecodeImage(bytes);
        if (src is null) { Fail(T("edt.msg.imgbad")); return; }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var asset = fileName;
        var background = Doc.Model.Elements.Count == 0; // first item: fit as background
        if (background)
        {
            var baked = RunAdjust(src);
            if (baked is null) return;
            bytes = baked;
            src = DecodeImage(bytes);
            if (src is null) { Fail(T("edt.msg.imgbad")); return; }
            asset = stem + ".png";
        }
        var ext = Path.GetExtension(asset);
        // A different file under an existing asset name gets its own name; identical bytes are reused.
        for (int n = 2; Doc.Model.Assets.TryGetValue(asset, out var old) && !old.AsSpan().SequenceEqual(bytes); n++) asset = $"{stem}-{n}{ext}";
        _vm.AddImage(asset, bytes, src.PixelWidth, src.PixelHeight);
        if (background) _adjustSources[asset] = path;
    }

    private void ReadjustBackground()
    {
        if (Doc.Model.Elements.Count == 0 || Doc.Model.Elements[0] is not OpenImageElement img) return;
        byte[]? bytes = null;
        string? origPath = null;
        if (_adjustSources.TryGetValue(img.Source, out var sp) && File.Exists(sp)
            && Path.GetFileNameWithoutExtension(img.Source).StartsWith(Path.GetFileNameWithoutExtension(sp), StringComparison.OrdinalIgnoreCase))
        {
            try { bytes = File.ReadAllBytes(sp); origPath = sp; } catch (IOException) { bytes = null; }
        }
        if (bytes is null && !Doc.Model.Assets.TryGetValue(img.Source, out bytes)) return;
        var src = DecodeImage(bytes);
        if (src is null) { ShowMessage(T("edt.msg.imgbad")); return; }
        var baked = RunAdjust(src);
        if (baked is null) return;
        var stem = Path.GetFileNameWithoutExtension(origPath ?? img.Source);
        var asset = stem + ".png";
        for (int n = 2; Doc.Model.Assets.ContainsKey(asset); n++) asset = $"{stem}-{n}.png";
        _vm.SetBackgroundImage(asset, baked);
        if (Doc.Elements.Count > 0 && Doc.Layers.Count > 0) { Doc.Elements[0].LayerId = EditorDocument.BackgroundLayerId; Doc.SyncElementOrderToLayers(); }
        if (origPath is not null) _adjustSources[asset] = origPath;
    }

    // T747: re-adjust the background video from the file picked in this session, else from a temp copy of the asset.
    private void ReadjustBackgroundVideo()
    {
        if (Doc.Model.Elements.Count == 0 || Doc.Model.Elements[0] is not OpenVideoElement { Source: { } source }
            || !Doc.Model.Assets.TryGetValue(source, out var assetBytes)) return;
        var sessionSource = _adjustSources.TryGetValue(source, out var path) && File.Exists(path);
        string? tempDir = null;
        try
        {
            if (!sessionSource)
            {
                tempDir = Path.Combine(VideoOutputDirectoryOverride ?? Path.Combine(Path.GetTempPath(), "OpenTurzx", "video"), Guid.NewGuid().ToString("N"));
                path = Path.Combine(tempDir, TempVideoName(source));
                try
                {
                    Directory.CreateDirectory(tempDir);
                    File.WriteAllBytes(path, assetBytes);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    OnVmMessage("edt.msg.imgfail", new (string, object)[] { ("file", source), ("error", ex.Message) });
                    return;
                }
            }
            if (RunVideoAdjust(path!) is not { } turn) return;
            if (ImportVideoWithProgress(path!, turn, extractStill: true) is not var (name, bytes, still, stillBytes)) return;
            name = FreeAssetName(name, bytes);
            if (still is not null && stillBytes is not null) still = FreeAssetName(Path.GetFileNameWithoutExtension(name) + ".still.png", stillBytes);
            _vm.SetBackgroundVideo(name, bytes, still, stillBytes);
            if (Doc.Elements.Count > 0 && Doc.Layers.Count > 0) { Doc.Elements[0].LayerId = EditorDocument.BackgroundLayerId; Doc.SyncElementOrderToLayers(); }
            if (sessionSource) _adjustSources[name] = path!;
        }
        finally
        {
            if (tempDir is not null) DeleteVideoRunDirectory(tempDir);
        }
    }

    // A different file under an existing asset name gets its own name; identical bytes are reused.
    private string FreeAssetName(string name, byte[] bytes)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var asset = name;
        for (int n = 2; Doc.Model.Assets.TryGetValue(asset, out var old) && !old.AsSpan().SequenceEqual(bytes); n++) asset = $"{stem}-{n}{ext}";
        return asset;
    }

    // Asset name -> importable temp file name; the earlier import timestamp is cut so the name does not keep growing.
    private static string TempVideoName(string asset)
    {
        var name = System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(asset), "[^A-Za-z0-9_.-]", "_");
        return System.Text.RegularExpressions.Regex.Replace(name, @"^(.+\.mp4)\d{8}(-\d+)?\.mp4$", "$1");
    }

    private sealed class WpfClipboardStore : IClipboardStore
    {
        public void SetText(string text) { try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.ExternalException) { } }

        public string? GetText() { try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch (System.Runtime.InteropServices.ExternalException) { return null; } }
    }

    private bool IsElementVisible(string id) => Doc.Find(id)?.Visible ?? true;

    // The window is built before its language is set: the layer list is refreshed once the names are available.
    private void RefreshLayersForLanguage()
    {
        bool prev = _refreshing;
        _refreshing = true;
        try { RefreshLayers(); }
        finally { _refreshing = prev; }
    }

    // A layer made without a language got the raw key as its name, and older versions saved it that way.
    private void RepairRawLayerNames()
    {
        if (Loc is null) return;
        foreach (var layer in Doc.Layers)
        {
            if (!layer.Name.StartsWith("[!edt.layer.", StringComparison.Ordinal)) continue;
            layer.Name = layer.IsBackground ? T("edt.layer.background") : T("edt.layer.default").Replace("{n}", "1", StringComparison.Ordinal);
        }
    }

    private void EnsureEditorLayers()
    {
        if (Document is null) return;
        if (Doc.Layers.Count == 0)
        {
            Doc.EnsureLayers(T("edt.layer.background"), T("edt.layer.default").Replace("{n}", "1", StringComparison.Ordinal));
        }
        else
        {
            // Assign any newly added or ungrouped elements without disturbing existing layers.
            var valid = new HashSet<string>(Doc.Layers.Select(l => l.Id), StringComparer.Ordinal);
            bool anyUnassigned = Doc.Elements.Any(e => string.IsNullOrEmpty(e.LayerId) || !valid.Contains(e.LayerId));
            if (anyUnassigned)
                Doc.EnsureLayers(T("edt.layer.background"), T("edt.layer.default").Replace("{n}", "1", StringComparison.Ordinal));
        }
    }

    private void OnAddLayerClick(object sender, RoutedEventArgs e)
    {
        if (Document is null) return;
        EnsureEditorLayers();
        if (Doc.UserLayerCount >= EditorDocument.MaxUserLayers) return;
        int nextNum = Doc.UserLayerCount + 1;
        string name = T("edt.layer.default").Replace("{n}", nextNum.ToString(), StringComparison.Ordinal);
        Doc.Execute(new AddLayerCommand(name));
        RefreshAll();
    }

    private void RenameLayerGroup(OpenLayer layer)
    {
        if (layer.IsBackground) return;
        var dlg = new Window
        {
            Title = T("edt.layer.rename"),
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            MinWidth = 300,
        };
        dlg.SetResourceReference(Window.BackgroundProperty, "Studio.Surface");
        dlg.SetResourceReference(Window.ForegroundProperty, "Studio.Text");
        var root = new StackPanel { Margin = new Thickness(16) };
        var box = new TextBox { Text = layer.Name, MinWidth = 260, Margin = new Thickness(0, 0, 0, 12) };
        box.SelectAll();
        var btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = new Button { Content = T("dlg.btn.ok"), IsDefault = true, MinWidth = 76, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = T("dlg.btn.cancel"), IsCancel = true, MinWidth = 76 };
        ok.Click += (_, _) => { dlg.DialogResult = true; dlg.Close(); };
        btns.Children.Add(ok);
        btns.Children.Add(cancel);
        root.Children.Add(box);
        root.Children.Add(btns);
        dlg.Content = root;
        dlg.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(box.Text))
        {
            Doc.Execute(new RenameLayerCommand(layer.Id, box.Text));
            RefreshAll();
        }
    }

    private Border BuildLayerGroupHeader(OpenLayer layer, int count, int layerIndex)
    {
        var border = new Border
        {
            Tag = new LayerGroupHeaderTag(layer.Id),
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, layerIndex < Doc.Layers.Count - 1 ? 4 : 0, 0, 2),
            CornerRadius = new CornerRadius(4),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        border.SetResourceReference(Border.BackgroundProperty, "Studio.SurfaceAlt");
        AutomationProperties.SetAutomationId(border, "Edt.LayerGroup." + layer.Id);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var chev = new TextBlock
        {
            Text = layer.Collapsed ? "" : "",
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        chev.SetResourceReference(TextBlock.FontFamilyProperty, "Studio.IconFont");
        chev.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");

        string displayName = layer.IsBackground ? T("edt.layer.background") : layer.Name;
        var titlePanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 6, 0) };
        var titleText = new TextBlock
        {
            Text = displayName,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Opacity = layer.Visible ? 1.0 : 0.5,
        };
        var countText = new TextBlock
        {
            Text = $" ({count})",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = layer.Visible ? 0.85 : 0.45,
        };
        countText.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");
        titlePanel.Children.Add(titleText);
        titlePanel.Children.Add(countText);

        string lid = layer.Id;
        var lockBtn = LockToggle("Edt.LayerGroup." + lid + ".Lock", layer.Locked, false, on => new SetLayerLockedCommand(lid, on));
        var eyeBtn = LayerToggle("Edt.LayerGroup." + lid + ".Visible", "edt.layer.visible.btn", "", "", layer.Visible, on => new SetLayerVisibleCommand(lid, on));

        Grid.SetColumn(chev, 0);
        Grid.SetColumn(titlePanel, 1);
        Grid.SetColumn(lockBtn, 2);
        Grid.SetColumn(eyeBtn, 3);
        grid.Children.Add(chev);
        grid.Children.Add(titlePanel);
        grid.Children.Add(lockBtn);
        grid.Children.Add(eyeBtn);
        border.Child = grid;

        border.PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (OnToggle(args.OriginalSource as DependencyObject)) return;
            args.Handled = true;
            if (args.ClickCount == 2 && !layer.IsBackground)
            {
                RenameLayerGroup(layer);
                return;
            }
            layer.Collapsed = !layer.Collapsed;
            RefreshLayers();
        };

        if (!layer.IsBackground)
        {
            var menu = new ContextMenu();
            var miRename = new MenuItem { Header = T("edt.layer.rename") };
            miRename.Click += (_, _) => RenameLayerGroup(layer);
            var miUp = new MenuItem { Header = T("edt.layer.moveUp"), IsEnabled = layerIndex < Doc.Layers.Count - 1 };
            miUp.Click += (_, _) => { Doc.Execute(new ReorderLayerCommand(lid, layerIndex + 1)); RefreshAll(); };
            var miDown = new MenuItem { Header = T("edt.layer.moveDown"), IsEnabled = layerIndex > 1 };
            miDown.Click += (_, _) => { Doc.Execute(new ReorderLayerCommand(lid, layerIndex - 1)); RefreshAll(); };
            var miDelete = new MenuItem { Header = T("edt.layer.remove"), IsEnabled = Doc.UserLayerCount > 1 };
            miDelete.Click += (_, _) => { Doc.Execute(new RemoveLayerCommand(lid)); RefreshAll(); };
            menu.Items.Add(miRename);
            menu.Items.Add(new Separator());
            menu.Items.Add(miUp);
            menu.Items.Add(miDown);
            menu.Items.Add(new Separator());
            menu.Items.Add(miDelete);
            border.ContextMenu = menu;
        }
        return border;
    }

    // Layer row = type icon, name + kind subtitle, lock toggle, eye toggle.
    private ListBoxItem BuildLayerRow(OpenElement el, int n)
    {
        bool layerLocked = Doc.IsLayerLocked(el.LayerId);
        bool effLocked = el.Locked || layerLocked;
        bool effVisible = Doc.IsEffectivelyVisible(el.Id);

        var grid = new Grid { Margin = new Thickness(10, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock { Text = KindGlyph(el.Kind), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Opacity = effVisible ? 1.0 : 0.5 };
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "Studio.IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");
        var name = new TextBlock { Text = EditorViewModel.DisplayName(Doc, el.Id, T), TextTrimming = TextTrimming.CharacterEllipsis, Opacity = effVisible ? 1.0 : 0.5 };
        var kind = new TextBlock { Text = KindText(el.Kind), FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Opacity = effVisible ? 1.0 : 0.5 };
        kind.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");
        AutomationProperties.SetAutomationId(kind, "Edt.Layers." + n + ".Kind");
        _layerKinds[el.Id] = kind;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 4, 6, 4) };
        text.Children.Add(name);
        text.Children.Add(kind);
        var id = el.Id;

        var lockBtn = LockToggle("Edt.Layers." + n + ".Lock", effLocked, layerLocked, on => new SetElementLockedCommand(id, on));
        var eye = LayerToggle("Edt.Layers." + n + ".Visible", "edt.layer.visible.btn", "", "", el.Visible, on => new SetVisibleCommand(id, on));
        eye.IsEnabled = !effLocked;

        Grid.SetColumn(text, 1);
        Grid.SetColumn(lockBtn, 2);
        Grid.SetColumn(eye, 3);
        grid.Children.Add(icon);
        grid.Children.Add(text);
        grid.Children.Add(lockBtn);
        grid.Children.Add(eye);
        _layerLockToggles[id] = lockBtn;
        _layerToggles[id] = eye;

        var row = new ListBoxItem { Content = grid, Tag = id };
        void Tint(bool selected)
        {
            var key = selected ? "Studio.Text" : "Studio.TextMuted";
            kind.SetResourceReference(TextBlock.ForegroundProperty, key);
            icon.SetResourceReference(TextBlock.ForegroundProperty, key);
            // The open or inherited lock is muted too; a closed lock keeps its accent colour.
            if (lockBtn.Content is TextBlock lockGlyph && (layerLocked || lockBtn.IsChecked != true))
                lockGlyph.SetResourceReference(TextBlock.ForegroundProperty, key);
        }
        row.Selected += (_, _) => Tint(true);
        row.Unselected += (_, _) => Tint(false);
        return row;
    }

    private ToggleButton LockToggle(string autoId, bool locked, bool inherited, Func<bool, IEditorCommand> make)
    {
        var glyph = ToggleGlyph(locked ? "" : "");
        glyph.FontSize = 13;
        void StyleGlyph(bool isLocked)
        {
            glyph.Text = isLocked ? "" : "";
            if (inherited)
            {
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");
                glyph.Opacity = 0.65;
            }
            else if (isLocked)
            {
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "S18.Br.BtnFill");
                glyph.Opacity = 1.0;
            }
            else
            {
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");
                glyph.Opacity = 0.4;
            }
        }
        StyleGlyph(locked);
        string tip = T(inherited ? "edt.layer.locked.inherited" : "edt.layer.lock.btn");
        var t = new ToggleButton
        {
            Style = (Style)FindResource("RowToggle"),
            Content = glyph,
            IsChecked = locked,
            IsEnabled = !inherited,
            ToolTip = tip,
        };
        AutomationProperties.SetAutomationId(t, autoId);
        AutomationProperties.SetName(t, tip);
        void Apply(object? s, RoutedEventArgs e)
        {
            var on2 = ((ToggleButton)s!).IsChecked == true;
            StyleGlyph(on2);
            if (_refreshing || inherited) return;
            Doc.Execute(make(on2));
            RefreshAll();
        }
        t.Checked += Apply;
        t.Unchecked += Apply;
        return t;
    }

    private static TextBlock ToggleGlyph(string text)
    {
        var g = new TextBlock { Text = text, FontSize = 14 };
        g.SetResourceReference(TextBlock.FontFamilyProperty, "Studio.IconFont");
        return g;
    }

    private ToggleButton LayerToggle(string autoId, string key, string glyphOn, string glyphOff, bool on, Func<bool, IEditorCommand> make)
    {
        var t = new ToggleButton
        {
            Style = (Style)FindResource("RowToggle"),
            Content = ToggleGlyph(on ? glyphOn : glyphOff),
            IsChecked = on,
            ToolTip = T(key),
        };
        AutomationProperties.SetAutomationId(t, autoId);
        AutomationProperties.SetName(t, T(key));
        void Apply(object? s, RoutedEventArgs e)
        {
            var on2 = ((ToggleButton)s!).IsChecked == true;
            if (((ToggleButton)s!).Content is TextBlock g) g.Text = on2 ? glyphOn : glyphOff;
            if (_refreshing) return;
            Doc.Execute(make(((ToggleButton)s!).IsChecked == true));
            RefreshAll();
        }
        t.Checked += Apply;
        t.Unchecked += Apply;
        return t;
    }

    private static string KindGlyph(string kind) => kind switch
    {
        "image" => "",
        "video" => "",
        "ring" => "",
        "needle" => "",
        "bar" => "",
        "chart" => "",
        "hand" or "datetime" => "",
        "weather" => "",
        _ => "",
    };

    // Re-reads the document into every control. The document has no change event, so each view action calls this.
    private void RefreshAll()
    {
        if (_closed || _refreshing || Document is null || !IsInitialized) return;
        _refreshing = true;
        try
        {
            RefreshLayers();
            RefreshCanvas();
            RefreshProps();
            RefreshSide();
            SyncZoom();
            UpdateState();
            UpdateStatusStrip();
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshLayers()
    {
        EnsureEditorLayers();
        RepairRawLayerNames();
        if (AddLayerButton is not null)
        {
            bool canAdd = Doc.UserLayerCount < EditorDocument.MaxUserLayers;
            AddLayerButton.IsEnabled = canAdd;
            AddLayerButton.Content = T("edt.layer.add");
            AddLayerButton.ToolTip = T(canAdd ? "edt.layer.add.tip" : "edt.layer.max.tip");
        }

        var selected = Doc.Selection.Ids.ToHashSet(StringComparer.Ordinal);
        var sigBuilder = new System.Text.StringBuilder();
        sigBuilder.Append(Loc?.ResolvedTag ?? "").Append('|');
        for (int li = Doc.Layers.Count - 1; li >= 0; li--)
        {
            var l = Doc.Layers[li];
            sigBuilder.Append(l.Id).Append(':').Append(l.Name).Append(':').Append(l.Visible).Append(':').Append(l.Locked).Append(':').Append(l.Collapsed).Append(';');
            if (!l.Collapsed)
            {
                foreach (var el in Doc.Elements.Where(e => string.Equals(e.LayerId, l.Id, StringComparison.Ordinal)).Reverse())
                    sigBuilder.Append(el.Id).Append('=').Append(EditorViewModel.DisplayName(Doc, el.Id, T)).Append(':').Append(el.Visible).Append(':').Append(el.Locked).Append(',');
            }
        }
        string sig = sigBuilder.ToString();
        if (string.Equals(sig, _layersSignature, StringComparison.Ordinal))
        {
            var changed = false;
            foreach (var existing in LayersList.Items.OfType<ListBoxItem>())
            {
                if (existing.Tag is not string eid) continue;
                bool want = selected.Contains(eid);
                if (existing.IsSelected != want) changed = true;
                existing.IsSelected = want;
                if (_layerKinds.TryGetValue(eid, out var kindText) && Doc.Find(eid) is { } current)
                    kindText.Text = KindText(current.Kind);
            }
            if (changed && selected.Count == 1 && LayersList.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is string sid && selected.Contains(sid)) is { } shown)
                LayersList.ScrollIntoView(shown);
            return;
        }
        _layersSignature = sig;
        LayersList.Items.Clear();
        _layerToggles.Clear();
        _layerLockToggles.Clear();
        _layerKinds.Clear();

        int n = 0;
        // Topmost layer first (last in Doc.Layers), Background layer (index 0) always at bottom.
        for (int li = Doc.Layers.Count - 1; li >= 0; li--)
        {
            OpenLayer layer = Doc.Layers[li];
            var members = Doc.Elements.Where(e => string.Equals(e.LayerId, layer.Id, StringComparison.Ordinal)).Reverse().ToList();
            LayersList.Items.Add(BuildLayerGroupHeader(layer, members.Count, li));
            if (layer.Collapsed) continue;
            foreach (var el in members)
            {
                var item = BuildLayerRow(el, n);
                AutomationProperties.SetName(item, EditorViewModel.DisplayName(Doc, el.Id, T));
                AutomationProperties.SetAutomationId(item, "Edt.Layers." + n++);
                LayersList.Items.Add(item);
                item.IsSelected = selected.Contains(el.Id);
            }
        }
        if (selected.Count == 1 && LayersList.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.Tag is string sid && selected.Contains(sid)) is { } fresh)
            LayersList.ScrollIntoView(fresh);
    }

    private void RefreshLayerToggleText()
    {
        foreach (var eye in _layerToggles.Values)
        {
            eye.ToolTip = T("edt.layer.visible.btn");
            AutomationProperties.SetName(eye, T("edt.layer.visible.btn"));
        }
    }

    private Point _layerDown;
    private bool _layerArmed;
    private FrameworkElement? _layerMark;

    private static ListBoxItem? RowAt(DependencyObject? d)
    {
        while (d is not null and not ListBoxItem) d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as ListBoxItem;
    }

    private static Border? GroupHeaderAt(DependencyObject? d)
    {
        while (d is not null)
        {
            if (d is Border b && b.Tag is LayerGroupHeaderTag) return b;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private static bool OnToggle(DependencyObject? d)
    {
        while (d is not null and not ListBoxItem)
        {
            if (d is ToggleButton) return true;
            d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void OnLayerDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var row = RowAt(e.OriginalSource as DependencyObject);
        _layerArmed = row?.Tag is string sid && !Doc.IsEffectivelyLocked(sid) && !OnToggle(e.OriginalSource as DependencyObject);
        _layerDown = e.GetPosition(LayersList);
    }

    private void OnLayerMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_layerArmed || e.LeftButton != System.Windows.Input.MouseButtonState.Pressed) return;
        var d = e.GetPosition(LayersList) - _layerDown;
        if (Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _layerArmed = false;
        if (RowAt(e.OriginalSource as DependencyObject)?.Tag is not string id || Doc.IsEffectivelyLocked(id)) return;
        DragDrop.DoDragDrop(LayersList, new DataObject("ots.layer", id), DragDropEffects.Move);
        MarkDropTarget(null, false);
    }

    private void MarkDropTarget(FrameworkElement? el, bool above)
    {
        if (_layerMark is Border mb) mb.BorderThickness = new Thickness(0);
        else if (_layerMark is Control mc) mc.BorderThickness = new Thickness(0);
        _layerMark = el;
        if (el is null) return;
        if (el is Border b)
        {
            b.SetResourceReference(Border.BorderBrushProperty, "Studio.Accent");
            b.BorderThickness = new Thickness(0, 0, 0, 2);
        }
        else if (el is Control c)
        {
            c.SetResourceReference(Control.BorderBrushProperty, "Studio.Accent");
            c.BorderThickness = above ? new Thickness(0, 2, 0, 0) : new Thickness(0, 0, 0, 2);
        }
    }

    private void OnLayerDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetDataPresent("ots.layer"))
        {
            if (GroupHeaderAt(e.OriginalSource as DependencyObject) is { Tag: LayerGroupHeaderTag gt } hdr && !Doc.IsLayerLocked(gt.LayerId))
            {
                e.Effects = DragDropEffects.Move;
                MarkDropTarget(hdr, false);
            }
            else if (RowAt(e.OriginalSource as DependencyObject) is { Tag: string tid } row && Doc.Find(tid) is { } tel && !Doc.IsLayerLocked(tel.LayerId))
            {
                e.Effects = DragDropEffects.Move;
                MarkDropTarget(row, e.GetPosition(row).Y < row.ActualHeight / 2);
            }
            else MarkDropTarget(null, false);
        }
        else MarkDropTarget(null, false);
        e.Handled = true;
    }

    private void OnLayerDrop(object sender, DragEventArgs e)
    {
        var hdr = GroupHeaderAt(e.OriginalSource as DependencyObject);
        var row = RowAt(e.OriginalSource as DependencyObject);
        var above = row is not null && e.GetPosition(row).Y < row.ActualHeight / 2;
        MarkDropTarget(null, false);
        e.Handled = true;
        if (e.Data.GetData("ots.layer") is not string moving) return;
        if (hdr?.Tag is LayerGroupHeaderTag gt)
        {
            DropIntoLayerGroup(moving, gt.LayerId);
            return;
        }
        if (row?.Tag is string target) DropLayer(moving, target, above);
    }

    private void DropIntoLayerGroup(string movingId, string targetLayerId)
    {
        if (Doc.IndexOf(movingId) < 0 || Doc.IsLayerLocked(targetLayerId)) return;
        var set = Doc.Selection.Ids.Contains(movingId) ? Doc.Selection.Ids.ToHashSet(StringComparer.Ordinal) : new HashSet<string> { movingId };
        var cmds = Doc.Elements
            .Where(e => set.Contains(e.Id) && !Doc.IsEffectivelyLocked(e.Id) && !string.Equals(e.LayerId, targetLayerId, StringComparison.Ordinal))
            .Select(e => (IEditorCommand)new MoveElementToLayerCommand(e.Id, targetLayerId))
            .ToList();
        if (cmds.Count == 0) return;
        Doc.Execute(cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds, null));
        OnVmMessage("edt.msg.reordered");
        RefreshAll();
    }

    // T47 (manifest): dropping "above" a row puts the moved layers right after the target in Doc.Elements. Dragging a selected row moves every selected layer in its current order.
    internal void DropLayer(string movingId, string targetId, bool above)
    {
        if (Doc.IndexOf(movingId) < 0 || Doc.IndexOf(targetId) < 0) return;
        if (Doc.IsEffectivelyLocked(movingId)) return;
        var targetEl = Doc.Find(targetId);
        if (targetEl is null || Doc.IsLayerLocked(targetEl.LayerId)) return;
        var set = Doc.Selection.Ids.Contains(movingId) ? Doc.Selection.Ids.ToHashSet(StringComparer.Ordinal) : new HashSet<string> { movingId };
        if (set.Contains(targetId)) return;
        var movers = Doc.Elements.Select(e => e.Id).Where(id => set.Contains(id) && !Doc.IsEffectivelyLocked(id)).ToList();
        if (movers.Count == 0) return;

        var cmds = new List<IEditorCommand>();
        if (!string.IsNullOrEmpty(targetEl.LayerId))
        {
            foreach (var m in movers)
            {
                if (Doc.Find(m) is { } me && !string.Equals(me.LayerId, targetEl.LayerId, StringComparison.Ordinal))
                    cmds.Add(new MoveElementToLayerCommand(m, targetEl.LayerId));
            }
        }
        if (cmds.Count > 0)
        {
            Doc.Execute(cmds.Count == 1 ? cmds[0] : new CompositeCommand(cmds, null));
            cmds.Clear();
        }

        if (!above) movers.Reverse();
        var sim = Doc.Elements.Select(e => e.Id).ToList();
        var prev = targetId;
        foreach (var m in movers)
        {
            int from = sim.IndexOf(m);
            sim.RemoveAt(from);
            int to = sim.IndexOf(prev) + (above ? 1 : 0);
            sim.Insert(to, m);
            if (from != to) cmds.Add(new ReorderByDragCommand(m, to));
            prev = m;
        }
        if (cmds.Count > 0)
        {
            Doc.Execute(new CompositeCommand(cmds, null));
            OnVmMessage("edt.msg.reordered");
        }
        RefreshAll();
    }

    private PreviewWindow? _preview;

    internal IRenderData? LastRenderData { get; private set; }

    private bool _imperialSeen;

    private bool IsImperial() =>
        string.Equals(SettingsStore?.Read("display.units"), "imperial", StringComparison.OrdinalIgnoreCase);

    // T729: geometry measured with the data the canvas renders (LastRenderData, _telemetry before the first render), evaluated per call.
    private RenderGeometryContext GeometryContext() =>
        new(_text, LastRenderData ?? _telemetry, DateTime.Now, Assets: Doc.Model.Assets) { NetMode = NetUnitSource(), Culture = UiCulture(), WindName = WindName, Fahrenheit = IsImperial, MoonName = _renderer.MoonPhaseNameSource, FeelsWord = _renderer.FeelsWordSource };

    internal DateTime PreviewLocalNow() => _vm.SampleData && !_scrub.IsOverridden ? _telemetry.T.DateTime : _scrub.Resolve(DateTime.Now);

    private OpenTurzx.Core.Telemetry.NetUnitMode _netUnitSeen;

    // Network and temperature units can change in Settings while the editor is open; follow them when the window is used again.
    private void FollowNetUnit()
    {
        var mode = NetUnitSource();
        var imp = IsImperial();
        if (mode == _netUnitSeen && imp == _imperialSeen) return;
        _netUnitSeen = mode;
        _imperialSeen = imp;
        SamplePanelHost.RefreshUnits();
        RefreshCanvas();
    }

    private void RefreshCanvas()
    {
        _preview?.Refresh();
        LastRenderData = new OptionsRenderData(_telemetry, new FrameRenderOptions(HideData: !_vm.SampleData, Fahrenheit: IsImperial()));
        var img = _renderer.Render(Doc.Model, LastRenderData, PreviewLocalNow());
        if (_bitmap is null || _bitmap.PixelWidth != img.Width || _bitmap.PixelHeight != img.Height)
        {
            _bitmap = new WriteableBitmap(img.Width, img.Height, 96, 96, PixelFormats.Bgra32, null);
            CanvasImage.Source = _bitmap;
        }
        _bitmap.WritePixels(new Int32Rect(0, 0, img.Width, img.Height), img.Pixels, img.Width * 4, 0);
        _canvasSize = (img.Width, img.Height);
        CanvasImage.Width = img.Width * _view.Zoom;
        CanvasImage.Height = img.Height * _view.Zoom;
        RefreshPlaceholders();
        RefreshSelectionOverlay();
    }

    // S15 P6: selection frame + 8 handles, editor chrome only (never rendered to the device).
    private void RefreshSelectionOverlay()
    {
        SelectionOverlay.Children.Clear();
        var z = _view.Zoom;
        SelectionOverlay.Width = _canvasSize.Item1 * z;
        SelectionOverlay.Height = _canvasSize.Item2 * z;
        var brush = (Brush)(TryFindResource("Brush.Accent") ?? Brushes.DodgerBlue);
        var ids = Doc.Selection.Ids;
        if (ids.Count > 1)
        {
            // C13: group frame, per-item frames (index 0 = key item) and a key marker; no single-item handles.
            if (_canvasInput.SelectionFrame() is { } g) AddFrame(g, "Group", brush, z, null);
            for (int i = 0; i < ids.Count; i++)
            {
                if (Doc.Find(ids[i]) is not { } el) continue;
                var bb = ElementGeometry.Bounds(el, GeometryContext());
                var r = new Rect(new System.Windows.Point(bb.Left, bb.Top), new System.Windows.Point(bb.Right, bb.Bottom));
                AddFrame(r, i.ToString(System.Globalization.CultureInfo.InvariantCulture), brush, z, i == 0 ? new DoubleCollection { 3, 2 } : null);
                if (i == 0)
                {
                    var key = new System.Windows.Shapes.Rectangle { Width = 7, Height = 7, Fill = brush, Stroke = Brushes.White, StrokeThickness = 1 };
                    AutomationProperties.SetAutomationId(key, "Edt.Canvas.Sel.Key");
                    Canvas.SetLeft(key, Math.Max(0, r.Left * z));
                    Canvas.SetTop(key, Math.Max(0, r.Top * z));
                    SelectionOverlay.Children.Add(key);
                }
            }
        }
        else if (_canvasInput.SelectionFrame() is { } f)
        {
            var frame = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(1, f.Width * z), Height = Math.Max(1, f.Height * z),
                Stroke = brush, StrokeThickness = 1,
            };
            Canvas.SetLeft(frame, f.Left * z);
            Canvas.SetTop(frame, f.Top * z);
            SelectionOverlay.Children.Add(frame);
            foreach (var (name, pt) in _canvasInput.HandlePoints())
            {
                var h = new System.Windows.Shapes.Rectangle { Width = 7, Height = 7, Fill = Brushes.White, Stroke = brush, StrokeThickness = 1 };
                AutomationProperties.SetAutomationId(h, "Edt.Canvas.Handle." + name);
                Canvas.SetLeft(h, Math.Max(0, pt.X * z - 3.5));
                Canvas.SetTop(h, Math.Max(0, pt.Y * z - 3.5));
                SelectionOverlay.Children.Add(h);
            }
        }
        foreach (var (vertical, pos) in _canvasInput.Guides)
        {
            var key = pos.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            var line = new System.Windows.Shapes.Line
            {
                Stroke = Brushes.Magenta, StrokeThickness = 1,
                X1 = vertical ? pos * z : 0, X2 = vertical ? pos * z : SelectionOverlay.Width,
                Y1 = vertical ? 0 : pos * z, Y2 = vertical ? SelectionOverlay.Height : pos * z,
            };
            AutomationProperties.SetAutomationId(line, "Edt.Canvas.Guide." + (vertical ? "V." : "H.") + key);
            SelectionOverlay.Children.Add(line);
        }
        if (_canvasInput.Band is { } b)
        {
            var band = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(1, b.Width * z), Height = Math.Max(1, b.Height * z),
                Stroke = brush, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 3, 2 },
            };
            Canvas.SetLeft(band, b.Left * z);
            Canvas.SetTop(band, b.Top * z);
            SelectionOverlay.Children.Add(band);
        }
    }

    private void AddFrame(Rect r, string name, Brush brush, double z, DoubleCollection? dash)
    {
        var fr = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(1, r.Width * z), Height = Math.Max(1, r.Height * z), Stroke = brush, StrokeThickness = 1,
        };
        if (dash is not null) fr.StrokeDashArray = dash;
        AutomationProperties.SetAutomationId(fr, "Edt.Canvas.Sel." + name);
        Canvas.SetLeft(fr, r.Left * z);
        Canvas.SetTop(fr, r.Top * z);
        SelectionOverlay.Children.Add(fr);
    }

    private void ApplyView()
    {
        // T207: pan stays inside the edit zone: image position (offset minus scroll) within [min(0,vp-img), max(0,vp-img)].
        _canvasInput.ViewportSize = new Size(Viewport.ActualWidth, Viewport.ActualHeight);
        _canvasInput.ImageSize = new Size(CanvasHostGrid.ActualWidth, CanvasHostGrid.ActualHeight);
        var sx = CanvasScroll.HorizontalOffset;
        var sy = CanvasScroll.VerticalOffset;
        _canvasInput.ScrollOffset = new Vector(sx, sy);
        var o = _canvasInput.ViewOffset;
        var dx = Viewport.ActualWidth - CanvasHostGrid.ActualWidth;
        var dy = Viewport.ActualHeight - CanvasHostGrid.ActualHeight;
        var px = Math.Clamp(o.X - sx, Math.Min(0, dx), Math.Max(0, dx));
        var py = Math.Clamp(o.Y - sy, Math.Min(0, dy), Math.Max(0, dy));
        CanvasHostGrid.RenderTransform = new TranslateTransform(px + sx, py + sy);
    }

    private void OnCanvasWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (e.OriginalSource == ScrubSlider || (e.OriginalSource is DependencyObject src && ScrubSlider.IsAncestorOf(src))) return;
        _canvasInput.Wheel(e.GetPosition(Viewport), e.Delta, System.Windows.Input.Keyboard.Modifiers);
        var pct = (int)Math.Round(_canvasInput.Zoom * 100);
        if ((int)ZoomSlider.Value != pct) ZoomSlider.Value = Math.Clamp(pct, ZoomSlider.Minimum, ZoomSlider.Maximum);
        _autoFit = false;
        ApplyView();
        e.Handled = true;
    }

    private System.Windows.Point CanvasPoint(System.Windows.Input.MouseEventArgs e)
    {
        if (_canvasInput.IsPanning)
        {
            var v = e.GetPosition(Viewport);
            return new System.Windows.Point(v.X / _view.Zoom, v.Y / _view.Zoom);
        }
        var p = e.GetPosition(CanvasImage);
        return new System.Windows.Point(p.X / _view.Zoom, p.Y / _view.Zoom);
    }

    private System.Windows.Point _rightDownPos;

    // T49: a right press+release within 4 px is a click (context menu); larger moves are a pan.
    internal static bool IsRightClick(Point down, Point up) => Math.Abs(up.X - down.X) < 4 && Math.Abs(up.Y - down.Y) < 4;

    private void OnCanvasMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        Viewport.Focus();
        if (e.ChangedButton == System.Windows.Input.MouseButton.Right) _rightDownPos = e.GetPosition(Viewport);
        CanvasImage.CaptureMouse();
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left)
        {
            var v = e.GetPosition(Viewport);
            _canvasInput.PointerDown(new System.Windows.Point(v.X / _view.Zoom, v.Y / _view.Zoom), e.ChangedButton, System.Windows.Input.Keyboard.Modifiers);
        }
        else _canvasInput.PointerDown(CanvasPoint(e), e.ChangedButton, System.Windows.Input.Keyboard.Modifiers);
        if (_canvasInput.IsPanning) { _autoFit = false; CanvasImage.Cursor = System.Windows.Input.Cursors.SizeAll; }
        e.Handled = true;
    }

    private void OnCanvasMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_canvasInput.IsGestureActive)
        {
            _canvasInput.PointerMove(CanvasPoint(e), System.Windows.Input.Keyboard.Modifiers);
            ApplyView();
        }
        else _canvasInput.PointerHover(CanvasPoint(e));
        CanvasImage.Cursor = _canvasInput.IsPanning ? System.Windows.Input.Cursors.SizeAll : _canvasInput.HoverCursor;
    }

    private void OnCanvasMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var p = CanvasPoint(e);
        if (CanvasImage.IsMouseCaptured) CanvasImage.ReleaseMouseCapture();
        _canvasInput.PointerUp(p, System.Windows.Input.Keyboard.Modifiers);
        ApplyView();
        e.Handled = true;
        if (e.ChangedButton != System.Windows.Input.MouseButton.Right) return;
        var up = e.GetPosition(Viewport);
        if (IsRightClick(_rightDownPos, up)) OpenCanvasContextMenu(up);
    }

    // Right click (no drag): selects the element under the cursor unless already selected, then opens the menu there.
    internal bool OpenCanvasContextMenu(System.Windows.Point viewportPos)
    {
        if (Document is null) return false;
        var p = Viewport.TranslatePoint(viewportPos, CanvasImage);
        var zoom = CanvasImage.ActualWidth / Doc.Model.Canvas.Width;
        if (_canvasInput.Pick(new System.Windows.Point(p.X / zoom, p.Y / zoom), false) is { } id && !Doc.Selection.Ids.Contains(id))
        {
            Doc.Selection.SelectOnly(id);
            RefreshAll();
        }
        var menu = BuildCanvasContextMenu();
        menu.PlacementTarget = Viewport;
        menu.Placement = PlacementMode.Relative;
        menu.HorizontalOffset = viewportPos.X;
        menu.VerticalOffset = viewportPos.Y;
        Viewport.ContextMenu = menu;
        menu.IsOpen = true;
        return true;
    }

    internal ContextMenu BuildCanvasContextMenu()
    {
        var menu = new ContextMenu();
        foreach (var key in new[] { "Edit.Copy", "Edit.Cut", "Edit.Paste", "Edit.Duplicate", "Edit.Rename", "Edit.Delete" }) menu.Items.Add(CtxItem(key));
        menu.Items.Add(new Separator());
        foreach (var key in new[] { "Edit.BringToFront", "Edit.BringForward", "Edit.SendBackward", "Edit.SendToBack", "Edit.SortByType" }) menu.Items.Add(CtxItem(key));
        if (Doc.Selection.Ids.Count > 0)
        {
            menu.Items.Add(new Separator());
            var arrange = CtxParent("Arrange", "edt.tb.align");
            foreach (var key in new[] { "Align.Left", "Align.Centre", "Align.Right", "Align.Top", "Align.Middle", "Align.Bottom" }) arrange.Items.Add(CtxItem(key));
            arrange.Items.Add(new Separator());
            foreach (var key in new[] { "Align.DistributeH", "Align.DistributeV" }) arrange.Items.Add(CtxItem(key));
            arrange.Items.Add(new Separator());
            foreach (var key in new[] { "Align.SameWidth", "Align.SameHeight", "Align.SameSize" }) arrange.Items.Add(CtxItem(key));
            menu.Items.Add(arrange);
        }
        menu.Items.Add(new Separator());
        var add = CtxParent("Add", "edt.tb.add");
        foreach (var key in new[] { "Add.Text", "Add.Data", "Add.StatusBar", "Add.DynamicBar", "Add.ArcBar", "Add.Needle", "Add.Chart", "Add.Clock", "Add.Weather", "Add.WeatherForecastRow", "Add.WeatherForecastCol", "Add.MoonPhase", "Add.Image", "Add.Animation" }) add.Items.Add(CtxItem(key));
        menu.Items.Add(add);
        return menu;
    }

    private MenuItem CtxParent(string name, string langKey)
    {
        var item = new MenuItem { Header = T(langKey) };
        AutomationProperties.SetAutomationId(item, "Edt.Ctx." + name);
        return item;
    }

    private MenuItem CtxItem(string key)
    {
        var name = key[(key.IndexOf('.') + 1)..].ToLowerInvariant();
        var langKey = key switch
        {
            "Edit.BringForward" => "edt.tb.edit.forward",
            "Edit.SendBackward" => "edt.tb.edit.backward",
            _ => "edt.tb." + key[..key.IndexOf('.')].ToLowerInvariant() + "." + name,
        };
        var item = new MenuItem { Header = T(langKey), Command = _vm.MenuCommands[key] };
        AutomationProperties.SetAutomationId(item, "Edt.Ctx." + key);
        return item;
    }

    private void OnCanvasKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (_canvasInput.Key(e.Key, System.Windows.Input.Keyboard.Modifiers)) e.Handled = true;
    }

    // S11 ED7: editor-only chrome over the canvas; never part of the render sent to the device.
    private void RefreshPlaceholders()
    {
        PlaceholderCanvas.Children.Clear();
        PlaceholderCanvas.Width = _canvasSize.Item1 * _view.Zoom;
        PlaceholderCanvas.Height = _canvasSize.Item2 * _view.Zoom;
        var brush = (Brush)(TryFindResource("Brush.Accent") ?? Brushes.Gray);
        var z = _view.Zoom;
        foreach (var p in PlaceholderDetector.Detect(Doc.Model))
        {
            var rect = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(1, p.W * z),
                Height = Math.Max(1, p.H * z),
                Stroke = brush,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Tag = p.ElementId,
            };
            Canvas.SetLeft(rect, p.X * z);
            Canvas.SetTop(rect, p.Y * z);
            PlaceholderCanvas.Children.Add(rect);
            var text = new TextBlock { Text = KindText(p.Kind), Foreground = brush, FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Tag = p.ElementId };
            Canvas.SetLeft(text, p.X * z + 3);
            Canvas.SetTop(text, p.Y * z + 2);
            PlaceholderCanvas.Children.Add(text);
        }
    }

    private string _propsSelKey = string.Empty;

    private void OnAlignRefChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _vm is null || AlignRefBox.SelectedIndex < 0) return;
        _vm.AlignReference = (AlignRef)AlignRefBox.SelectedIndex;
    }

    private void OnMultiColourChanged(object? sender, EventArgs e)
    {
        if (_refreshing) return;
        _vm.ApplyFont("font.color", ColorPickerControl.Hex(MultiFontColour.Value), "multi.colour");
    }

    private void RefreshMultiPanel()
    {
        int n = Doc.Selection.Ids.Count;
        MultiPanel.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        MultiHeader.Text = T("edt.status.multisel").Replace("{count}", n.ToString(), StringComparison.Ordinal);
        AlignRefBox.SelectedIndex = (int)_vm.AlignReference;
        MultiFontSection.Visibility = n > 1 && _vm.MultiHasFont ? Visibility.Visible : Visibility.Collapsed;
        _multiFont.Refresh();
        MultiFontColour.Value = _vm.MultiFontColor is { } mc && ColorPickerControl.TryParse(mc, out var mcc) ? mcc : System.Windows.Media.Colors.Transparent;
    }

    // T929: datetime pattern = editable choice list (pattern + sample of now in the UI language); free text stays.
    private static readonly string[] DatePatterns =
    {
        "ddd", "dddd", "dd.MM.yyyy", "d. M. yyyy", "dd.MM.", "yyyy-MM-dd", "dd/MM/yyyy", "d. MMMM yyyy", "HH:mm:ss", "HH:mm", "hh:mm tt",
    };

    private sealed record PatternChoice(string Pattern, string Sample)
    {
        public override string ToString() => Pattern; // the text box part holds only the pattern
    }

    // StudioStyles' ComboBox has no editable part: same look and theme keys, plus PART_EditableTextBox.
    private const string PatternComboTemplate = """
        <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="ComboBox">
            <Grid>
                <ToggleButton Focusable="False" ClickMode="Press" IsChecked="{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}">
                    <ToggleButton.Template>
                        <ControlTemplate TargetType="ToggleButton">
                            <Border Background="{DynamicResource Studio.Input}" BorderBrush="{DynamicResource Studio.Border}" BorderThickness="1" CornerRadius="{DynamicResource Radius}">
                                <TextBlock Style="{DynamicResource Glyph}" FontSize="10" Text="&#xE70D;" HorizontalAlignment="Right" Margin="0,0,8,0" Foreground="{DynamicResource Studio.TextMuted}"/>
                            </Border>
                        </ControlTemplate>
                    </ToggleButton.Template>
                </ToggleButton>
                <TextBox x:Name="PART_EditableTextBox" Style="{x:Null}" MaxLength="64" Margin="6,1,28,1" VerticalAlignment="Center"
                         Background="Transparent" BorderThickness="0" Foreground="{DynamicResource Studio.Text}" CaretBrush="{DynamicResource Studio.Text}"/>
                <Popup x:Name="PART_Popup" IsOpen="{TemplateBinding IsDropDownOpen}" Placement="Bottom" AllowsTransparency="True" Focusable="False" PopupAnimation="{DynamicResource Motion.Popup}">
                    <Border MinWidth="{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}" Background="{DynamicResource Studio.Surface}" BorderBrush="{DynamicResource Studio.Border}" BorderThickness="1" CornerRadius="{DynamicResource Radius}" Padding="4">
                        <ScrollViewer MaxHeight="{TemplateBinding MaxDropDownHeight}"><ItemsPresenter/></ScrollViewer>
                    </Border>
                </Popup>
            </Grid>
        </ControlTemplate>
        """;

    private const string PatternItemTemplate = """
        <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            <StackPanel Orientation="Horizontal">
                <TextBlock Text="{Binding Pattern}" MinWidth="96" Margin="0,0,12,0" Foreground="{DynamicResource Studio.Text}"/>
                <TextBlock Text="{Binding Sample}" Foreground="{DynamicResource Studio.TextMuted}"/>
            </StackPanel>
        </DataTemplate>
        """;

    private ComboBox PatternBox(PropertyPanelModel panel, PropertyField f)
    {
        var culture = UiCulture() ?? System.Globalization.CultureInfo.CurrentCulture;
        var now = DateTime.Now;
        string original = f.Mixed ? string.Empty : f.Value;
        var combo = new ComboBox
        {
            IsEditable = true,
            IsTextSearchEnabled = false, // no auto-complete over an own pattern
            MaxDropDownHeight = 360,
            Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(PatternComboTemplate),
            ItemTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(PatternItemTemplate),
            ItemsSource = DatePatterns.Select(p => new PatternChoice(p, OpenTurzx.Core.Render.DateFormatter.Format(p, now, culture))).ToList(),
            Text = original,
        };
        AutomationProperties.SetAutomationId(combo, "Edt.Prop." + f.Name);
        AutomationProperties.SetName(combo, PropText(f.Name));
        bool done = false;
        void Commit(string text)
        {
            if (done || text == original) return;
            done = true;
            if (!panel.SetValue(f.Name, text)) { combo.Text = original; done = false; return; }
            panel.EndEditSession(); // one undo step per change
            RefreshAll();
        }
        combo.SelectionChanged += (_, _) => { if (!combo.IsDropDownOpen && combo.SelectedItem is PatternChoice c) Commit(c.Pattern); };
        combo.DropDownClosed += (_, _) => { if (combo.SelectedItem is PatternChoice c) Commit(c.Pattern); };
        combo.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter) { Commit(combo.Text); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Escape) { combo.Text = original; e.Handled = true; }
        };
        combo.IsKeyboardFocusWithinChanged += (_, e) => { if (!(bool)e.NewValue && !combo.IsDropDownOpen) Commit(combo.Text); };
        return combo;
    }

    // One undo step per change; the rows are rebuilt so that the font.bold row and the B button agree.
    private void HookBool(System.Windows.Controls.Primitives.ToggleButton toggle, PropertyPanelModel panel, string name)
    {
        void Write(string value)
        {
            if (!panel.SetValue(name, value)) return;
            panel.EndEditSession();
            RefreshAll();
        }
        toggle.Checked += (_, _) => Write("true");
        toggle.Unchecked += (_, _) => Write("false");
    }

    private const double PropLabelWidth = 100;

    // T1590: the colour popup of this window that is open, if any.
    private ColorPickerControl? OpenColourPicker =>
        ColorPickerControl.OpenPicker is { } p && ReferenceEquals(Window.GetWindow(p), this) ? p : null;

    private bool _propsSkipped; // a panel rebuild was held back while a popup was open

    // T1590: one selection in a popup = one undo step; a held-back rebuild runs after it ends.
    private void HookColourPicker(ColorPickerControl picker, Func<bool>? mixed = null)
    {
        System.Windows.Media.Color? start = null; // stays null for mixed values: any applied colour counts
        picker.SelectionStarted += (_, _) =>
        {
            start = mixed?.Invoke() == true ? null : picker.Value;
            _propsSkipped = false;
            Doc.History.BeginPreview();
        };
        picker.SelectionEnded += (_, applied) =>
        {
            if (applied && picker.Value != start) Doc.History.CommitPreview();
            else Doc.History.CancelPreview();
            if (_propsSkipped) RefreshAll(); // nothing changed = the panel stays as it is
        };
    }

    private void RefreshProps()
    {
        // A rebuild would remove the picker that owns the open popup.
        if (OpenColourPicker is not null) { _propsSkipped = true; return; }
        RefreshMultiPanel();
        PropsHost.Children.Clear();
        var panel = new PropertyPanelModel(Doc, Doc.Selection.Ids.ToList());
        if (panel.IsReadOnly && Doc.Selection.Ids.Any(Doc.IsEffectivelyLocked))
        {
            var banner = new Border
            {
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 8),
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
            };
            banner.SetResourceReference(Border.BackgroundProperty, "Studio.SurfaceAlt");
            banner.SetResourceReference(Border.BorderBrushProperty, "Studio.Border");
            var sp = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            var lIcon = new TextBlock { Text = "", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            lIcon.SetResourceReference(TextBlock.FontFamilyProperty, "Studio.IconFont");
            lIcon.SetResourceReference(TextBlock.ForegroundProperty, "S18.Br.BtnFill");
            var lTxt = new TextBlock { Text = T("edt.layer.locked.banner"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            lTxt.SetResourceReference(TextBlock.ForegroundProperty, "Studio.TextMuted");
            sp.Children.Add(lIcon);
            sp.Children.Add(lTxt);
            banner.Child = sp;
            PropsHost.Children.Add(banner);
        }
        string selKey = string.Join(",", Doc.Selection.Ids);
        if (selKey != _propsSelKey) { _propsSelKey = selKey; panel.EndEditSession(); } // S15: selection change ends the edit session
        _undoProvider ??= _ => new UndoStackEditUndo(Doc.History);
        LiveEditBehavior.UndoProvider = _undoProvider;
        bool fontDone = false;
        var single = Doc.Selection.Ids.Count == 1 ? Doc.Find(Doc.Selection.Ids[0]) : null;
        var specRows = single is null ? null : PropertyFieldSpec.Rows(single.Kind);
        void AddField(PropertyField field)
        {
            var f = field;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var name = new TextBlock { Text = PropText(f.Name), Width = PropLabelWidth, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement editor;
            if (f.Name is "font.family" or "font.size")
            {
                // one picker hosts family + size (Edt.Prop.font); the pair is shown once.
                if (fontDone) return;
                fontDone = true;
                name.Text = PropText("font");
                PropertyFontEdit? fontEdit = null;
                fontEdit = new PropertyFontEdit(panel, () => { RefreshAll(); OnVmMessage("edt.msg.fontset", ("family", fontEdit!.FontFamilyName), ("size", fontEdit.FontSize)); });
                var picker = new FontPickerControl { DataContext = fontEdit, IsEnabled = !panel.IsReadOnly };
                Shell.FontWeightManager.ApplyLastEffective(picker);
                // T1092: PropertyFontEdit has no Bold, so the B button mirrors the font.bold field here (multi selection uses MultiFont).
                if (panel.Fields.FirstOrDefault(x => x.Name == "font.bold") is { ReadOnly: false } bold)
                {
                    System.Windows.Data.BindingOperations.ClearBinding(picker.BoldToggle, System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty);
                    picker.BoldToggle.IsChecked = !bold.Mixed && string.Equals(bold.Value, "true", StringComparison.OrdinalIgnoreCase);
                    HookBool(picker.BoldToggle, panel, "font.bold");
                }
                var host = new Border { Child = picker };
                host.IsKeyboardFocusWithinChanged += (_, e) => { if (!(bool)e.NewValue) panel.EndEditSession(); };
                AutomationProperties.SetAutomationId(host, "Edt.Prop.font");
                AutomationProperties.SetName(host, name.Text);
                editor = host;
            }
            else if (f.Name == "font.align" && !f.ReadOnly)
            {
                // S15 P5: displayed Right, Center, Left; model values right/center/left.
                var combo = EnumCombo(f.Name, new[] { "right", "center", "left" }, f.Mixed ? null : f.Value, v =>
                {
                    if (!panel.SetValue(f.Name, v)) return;
                    panel.EndEditSession();
                    RefreshAll();
                });
                AutomationProperties.SetAutomationId(combo, "Edt.Prop.font.align");
                AutomationProperties.SetName(combo, PropText(f.Name));
                editor = combo;
            }
            else if (f.Name == "pattern" && !f.ReadOnly)
            {
                editor = PatternBox(panel, f);
            }
            else if (f.Name == "font.gradient")
            {
                // S15 P5: gradient colour row (after the text colour); shown only while a gradient exists.
                var grad = single switch { OpenLabelElement l => l.Font.Gradient, OpenDateTimeElement d => d.Font.Gradient, _ => null };
                if (grad is null || single is null) return;
                name.Text = PropText("font.gradient.to");
                var picker = new ColorPickerControl();
                Shell.FontWeightManager.ApplyLastEffective(picker);
                if (ColorPickerControl.TryParse(grad.To, out var gc)) picker.Value = gc;
                AutomationProperties.SetAutomationId(picker, "Edt.Prop.font.gradient.to");
                AutomationProperties.SetName(picker, name.Text);
                var lastTo = grad.To;
                HookColourPicker(picker);
                picker.ValueChanged += (_, _) =>
                {
                    var hex = ColorPickerControl.Hex(picker.Value);
                    if (hex == lastTo || !picker.IsLoaded) return;
                    lastTo = hex;
                    var ng = new OpenGradient { To = hex, Direction = grad.Direction };
                    Doc.Execute(new SetPropertyCommand(single.Id, "font.gradient", ng));
                    RefreshAll();
                };
                editor = picker;
                PadCheckRow(row); // T1109: colour rows have the input row pitch too
            }
            else if (f.Type == PropertyFieldType.Colour && !f.ReadOnly)
            {
                var picker = new ColorPickerControl();
                Shell.FontWeightManager.ApplyLastEffective(picker);
                if (!f.Mixed && ColorPickerControl.TryParse(f.Value, out var c)) picker.Value = c;
                AutomationProperties.SetAutomationId(picker, "Edt.Prop." + f.Name);
                AutomationProperties.SetName(picker, name.Text);
                var last = f.Value;
                HookColourPicker(picker, () => f.Mixed);
                picker.IsKeyboardFocusWithinChanged += (_, e) => { if (!(bool)e.NewValue) panel.EndEditSession(); };
                picker.ValueChanged += (_, _) =>
                {
                    var hex = ColorPickerControl.Hex(picker.Value);
                    if (hex == last || !picker.IsLoaded) return;
                    last = hex;
                    panel.SetValue(f.Name, hex);
                    if (ReferenceEquals(ColorPickerControl.OpenPicker, picker)) RefreshAll(); // live canvas
                };
                editor = picker;
                PadCheckRow(row);
            }
            else if (f.Type == PropertyFieldType.Bool)
            {
                var cb = new CheckBox { IsChecked = !f.Mixed && string.Equals(f.Value, "true", StringComparison.OrdinalIgnoreCase), IsThreeState = false, IsEnabled = !f.ReadOnly };
                AutomationProperties.SetAutomationId(cb, "Edt.Prop." + f.Name);
                AutomationProperties.SetName(cb, name.Text);
                if (!f.ReadOnly) HookBool(cb, panel, f.Name);
                // Own host so the box is at offset 0 of the control (same as the spec check rows).
                editor = new Grid { Margin = new Thickness(CheckInset, 0, 0, 0), Children = { cb } };
                PadCheckRow(row);
            }
            else if (f.Type == PropertyFieldType.Enum && !f.ReadOnly)
            {
                var kind = (single ?? Doc.Selection.Ids.Select(Doc.Find).First()!).Kind;
                var values = OpenThemeSchema.ForKind(kind)!.First(s => s.Name == f.Name).Values!;
                var combo = EnumCombo(f.Name, values, f.Mixed ? null : f.Value, v =>
                {
                    if (!panel.SetValue(f.Name, v)) return;
                    panel.EndEditSession(); // one undo step per change
                    RefreshAll();
                });
                AutomationProperties.SetAutomationId(combo, "Edt.Prop." + f.Name);
                AutomationProperties.SetName(combo, name.Text);
                editor = combo;
            }
            else
            {
                bool readOnly = f.ReadOnly || (f.Name == "width" && single is not null && PropertyFieldSpec.WidthReadOnly(single));
                bool opacity = PropertyFieldSpec.IsOpacity(f.Name) && !f.Mixed;
                var box = new TextBox { Text = f.Mixed ? string.Empty : opacity ? PropertyFieldSpec.ToPercent(f.Value) : f.Value, IsReadOnly = readOnly };
                AutomationProperties.SetAutomationId(box, "Edt.Prop." + f.Name);
                AutomationProperties.SetName(box, name.Text);
                var original = box.Text;
                bool done = false;
                void Commit()
                {
                    if (done || readOnly || box.Text == original) return;
                    done = true;
                    string text = box.Text;
                    double lo = 0, hi = 0;
                    bool clamped = false;
                    if (opacity)
                    {
                        string? stored = PropertyFieldSpec.OpacityFromPercent(text);
                        if (stored is null) { RejectValue(box, original); done = false; return; }
                        string percent = PropertyFieldSpec.ToPercent(stored);
                        if (percent == original) { box.Text = percent; done = false; return; }
                        box.Text = percent;
                        text = stored;
                    }
                    else if (f.Type is PropertyFieldType.Int or PropertyFieldType.Number && !(f.Value.Length == 0 && text.Length == 0))
                    {
                        double? dmax = single is null ? f.Max : OpenThemeSchema.DynamicMax(single, f.Name) ?? f.Max;
                        lo = f.Min ?? double.MinValue;
                        hi = dmax ?? double.MaxValue;
                        string? clampedVal = PropertyFieldSpec.ClampText(text, f.Type == PropertyFieldType.Int, lo, hi);
                        if (clampedVal is null) { RejectValue(box, original); done = false; return; }
                        clamped = !string.Equals(clampedVal, text.Trim(), StringComparison.Ordinal);
                        text = clampedVal;
                        if (text == original) { box.Text = text; done = false; if (clamped) ShowClampMessage(lo, hi); return; }
                        box.Text = text;
                    }
                    if (!panel.SetValue(f.Name, text))
                    {
                        // T680: SetValue also returns false for silent cases; report only text that cannot be parsed.
                        var first = single ?? Doc.Selection.Ids.Select(Doc.Find).FirstOrDefault();
                        bool unparsable = f.Name != "id" && f.Type switch
                        {
                            PropertyFieldType.Bool => !bool.TryParse(text, out _),
                            PropertyFieldType.Text => text.Length < f.Min || text.Length > f.Max,
                            PropertyFieldType.Enum => OpenThemeSchema.ForKind(first?.Kind ?? "")?.FirstOrDefault(s => s.Name == f.Name)?.Values?.Contains(text) == false,
                            PropertyFieldType.Asset => text.Length == 0
                                ? !(f.Name is "still" or "font.fontAsset" || (f.Name == "source" && first is OpenVideoElement))
                                : !Doc.Model.Assets.ContainsKey(text),
                            _ => false,
                        };
                        if (unparsable) RejectValue(box, original); else box.Text = original;
                        done = false;
                        return;
                    }
                    RefreshAll();
                    if (clamped) ShowClampMessage(lo, hi);
                }
                if (!f.ReadOnly && f.Type == PropertyFieldType.Text) LiveEditBehavior.SetRange(box, "text");
                if (f.Name == "format") box.ToolTip = T("edt.prop.format.tip");
                box.KeyDown += (_, e) =>
                {
                    if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; }
                    else if (e.Key == System.Windows.Input.Key.Escape) { box.Text = original; e.Handled = true; }
                };
                box.LostKeyboardFocus += (_, _) => Commit();
                editor = box;
            }
            row.Children.Add(name);
            row.Children.Add(editor);
            PropsHost.Children.Add(row);
        }
        if (specRows is null || single is null)
        {
            static bool ShowWeatherField(OpenWeatherElement w, string name)
            {
                string m = w.DisplayMode ?? "text";
                if (m is "forecast3Row" or "forecast3Col")
                    return name is "title" or "x" or "y" or "visible" or "rotation" or "alpha"
                        or "displayMode" or "width" or "height" or "iconSet" or "iconSize" or "iconGap" or "iconColor" or "showPop"
                        or "font.family" or "font.size" or "font.bold" or "font.color";
                if (m is "icon" or "moonIcon")
                    return name is "title" or "x" or "y" or "visible" or "rotation" or "alpha"
                        or "displayMode" or "iconSet" or "iconSize" or "iconColor";
                if (m == "text")
                    return name is not ("iconSet" or "iconSize" or "iconPosition" or "iconTextAlign" or "iconGap" or "iconColor" or "showPop" or "height");
                if (m == "moonText")
                    return name is not ("iconSet" or "iconSize" or "iconPosition" or "iconTextAlign" or "iconGap" or "iconColor" or "showPop" or "height" or "fahrenheit");
                if (m == "moonBoth")
                    return name is not ("showPop" or "height" or "fahrenheit");
                return name is not ("showPop" or "height");
            }
            foreach (var field in panel.Fields.Where(x =>
                !(x.Name == "text" && single?.Binding is not null)
                && (single is not OpenWeatherElement wxEl || ShowWeatherField(wxEl, x.Name)))) AddField(field);
            if (single is not null) AddUnitRow(single);
            if (single is not null) foreach (var g in PropertyFieldSpec.Geometry(single)) AddSpecRow(g, single);
            return;
        }
        var common = new HashSet<string> { "title", "x", "y", "visible", "rotation", "alpha", "width", "height" };
        var all = panel.Fields;
        foreach (var field in all.Where(x => common.Contains(x.Name) && !(single is OpenNeedleElement && x.Name is "width" or "height"))) AddField(field);
        foreach (var g in PropertyFieldSpec.Geometry(single)) AddSpecRow(g, single);
        foreach (var r in specRows)
        {
            if (r.Id == "binding.max") continue; // shown directly inside the Data Binding section (BindingMaxPanel)
            if (single is OpenNeedleElement nd)
            {
                if (r.Id == "rectAspect" && nd.NeedleStyle != "floatingRect") continue;
                if (r.Id == "hubSize" && OpenTurzx.Core.Render.NeedleRenderer.IsFloatingStyle(nd.NeedleStyle)) continue;
                if (!nd.DialVisible && r.Id is "dialBgStyle" or "dialAlpha" or "dialBorderWidth" or "dialTickStyle" or "dialTickSize" or "dialUseThresholds") continue;
                if (nd.DialTickStyle == "none" && r.Id is "dialTickSize" or "dialUseThresholds") continue;
            }
            AddSpecRow(r, single);
        }
        if (single is OpenNeedleElement ndSrc && ndSrc.NeedleStyle == "custom")
        {
            var srcField = all.FirstOrDefault(x => x.Name == "source");
            if (srcField is not null) AddField(srcField);
        }
        foreach (var field in all.Where(x => x.Type == PropertyFieldType.Colour))
        {
            if (single is OpenNeedleElement ndCol)
            {
                if (!ndCol.DialVisible && field.Name is "dialColor" or "dialBorderColor" or "dialTickColor") continue;
                if (ndCol.DialTickStyle == "none" && field.Name == "dialTickColor") continue;
                if (ndCol.DialBorderWidth <= 0 && field.Name == "dialBorderColor") continue;
            }
            AddField(field);
            if (field.Name == "fillColor" && single is OpenBarElement or OpenRingElement)
            {
                OpenGradient? grad = single is OpenBarElement sb ? sb.Gradient : ((OpenRingElement)single).Gradient;
                if (grad is not null) AddShapeGradientRow(single, grad, panel.IsReadOnly);
            }
            if ((field.Name == "fillColor" && single is OpenBarElement or OpenRingElement)
                || (field.Name == "needleColor" && single is OpenNeedleElement))
            {
                OpenThresholds? th = single switch
                {
                    OpenBarElement tb => tb.Thresholds,
                    OpenRingElement tr => tr.Thresholds,
                    OpenNeedleElement tn => tn.Thresholds,
                    _ => null,
                };
                if (th is not null) AddShapeThresholdsRows(single, th, panel.IsReadOnly);
            }
        }
        AddUnitRow(single);
    }

    // A-115/A-122/A-125: unparsable number = status message, the box keeps the old value.
    private void RejectValue(TextBox box, string original)
    {
        box.Text = original;
        ShowMessage(T("set.error.bool"));
    }

    // T577: out-of-range clamp reports the safe range (E17 parity), formatted invariant.
    private void ShowClampMessage(double min, double max) =>
        ShowMessage(T("edt.msg.value.range")
            .Replace("{min}", min.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{max}", max.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));


    private void AddShapeThresholdsRows(OpenElement el, OpenThresholds th, bool readOnly)
    {
        void Commit(double warnAt, string warnCol, double critAt, string critCol)
        {
            if (readOnly) return;
            var nt = new OpenThresholds
            {
                WarnAt = Math.Clamp(warnAt, 0, 100),
                WarnColor = warnCol,
                CritAt = Math.Clamp(critAt, 0, 100),
                CritColor = critCol,
            };
            Doc.Execute(new SetPropertyCommand(el.Id, "thresholds", nt));
            RefreshAll();
        }

        void AddPctRow(string key, double current, Action<double> onSet)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            row.Children.Add(new TextBlock { Text = T(key), Width = PropLabelWidth, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
            var box = new TextBox { Text = current.ToString("0", System.Globalization.CultureInfo.InvariantCulture), IsReadOnly = readOnly };
            AutomationProperties.SetAutomationId(box, "Edt.Prop." + key["edt.prop.".Length..]);
            string orig = box.Text;
            void Save()
            {
                if (readOnly || box.Text == orig) return;
                if (double.TryParse(box.Text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                {
                    v = Math.Clamp(v, 0, 100);
                    orig = v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                    box.Text = orig;
                    onSet(v);
                }
                else box.Text = orig;
            }
            box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { Save(); e.Handled = true; } };
            box.LostKeyboardFocus += (_, _) => Save();
            row.Children.Add(box);
            PropsHost.Children.Add(row);
        }

        void AddColRow(string key, string current, Action<string> onSet)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var lbl = new TextBlock { Text = T(key), Width = PropLabelWidth, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var picker = new ColorPickerControl { IsEnabled = !readOnly };
            Shell.FontWeightManager.ApplyLastEffective(picker);
            if (ColorPickerControl.TryParse(current, out var c)) picker.Value = c;
            AutomationProperties.SetAutomationId(picker, "Edt.Prop." + key["edt.prop.".Length..]);
            string last = current;
            HookColourPicker(picker);
            picker.ValueChanged += (_, _) =>
            {
                var hex = ColorPickerControl.Hex(picker.Value);
                if (hex == last || !picker.IsLoaded || readOnly) return;
                last = hex;
                onSet(hex);
            };
            row.Children.Add(lbl);
            row.Children.Add(picker);
            PadCheckRow(row);
            PropsHost.Children.Add(row);
        }

        AddPctRow("edt.prop.thresholds.warnAt", th.WarnAt, v => Commit(v, th.WarnColor, th.CritAt, th.CritColor));
        AddColRow("edt.prop.thresholds.warnColor", th.WarnColor, c => Commit(th.WarnAt, c, th.CritAt, th.CritColor));
        AddPctRow("edt.prop.thresholds.critAt", th.CritAt, v => Commit(th.WarnAt, th.WarnColor, v, th.CritColor));
        AddColRow("edt.prop.thresholds.critColor", th.CritColor, c => Commit(th.WarnAt, th.WarnColor, th.CritAt, c));

        // 3-zone live preview strip
        string baseHex = el switch
        {
            OpenBarElement b => b.FillColor,
            OpenRingElement r => r.FillColor,
            OpenNeedleElement n => n.NeedleColor,
            _ => "#1E90FF",
        };
        Color cBase = ColorPickerControl.TryParse(baseHex, out var cb) ? cb : Colors.DodgerBlue;
        Color cWarn = ColorPickerControl.TryParse(th.WarnColor, out var cw) ? cw : Colors.Orange;
        Color cCrit = ColorPickerControl.TryParse(th.CritColor, out var cc) ? cc : Colors.IndianRed;
        double wStop = Math.Clamp(th.WarnAt / 100.0, 0.01, 0.98);
        double cStop = Math.Clamp(th.CritAt / 100.0, wStop + 0.01, 0.99);
        var stops = new GradientStopCollection
        {
            new GradientStop(cBase, 0.0), new GradientStop(cBase, wStop),
            new GradientStop(cWarn, wStop), new GradientStop(cWarn, cStop),
            new GradientStop(cCrit, cStop), new GradientStop(cCrit, 1.0),
        };
        var prevRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        prevRow.Children.Add(new TextBlock { Text = "", Width = PropLabelWidth });
        var bar = new Border { Height = 10, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Background = new LinearGradientBrush(stops, new Point(0, 0.5), new Point(1, 0.5)) };
        bar.SetResourceReference(Border.BorderBrushProperty, "Studio.Border");
        prevRow.Children.Add(bar);
        PropsHost.Children.Add(prevRow);
    }

    private void AddShapeGradientRow(OpenElement el, OpenGradient grad, bool readOnly)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        var label = new TextBlock { Text = T("edt.prop.gradient.to"), Width = PropLabelWidth, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var picker = new ColorPickerControl { IsEnabled = !readOnly };
        Shell.FontWeightManager.ApplyLastEffective(picker);
        if (ColorPickerControl.TryParse(grad.To, out var gc)) picker.Value = gc;
        AutomationProperties.SetAutomationId(picker, "Edt.Prop.gradient.to");
        AutomationProperties.SetName(picker, label.Text);
        var lastTo = grad.To;
        HookColourPicker(picker);
        picker.ValueChanged += (_, _) =>
        {
            var hex = ColorPickerControl.Hex(picker.Value);
            if (hex == lastTo || !picker.IsLoaded || readOnly) return;
            lastTo = hex;
            Doc.Execute(new SetPropertyCommand(el.Id, "gradient", new OpenGradient { To = hex, Direction = grad.Direction }));
            RefreshAll();
        };
        row.Children.Add(label);
        row.Children.Add(picker);
        PadCheckRow(row);
        PropsHost.Children.Add(row);

        // Live gradient preview strip (fillColor -> gradient.to)
        string fromHex = el is OpenBarElement b ? b.FillColor : ((OpenRingElement)el).FillColor;
        Color c1 = ColorPickerControl.TryParse(fromHex, out var p1) ? p1 : Colors.MediumPurple;
        Color c2 = ColorPickerControl.TryParse(grad.To, out var p2) ? p2 : Colors.DeepSkyBlue;
        var prevRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        prevRow.Children.Add(new TextBlock { Text = "", Width = PropLabelWidth });
        var bar = new Border
        {
            Height = 10,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = new LinearGradientBrush(c1, c2, new Point(0, 0.5), new Point(1, 0.5)),
        };
        bar.SetResourceReference(Border.BorderBrushProperty, "Studio.Border");
        prevRow.Children.Add(bar);
        PropsHost.Children.Add(prevRow);
    }

    // T56 (S15 6.2): a textual binding key offers show-unit; rebuilt on every refresh, so a binding change re-evaluates it.
    private void AddUnitRow(OpenElement el)
    {
        if (el.Kind is not ("label" or "datetime" or "weather") || el.Binding is not { } b
            || OpenTurzx.Core.Telemetry.TelemetryCatalogue.Resolve(b.Key)?.Type != OpenTurzx.Core.Telemetry.TelemetryValueType.Text) return;
        var cb = new CheckBox { IsChecked = b.ShowUnit };
        AutomationProperties.SetAutomationId(cb, "Edt.Prop.binding.showUnit");
        AutomationProperties.SetName(cb, PropText("binding.showUnit"));
        cb.Checked += (_, _) => { Doc.Execute(new SetPropertyCommand(el.Id, "binding.showUnit", true)); RefreshAll(); };
        cb.Unchecked += (_, _) => { Doc.Execute(new SetPropertyCommand(el.Id, "binding.showUnit", false)); RefreshAll(); };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(new TextBlock { Text = PropText("binding.showUnit"), Width = PropLabelWidth, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new Grid { Margin = new Thickness(CheckInset, 0, 0, 0), Children = { cb } });
        PadCheckRow(row);
        PropsHost.Children.Add(row);
    }

    // user decision 2026-12-27: check boxes start 2 px right of the input fields (T1125).
    private const double CheckInset = 16; // horizontally centers check box on the first character inside property TextBoxes

    // user decision 2026-12-27: check box rows have the same pitch as text input rows (T1105).
    // The margin is padded, not the row height, so box and label stay centred.
    private static void PadCheckRow(DockPanel row)
    {
        const double inputRowHeight = 35; // natural height of a property TextBox
        row.SizeChanged += (_, e) =>
        {
            double pad = Math.Max(0, (inputRowHeight - e.NewSize.Height) / 2);
            row.Margin = new Thickness(0, pad, 0, 4 + pad);
        };
    }

    // S15 6.2 control for one spec row: combo, check or int/number box with clamp; one undo step per commit.
    // T1086: items are translated texts, picked by index so only the raw value is written. Null current = nothing selected.
    private ComboBox EnumCombo(string property, IReadOnlyList<string> values, string? current, Action<string> write)
    {
        var raw = values.ToList();
        if (current is not null && !raw.Contains(current)) raw.Add(current); // foreign theme value: show it raw
        Func<string, string?> translate = key => Loc?.Get(key) is { } t && t != "[!" + key + "]" ? t : null;
        var combo = new ComboBox { ItemsSource = PropertyFieldSpec.EntriesFor(property, raw, translate) };
        combo.SelectedIndex = current is null ? -1 : raw.IndexOf(current);
        combo.SelectionChanged += (_, _) =>
        {
            int i = combo.SelectedIndex;
            if (i >= 0 && raw[i] != current) write(raw[i]);
        };
        return combo;
    }

    private void AddSpecRow(FieldRow r, OpenElement el)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        row.Children.Add(new TextBlock { Text = PropText(r.Id), Width = PropLabelWidth, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        bool textHeight = r.Id == "height" && el is OpenLabelElement or OpenDateTimeElement or OpenWeatherElement;
        Func<OpenElement, double> measured = e => { var b = ElementGeometry.Bounds(e, GeometryContext()); return b.Bottom - b.Top; };
        string current = textHeight ? ((int)Math.Round(measured(el))).ToString(System.Globalization.CultureInfo.InvariantCulture) : PropertyFieldSpec.Read(el, r);
        bool segPart = r.Id.StartsWith("segments.", StringComparison.Ordinal);
        void Run(string value)
        {
            var cmd = textHeight ? TransformController.ResizeTextToHeight(Doc, el.Id, int.Parse(value, System.Globalization.CultureInfo.InvariantCulture), measured) : PropertyFieldSpec.Command(el, r, value);
            if (cmd is not null && cmd.CanExecute(Doc)) Doc.Execute(cmd);
            RefreshAll();
        }
        FrameworkElement editor;
        if (r.Control == FieldControl.Check)
        {
            var cb = new CheckBox { IsChecked = current == "true" };
            cb.Click += (_, _) => Run(cb.IsChecked == true ? "true" : "false");
            editor = cb;
        }
        else if (r.Control == FieldControl.Combo)
        {
            editor = EnumCombo(r.Id, r.Entries!, current, Run);
        }
        else
        {
            bool opacity = PropertyFieldSpec.IsOpacity(r.Id);
            string displayCurrent = opacity ? PropertyFieldSpec.ToPercent(current) : current;
            var box = new TextBox { Text = displayCurrent, IsEnabled = !segPart || PropertyFieldSpec.SegmentsEnabled(el) };
            var original = displayCurrent;
            bool done = false;
            void Commit()
            {
                if (done || box.Text == original) return;
                done = true;
                if (opacity)
                {
                    string? stored = PropertyFieldSpec.OpacityFromPercent(box.Text);
                    if (stored is null) { RejectValue(box, original); done = false; return; }
                    string pct = PropertyFieldSpec.ToPercent(stored);
                    box.Text = pct;
                    if (pct == original) { done = false; return; }
                    Run(stored);
                    return;
                }
                var (min, max) = r.Range(el);
                string typed = box.Text.Trim();
                string? clamped = PropertyFieldSpec.ClampText(box.Text, r.Control == FieldControl.Int, min, max);
                if (clamped is null) { RejectValue(box, original); done = false; return; }
                bool outOfRange = !string.Equals(clamped, typed, StringComparison.Ordinal);
                box.Text = clamped;
                if (clamped == original) { done = false; if (outOfRange) ShowClampMessage(min, max); return; }
                Run(clamped);
                if (outOfRange) ShowClampMessage(min, max);
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter) { Commit(); e.Handled = true; }
                else if (e.Key == System.Windows.Input.Key.Escape) { box.Text = original; e.Handled = true; }
            };
            box.LostKeyboardFocus += (_, _) => Commit();
            editor = box;
        }
        AutomationProperties.SetAutomationId(editor, "Edt.Prop." + r.Id);
        AutomationProperties.SetName(editor, PropText(r.Id));
        // Check boxes sit in their own host so the box is at offset 0 of the control (stable rendering/hit areas).
        row.Children.Add(editor is CheckBox ? new Grid { Margin = new Thickness(CheckInset, 0, 0, 0), Children = { editor } } : editor);
        if (editor is CheckBox) PadCheckRow(row);
        PropsHost.Children.Add(row);
    }

    // Picker entry: shows the display name, keeps the neutral id as SelectedValue and tooltip (S15 6.9).
    private sealed class BindingItem(string id, string name)
    {
        public string Id { get; } = id;
        public string ToolTipText => Id;
        public override string ToString() => name;
        public override bool Equals(object? obj) => obj is BindingItem b ? b.Id == Id : obj is string s && s == Id;
        public override int GetHashCode() => Id.GetHashCode();
    }

    private static string? BindingKey(object? o) => o is BindingItem b ? b.Id : o as string;

    private sealed class SubItem(SubChoice choice)
    {
        public string Value { get; } = choice.Value;
        public string Display { get; } = choice.Display;
        public override string ToString() => Display;
    }

    internal static string SubItemValue(object item) => item is SubItem si ? si.Value : item.ToString() ?? "";

    private sealed class CategoryItem(string groupId, string displayName)
    {
        public string GroupId { get; } = groupId;
        public override string ToString() => displayName;
        public override bool Equals(object? obj) => obj is CategoryItem c ? c.GroupId == GroupId : obj is string s && s == GroupId;
        public override int GetHashCode() => GroupId.GetHashCode();
    }

    private void FillBindingBox()
    {
        bool prev = _refreshing;
        _refreshing = true;
        try
        {
            BindingCategoryBox.Items.Clear();
            BindingCategoryBox.SelectedValuePath = "GroupId";
            BindingBox.Items.Clear();
            BindingBox.SelectedValuePath = "Id";
            var one = Doc.Selection.Ids.Count == 1 ? Doc.Find(Doc.Selection.Ids[0]) : null;
            bool enabled = one is not null && !Doc.IsEffectivelyLocked(one.Id);
            BindingCategoryBox.IsEnabled = enabled;
            BindingBox.IsEnabled = enabled;
            if (one is null)
            {
                _bindingElementId = null;
                _selectedBindingCategory = null;
                FillSubBoxCore(null);
                FillBindingMaxCore(null, false);
                return;
            }

            if (_bindingElementId != one.Id)
            {
                _bindingElementId = one.Id;
                _selectedBindingCategory = null;
            }

            string? current = one.Binding?.Key;
            string? currentNeutral = current is null ? null : (TelemetryCatalogue.Resolve(current)?.NeutralId ?? current);
            var allRows = _picker.Rows(one.Kind, current);

            // Build distinct non-empty categories (only categories with available sensors on this HW).
            string noneLabel = Translated("edt.binding.none") ?? NoBinding;
            BindingCategoryBox.Items.Add(new CategoryItem(NoBinding, noneLabel));
            var catOrder = new List<string>();
            var catNames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in allRows)
            {
                if (!catNames.ContainsKey(r.Group))
                {
                    catOrder.Add(r.Group);
                    catNames[r.Group] = r.GroupName;
                }
            }
            foreach (var g in catOrder)
                BindingCategoryBox.Items.Add(new CategoryItem(g, catNames[g]));

            // Determine active category: user choice if valid, else category of currently bound key, else "none".
            string activeCat = NoBinding;
            if (_selectedBindingCategory is not null && (_selectedBindingCategory == NoBinding || catNames.ContainsKey(_selectedBindingCategory)))
            {
                activeCat = _selectedBindingCategory;
            }
            else if (currentNeutral is not null)
            {
                var match = allRows.FirstOrDefault(r => string.Equals(r.NeutralId, currentNeutral, StringComparison.Ordinal));
                activeCat = match?.Group ?? (catOrder.FirstOrDefault() ?? NoBinding);
            }
            _selectedBindingCategory = activeCat;
            BindingCategoryBox.SelectedItem = BindingCategoryBox.Items.OfType<CategoryItem>().FirstOrDefault(c => c.GroupId == activeCat);

            if (activeCat == NoBinding)
            {
                BindingBox.Items.Add(new BindingItem(NoBinding, noneLabel));
                BindingBox.SelectedIndex = 0;
                BindingBox.IsEnabled = false;
            }
            else
            {
                BindingBox.IsEnabled = enabled;
                var known = new HashSet<string>(StringComparer.Ordinal);
                foreach (var r in allRows.Where(r => r.Group == activeCat))
                {
                    BindingBox.Items.Add(new BindingItem(r.NeutralId, r.DisplayName));
                    known.Add(r.NeutralId);
                }
                if (current is not null && currentNeutral is not null && !known.Contains(currentNeutral)
                    && allRows.All(r => !string.Equals(r.NeutralId, currentNeutral, StringComparison.Ordinal)))
                {
                    BindingBox.Items.Add(new BindingItem(current, DataNames.Of(current)));
                }
                string? sel = currentNeutral ?? current;
                var selItem = sel is null ? null : BindingBox.Items.OfType<BindingItem>().FirstOrDefault(o => o.Id == sel);
                BindingBox.SelectedItem = selItem;
            }
            FillSubBoxCore(one);
            FillBindingMaxCore(one, enabled);
        }
        finally { _refreshing = prev; }
    }

    private string _bindingMaxOriginal = string.Empty;

    private void FillBindingMaxCore(OpenElement? one, bool enabled)
    {
        if (BindingMaxPanel is null || BindingMaxLabel is null || BindingMaxBox is null) return;
        bool show = one is OpenRingElement or OpenBarElement or OpenNeedleElement or OpenChartElement;
        BindingMaxPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show || one is null) return;

        string? unit = null;
        if (one.Binding is { Key.Length: > 0 } b)
        {
            var row = TelemetryCatalogue.Resolve(b.Key);
            unit = !string.IsNullOrWhiteSpace(b.Unit) ? b.Unit.Trim() : row?.Unit;
            unit = unit switch { "M" => "MHz", "G" => "GHz", "R" => "RPM", _ => unit };
        }
        string baseLbl = T("edt.prop.binding.max");
        string fullLbl = !string.IsNullOrWhiteSpace(unit) ? $"{baseLbl} ({unit})" : baseLbl;
        string tip = T("edt.prop.binding.max.tip");
        BindingMaxLabel.Text = fullLbl;
        BindingMaxLabel.ToolTip = tip;
        BindingMaxBox.ToolTip = tip;
        AutomationProperties.SetName(BindingMaxBox, fullLbl);
        BindingMaxBox.IsEnabled = enabled;
        double curMax = one.Binding?.Max is > 0 and var m ? m : 100;
        _bindingMaxOriginal = curMax.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        BindingMaxBox.Text = _bindingMaxOriginal;
    }

    private void CommitBindingMax()
    {
        if (_refreshing || Document is null || BindingMaxBox is null) return;
        var one = Doc.Selection.Ids.Count == 1 ? Doc.Find(Doc.Selection.Ids[0]) : null;
        if (one is not (OpenRingElement or OpenBarElement or OpenNeedleElement or OpenChartElement)) return;
        if (Doc.IsEffectivelyLocked(one.Id)) return;
        string typed = BindingMaxBox.Text.Trim();
        if (typed == _bindingMaxOriginal) return;
        string? clamped = PropertyFieldSpec.ClampText(typed, true, 1, int.MaxValue);
        if (clamped is null)
        {
            RejectValue(BindingMaxBox, _bindingMaxOriginal);
            return;
        }
        bool outOfRange = !string.Equals(clamped, typed, StringComparison.Ordinal);
        BindingMaxBox.Text = clamped;
        _bindingMaxOriginal = clamped;
        var row = new FieldRow("binding.max", FieldControl.Int, RangeOf: _ => (1, int.MaxValue));
        var cmd = PropertyFieldSpec.Command(one, row, clamped);
        if (cmd.CanExecute(Doc)) Doc.Execute(cmd);
        RefreshAll();
        if (outOfRange) ShowClampMessage(1, int.MaxValue);
    }

    private void OnBindingMaxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { CommitBindingMax(); e.Handled = true; }
        else if (e.Key == System.Windows.Input.Key.Escape && BindingMaxBox is not null) { BindingMaxBox.Text = _bindingMaxOriginal; e.Handled = true; }
    }

    private void OnBindingMaxLostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e) => CommitBindingMax();

    private void OnBindingCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Document is null) return;
        if (BindingCategoryBox.SelectedItem is not CategoryItem cat) return;
        _selectedBindingCategory = cat.GroupId;
        if (cat.GroupId == NoBinding)
        {
            if (Doc.Selection.Ids.FirstOrDefault() is { } id && _picker.Choose(Doc, id, NoBinding) is { } cmd)
                Doc.Execute(cmd);
            RefreshAll();
            return;
        }
        FillBindingBox();
    }

    private void FillSubBox()
    {
        if (_refreshing || Document is null) return;
        FillSubBoxCore(Doc.Selection.Ids.Count == 1 ? Doc.Find(Doc.Selection.Ids[0]) : null);
    }

    // Fills SubBox from the current element's binding key. disk.* keys get a sub picker; others hide it.
    // CEO override: empty Sub selects entry 0 visually but does NOT write (no invented undo step).
    private void FillSubBoxCore(OpenElement? one)
    {
        SubBox.Items.Clear();
        SubBox.SelectedValuePath = "Value";
        SubBox.IsEnabled = BindingBox.IsEnabled;
        _subValue = null;
        if (one is null || one.Binding is null)
        {
            SubLabel.Visibility = Visibility.Collapsed;
            SubBox.Visibility = Visibility.Collapsed;
            return;
        }
        string key = TelemetryCatalogue.Resolve(one.Binding.Key)?.NeutralId ?? one.Binding.Key;
        var choices = _picker.SubChoices(key, _diskNames, one.Binding.Sub);
        if (choices.Count == 0)
        {
            SubLabel.Visibility = Visibility.Collapsed;
            SubBox.Visibility = Visibility.Collapsed;
            return;
        }
        SubLabel.Visibility = Visibility.Visible;
        SubBox.Visibility = Visibility.Visible;
        SubBox.IsEnabled = BindingBox.IsEnabled;
        Label(SubLabel, key == "disk.volume.used" ? "edt.binding.sub.partition" : "edt.binding.sub.hdd", SubBox);
        foreach (var c in choices)
            SubBox.Items.Add(new SubItem(c));
        string sub = one.Binding.Sub?.Trim() ?? "";
        if (key == "disk.volume.used")
            sub = sub.TrimEnd(':').ToUpperInvariant();
        var match = SubBox.Items.OfType<SubItem>().FirstOrDefault(i => i.Value == sub);
        // CEO override: Sub empty -> select entry 0 visually, no ChooseSub/Execute (no undo step).
        SubBox.SelectedItem = match ?? SubBox.Items[0];
        // CEO override: when Sub was empty, _subValue stays null so OnSubChanged treats the visual entry-0 as a change.
        _subValue = match is null ? null : match.Value;
    }

    private void RefreshSide()
    {
        FillBindingBox();
        AssetsList.Items.Clear();
        foreach (var name in Doc.Model.Assets.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            AssetsList.Items.Add(name);
        }
        _items = _validator.Validate(Doc);
        ValidationList.Items.Clear();
        foreach (var item in _items)
        {
            ValidationList.Items.Add(item.Code + ": " + ValidationText.Translate(item.Code, item.Message, key => Translated("edt.vmsg." + key)));
        }
        ReportBox.Text = _pendingSaveError ?? string.Join(Environment.NewLine, _items.Select(i => SeverityText(i.Severity) + " " + i.Code));
        _recovery = _autosave.ListRecovery();
        RecoverButton.IsEnabled = _recovery.Count > 0;
        RestoreButton.IsEnabled = IsLibraryTheme ? LibraryHasRestoreCopy?.Invoke(_vm.ThemePath) == true
            : _vm.ThemePath.Length > 0 && _fs.Exists(SaveService.RestorePath(_vm.ThemePath));
    }

    // S15 P10: status bar texts (size, selection, zoom, cursor, hint, lang/settings/theme names).
    private void UpdateStatusStrip()
    {
        if (StatusStrip is null || Document is null) return;
        var ids = Doc.Selection.Ids;
        string sel = ids.Count == 0 ? T("edt.status.nosel")
            : ids.Count == 1 ? EditorViewModel.DisplayName(Doc, ids[0], T)
            : T("edt.status.multisel").Replace("{count}", ids.Count.ToString(), StringComparison.Ordinal);
        var c = Doc.Model.Canvas;
        StatusStrip.SetText(string.Format("{0} x {1} px", c.Width, c.Height), sel, (int)Math.Round(_view.Zoom * 100) + " %",
            _canvasInput.CursorText, T("edt.status.hint"), Loc?.ResolvedTag ?? string.Empty,
            T("edt.status.lang"), T("edt.status.settings"), T("edt.status.theme"));
    }

    private void UpdateState()
    {
        StateText.Text = T(_dirty.IsDirty ? "edt.status.dirty" : "edt.status.saved");
        AutomationProperties.SetName(StateText, StateText.Text);
        FitStatusExtras();
    }

    private void OnLayerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Document is null) return;
        var ids = LayersList.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag as string).Where(id => !string.IsNullOrEmpty(id)).Cast<string>().ToList();
        Doc.Selection.SetIds(ids);
        RefreshAll();
    }

    private void OnBindingChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Document is null || BindingKey(BindingBox.SelectedItem) is not { } key) return;
        if (Doc.Selection.Ids.FirstOrDefault() is { } id && _picker.Choose(Doc, id, key) is { } cmd)
        {
            Doc.Execute(cmd);
        }
        RefreshAll();
    }

    private void OnSubChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Document is null) return;
        if (SubBox.SelectedItem is not SubItem item) return;
        if (item.Value == _subValue) return; // no-op: selection already matches stored Sub
        // A fill selects into a cleared box (nothing removed) and must not write; a user pick replaces the shown entry.
        if (e.RemovedItems.Count == 0) return;
        var one = Doc.Selection.Ids.Count == 1 ? Doc.Find(Doc.Selection.Ids[0]) : null;
        if (one is null) return;
        if (Doc.Selection.Ids.FirstOrDefault() is { } id && _picker.ChooseSub(Doc, id, item.Value) is { } cmd)
        {
            Doc.Execute(cmd);
        }
        RefreshAll();
    }

    private void OnValidationSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || ValidationList.SelectedIndex is var i && (i < 0 || i >= _items.Count)) return;
        if (_validator.SelectFor(Doc, _items[ValidationList.SelectedIndex])) RefreshAll();
    }

    // T51d: the NEW-only status extras yield first so the old status items keep their widths at the min window width.
    private void OnStatusRowSizeChanged(object sender, SizeChangedEventArgs e) => FitStatusExtras();

    private void FitStatusExtras()
    {
        if (StatusRow == null || StatusRow.ActualWidth <= 0) return;
        ZoomLabel.Visibility = ZoomSlider.Visibility = Visibility.Visible;
        StateText.Visibility = RecoverButton.Visibility = RestoreButton.Visibility = Visibility.Visible;
        ZoomSlider.Width = 200;
        StateText.Margin = new Thickness(16, 0, 0, 0);
        RecoverButton.Margin = new Thickness(8, 0, 0, 0);
        RecoverButton.Padding = new Thickness(8, 0, 8, 0);
        RestoreButton.Margin = new Thickness(8, 0, 0, 0);
        RestoreButton.Padding = new Thickness(8, 0, 8, 0);
        double Nat(FrameworkElement f) { f.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); return f.DesiredSize.Width; }
        // T803: the strip needs its fixed columns plus the button stack, which is more than its MinWidth.
        var buttons = (FrameworkElement)((FrameworkElement)((FrameworkElement)StatusStrip.FindName("LangButton")).Parent).Parent;
        double need = ((Grid)buttons.Parent).ColumnDefinitions.Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.MinWidth) + Nat(buttons);
        double budget = StatusRow.ActualWidth - 20 - Math.Max(StatusStrip.MinWidth, need); // 20 = row padding 16+4
        double label = Nat(ZoomLabel), state = Nat(StateText), recover = Nat(RecoverButton), restore = Nat(RestoreButton);
        double full = label + 200 + state + recover + restore;
        if (budget >= full) return;
        double rest = state + recover + restore;
        if (budget - rest >= label + 60) { ZoomSlider.Width = budget - rest - label; return; }  // slider shrinks
        ZoomLabel.Visibility = ZoomSlider.Visibility = Visibility.Collapsed;                   // slider collapses (zoom stays in toolbar)
        if (budget >= rest) return;
        StateText.Margin = new Thickness(8, 0, 0, 0);                                           // compact
        RecoverButton.Margin = new Thickness(4, 0, 0, 0);
        RecoverButton.Padding = new Thickness(4, 0, 4, 0);
        RestoreButton.Margin = new Thickness(4, 0, 0, 0);
        RestoreButton.Padding = new Thickness(4, 0, 4, 0);
        // T669: Restore yields first.
        if (budget < Nat(StateText) + Nat(RecoverButton) + Nat(RestoreButton)) RestoreButton.Visibility = Visibility.Collapsed;
        if (budget >= Nat(StateText) + Nat(RecoverButton) + Nat(RestoreButton)) return;
        StateText.Visibility = Visibility.Collapsed;
        if (budget < Nat(RecoverButton)) RecoverButton.Visibility = Visibility.Collapsed;
    }

    private void OnZoomChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized) return;
        if (!_fitting) _autoFit = false;
        UpdateScrollBars();
        _canvasInput.Zoom = ZoomSlider.Value / 100.0; // always synced, incl. auto-fit (C5)
        _view.SetZoomPercent((int)ZoomSlider.Value);
        UpdateStatusStrip();
        if (_bitmap is not null)
        {
            CanvasImage.Width = _bitmap.PixelWidth * _view.Zoom;
            CanvasImage.Height = _bitmap.PixelHeight * _view.Zoom;
            RefreshPlaceholders();
            RefreshSelectionOverlay();
        }
    }

    private void OnScrubChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsInitialized || Document is null) return;
        _scrub.Set(DateTime.Today.AddMinutes((int)ScrubSlider.Value));
        RefreshCanvas();
    }

    private void OnRecoverClick(object sender, RoutedEventArgs e)
    {
        if (_recovery.Count == 0) return;
        var entry = _recovery[^1];
        if (_autosave.Restore(entry) is not { } doc) { OnVmMessage("edt.msg.openfail", ("file", entry.Path)); return; }
        doc.History.MarkUnsaved();
        if (!ConfirmUnsaved(keepRecoveryCopies: true)) return; // only the restored copy may go
        DocumentRequested?.Invoke(doc, null);
        _autosave.DiscardEntry(entry);
        RefreshAll();
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmUnsaved()) return;
        if (IsLibraryTheme) RestoreLibraryTheme();
        else _vm.Restore();
    }

    // T801: the hook writes the copy back into the library folder; the theme reopens under the same id.
    private void RestoreLibraryTheme()
    {
        var (model, error) = LibraryRestore!(_vm.ThemePath);
        if (error is not null)
        {
            _pendingSaveError = error;
            StatusStrip.SetMessage(error);
            ReportBox.Text = error;
            return;
        }
        if (model is null)
        {
            OnVmMessage("edt.msg.openfail", ("file", _vm.ThemePath));
            return;
        }
        _autosave.Discard(_recoveryKey);
        // Same pad as OnThemeRestored.
        if (model.Background.Length == 7 && model.Background[0] == '#') model.Background = "#FF" + model.Background[1..];
        DocumentRequested?.Invoke(new EditorDocument(model, new SystemEditorClock()), _vm.ThemePath);
        CloseReplaced();
    }

    private void OnThemeRestored(string path)
    {
        OpenThemeDocument model;
        try
        {
            using var fs = File.OpenRead(path);
            model = OpenThemeLoader.Load(fs);
        }
        catch (Exception)
        {
            OnVmMessage("edt.msg.openfail", ("file", System.IO.Path.GetFileName(path)));
            return;
        }
        // Same pad as ImportOtheme: Save/Export need #AARRGGBB.
        if (model.Background.Length == 7 && model.Background[0] == '#') model.Background = "#FF" + model.Background[1..];
        DocumentRequested?.Invoke(new EditorDocument(model, new SystemEditorClock()), path);
        CloseReplaced();
    }

    // T723: a new theme suggests a name that is free in the library; a saved one keeps its own.
    internal string SuggestedSaveName() =>
        _vm.ThemePath.Length == 0 ? LibraryFreeName?.Invoke(Doc.Model.Name) ?? Doc.Model.Name : Doc.Model.Name;

    private string? PickSavePath()
    {
        if (SavePathOverride is { } ov) return ov();
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "OpenTURZX theme (*.openturzx)|*.openturzx", FileName = SuggestedSaveName() };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    private void Save(bool saveAs)
    {
        saveAs |= _vm.ThemePath.Length == 0;
        if (saveAs || (_path is null && _vm.ThemePath.Length == 0))
        {
            if (PickSavePath() is not { } chosen) return;
            _path = chosen;
            _addToLibrary |= _vm.ThemePath.Length == 0;
        }
        if (saveAs) { _restoreCopyWarning = null; PreviewRefresh?.Invoke(Doc.Model); } // SaveTheme does both itself
        var previousPath = _vm.ThemePath;
        if (saveAs ? _vm.SaveAs(_path!) : SaveTheme())
        {
            // T882: Save As under another path is a new library entry; the first one stays.
            if (saveAs && !string.Equals(previousPath, _vm.ThemePath, StringComparison.OrdinalIgnoreCase)) _libraryId = null;
            if (saveAs) _autosave.Discard(_recoveryKey);
            if (!saveAs || SyncLibrary()) MarkSavedClean();
        }
        RefreshAll();
    }

    // Any file may be picked (the importer rejects a wrong one); start in the library folder of this canvas size, else the library, else temp.
    internal Microsoft.Win32.OpenFileDialog CreateImportDialog()
    {
        var root = OpenTurzx.App.Shell.LibraryPaths.Resolve(SettingsStore);
        var canvas = Doc.Model.Canvas;
        var sized = System.IO.Path.Combine(root, OpenTurzx.Core.Library.ThemeLibrary.ResolutionFolderName(canvas.Width, canvas.Height));
        const string types = "theme.json;*.openturzx;*.otheme;*.zip;*.turtheme";
        return new Microsoft.Win32.OpenFileDialog
        {
            Filter = types + "|" + types + "|" + T("fonts.filter.all") + " (*.*)|*.*",
            InitialDirectory = System.IO.Directory.Exists(sized) ? sized : System.IO.Directory.Exists(root) ? root : System.IO.Path.GetTempPath(),
        };
    }

    private void ImportTur()
    {
        string? path;
        if (OpenPathOverride is { } ov) path = ov();
        else
        {
            var dlg = CreateImportDialog();
            path = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (path is null) return;
        if (System.IO.Path.GetFileName(path).Equals("theme.json", System.StringComparison.OrdinalIgnoreCase))
        {
            OpenThemeJson(path);
            return;
        }
        string importExt = System.IO.Path.GetExtension(path);
        if (importExt.Equals(".openturzx", System.StringComparison.OrdinalIgnoreCase)
            || importExt.Equals(".otheme", System.StringComparison.OrdinalIgnoreCase)
            || importExt.Equals(".zip", System.StringComparison.OrdinalIgnoreCase))
        {
            ImportOtheme(path);
            return;
        }
        var result = new ImportService(_fs, new SystemEditorClock()).Import(path);
        ReportBox.Text = result.Report.Status.ToString();
        if (result.Document is null)
        {
            OnVmMessage("edt.msg.openfail", ("file", System.IO.Path.GetFileName(path)));
        }
        else if (result.Document is { } doc && ConfirmUnsaved())
        {
            doc.Model.Name = System.IO.Path.GetFileNameWithoutExtension(path);
            ReplaceRequested?.Invoke(doc, T("edt.msg.opened").Replace("{file}", System.IO.Path.GetFileNameWithoutExtension(path)).Replace("{count}", doc.Elements.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)));
            CloseReplaced();
        }
    }

    // A theme folder's theme.json: a library theme opens as itself, any other folder as a new unsaved theme.
    private void OpenThemeJson(string path)
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!;
        OpenThemeDocument model;
        try
        {
            if (LibraryThemeId(folder) is { } id)
            {
                LibraryThemeRequested?.Invoke(id);
                return;
            }
            if (IsTooLargeToLoad(folder))
            {
                OnVmMessage("edt.msg.openfail", ("file", System.IO.Path.GetFileName(path)));
                return;
            }
            model = OpenThemeLoader.LoadFolder(folder);
        }
        catch (Exception ex) when (ex is OpenThemeLoadException or IOException or UnauthorizedAccessException)
        {
            OnVmMessage("edt.msg.openfail", ("file", System.IO.Path.GetFileName(path)));
            return;
        }
        OpenAsNewTheme(model, System.IO.Path.GetFileName(folder));
    }

    // LoadFolder reads every file of the folder into memory, and a theme.json may lie in any folder (e.g. Downloads).
    private static bool IsTooLargeToLoad(string folder)
    {
        const long MaxBytes = 256L * 1024 * 1024;
        long total = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            if ((total += file.Length) > MaxBytes) return true;
        return false;
    }

    // The folder name as it is on disk (the opener compares ids exactly); null = not a library theme.
    private string? LibraryThemeId(string folder)
    {
        if (LibrarySave is null || System.IO.Path.GetDirectoryName(folder) is not { } parent || !System.IO.Directory.Exists(folder)) return null;
        var id = System.IO.Path.GetFileName(System.IO.Directory.GetDirectories(parent, System.IO.Path.GetFileName(folder)).Single());
        var root = OpenTurzx.App.Shell.LibraryPaths.Resolve(SettingsStore);
        var resolved = System.IO.Path.GetFullPath(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(root, id));
        return string.Equals(folder, resolved, System.StringComparison.OrdinalIgnoreCase) ? id : null;
    }

    private void ImportOtheme(string path)
    {
        OpenThemeDocument model;
        try
        {
            using var fs = File.OpenRead(path);
            model = OpenThemeLoader.Load(fs);
        }
        catch (Exception)
        {
            OnVmMessage("edt.msg.openfail", ("file", System.IO.Path.GetFileName(path)));
            return;
        }
        OpenAsNewTheme(model, System.IO.Path.GetFileNameWithoutExtension(path));
    }

    private void OpenAsNewTheme(OpenThemeDocument model, string label)
    {
        // Same pad as ImportService: Save/Export need #AARRGGBB.
        if (model.Background.Length == 7 && model.Background[0] == '#') model.Background = "#FF" + model.Background[1..];
        var doc = new EditorDocument(model, new SystemEditorClock());
        if (string.IsNullOrWhiteSpace(doc.Model.Name)) doc.Model.Name = label;
        if (ConfirmUnsaved())
        {
            ReplaceRequested?.Invoke(doc, T("edt.msg.opened").Replace("{file}", label).Replace("{count}", doc.Elements.Count.ToString(System.Globalization.CultureInfo.CurrentCulture)));
            CloseReplaced();
        }
    }

    // A disabled window has a modal dialog over it (WPF, common file dialog or message box).
    public bool HasModalDialogOpen()
    {
        var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        return handle != IntPtr.Zero && !IsWindowEnabled(handle);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hWnd);

    // ShowActivated is false only for off-screen test windows, which must never take focus.
    internal void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (ShowActivated) Activate();
    }

    // The replacement window is already open: close without a second prompt or recovery snapshot.
    internal void CloseReplaced()
    {
        _forceClose = true;
        Close();
    }

    private void ExportTur()
    {
        var export = new ExportService(_fs);
        var dry = export.DryRun(Doc, new ExportOptions());
        if (dry.Losses.Count > 0)
        {
            string body = FormatExportLosses(dry.Losses);
            bool proceed;
            if (ExportLossConfirmOverride is { } confirmOv)
            {
                proceed = confirmOv(body);
            }
            else if (ExportPathOverride is not null && !IsVisible)
            {
                proceed = true;
            }
            else
            {
                var confirm = OpenTurzx.App.Dialogs.DialogWindow.CreateConfirm(
                    T("edt.dlg.exportloss.title"), body, Loc!, OpenTurzx.App.Shell.ThemeMode.Light);
                confirm.Owner = this;
                proceed = confirm.ShowDialog() == true;
            }
            if (!proceed) return;
        }
        string? path;
        if (ExportPathOverride is { } ov) path = ov();
        else
        {
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "TURZX (*.turtheme)|*.turtheme" };
            path = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (path is null) return;
        var result = export.Export(dry, path, true);
        if (!result.Written && result.Error is { } error)
        {
            OnVmMessage("edt.msg.exportfail", ("file", System.IO.Path.GetFileName(path)), ("error", error));
            ReportBox.Text = error;
            return;
        }
        ReportBox.Text = dry.Status + (result.Written ? " " + result.Path : string.Empty);
    }

    private string FormatExportLosses(IReadOnlyList<OpenTurzx.Core.Conversion.ConvertDiagnostic> losses)
    {
        var grouped = losses
            .GroupBy(l => l.Code, StringComparer.Ordinal)
            .Select(g => (Code: g.Key, Count: g.Count()))
            .ToList();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(T("edt.dlg.exportloss.intro"));
        sb.AppendLine();
        const int maxLines = 6;
        int shown = Math.Min(grouped.Count, maxLines);
        for (int i = 0; i < shown; i++)
        {
            var (code, count) = grouped[i];
            string label = code switch
            {
                "W-LOSS-LAYERS" => T("edt.dlg.exportloss.layers"),
                "W-LOSS-THRESHOLDS" => T("edt.dlg.exportloss.thresholds"),
                "W-LOSS-NEEDLE" => T("edt.dlg.exportloss.needle"),
                "W-LOSS-WEATHER-MODE" => T("edt.dlg.exportloss.weathermode"),
                "W-LOSS-WEATHER-OPT" => T("edt.dlg.exportloss.weatheropt"),
                _ => code,
            };
            sb.Append(" • ").Append(label);
            if (count > 1) sb.Append(" (").Append(count).Append("×)");
            sb.AppendLine();
        }
        if (grouped.Count > maxLines)
        {
            int rest = grouped.Count - maxLines;
            sb.Append(" • ").AppendLine(T("edt.dlg.exportloss.more").Replace("{count}", rest.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }
        sb.AppendLine();
        sb.Append(T("edt.dlg.exportloss.ask"));
        return sb.ToString();
    }

    // T197 seams: picker, video tool host and converted-output root (null = real dialog / ProcessVideoToolHost / temp).
    internal Func<string?>? AddAssetPathOverride { get; set; }
    internal IVideoToolHost? VideoToolHostOverride { get; set; }
    internal string? VideoOutputDirectoryOverride { get; set; }
    internal Func<string?>? PickBackgroundVideoOverride { get; set; }
    // T617: replaces the VideoAdjustDialog (null = show it); returns the chosen transform or null on cancel/close.
    internal Func<BitmapSource, int, int, VideoTransform?>? VideoAdjustOverride { get; set; }

    // T263a test seams: progress sink (null = none), dialog factory (null = new VideoProgressWindow()), and dialog show override.
    internal IProgress<double>? ProgressSink { get; set; }
    internal Action<VideoProgressWindow>? VideoProgressDialogFactory { get; set; }
    internal Func<Window, bool?>? ShowProgressDialog { get; set; }

    private ProcessVideoToolHost? _importHost;

    // Per import: covers a cancel before the worker has created _importHost; after that CancelSession also stops every later Run.
    private volatile bool _importCancelled;

    private void CancelVideoImport()
    {
        _importCancelled = true;
        _importHost?.CancelSession();
    }

    // Result from the worker thread: success = (name, bytes), cancel = silent, failure = error to report on UI thread.
    private readonly struct WorkerResult
    {
        public readonly (string Name, byte[] Bytes, string? Still, byte[]? StillBytes)? Success;
        public readonly string? ErrorName;
        public readonly string? ErrorText;
        public bool IsCancel { get; }
        public WorkerResult((string Name, byte[] Bytes, string? Still, byte[]? StillBytes)? success) => Success = success;
        public WorkerResult(string errorName, string errorText) { ErrorName = errorName; ErrorText = errorText; }
        private WorkerResult(bool cancel) { IsCancel = cancel; }
        public static WorkerResult Cancelled => new(true);
    }

    private void AddPickedVideo()
    {
        string? path;
        if (AddAssetPathOverride is { } ov) path = ov();
        else
        {
            var dlg = new Microsoft.Win32.OpenFileDialog();
            path = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (path is null) return;
        if (RunVideoAdjust(path) is not { } turn) return;
        if (ImportVideoWithProgress(path, turn) is not var (name, bytes, _, _)) return;
        // A different file under an existing asset name gets its own name; identical bytes are reused.
        var (stem, ext) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        for (int n = 2; Doc.Model.Assets.TryGetValue(name, out var old) && !old.AsSpan().SequenceEqual(bytes); n++) name = $"{stem}-{n}{ext}";
        _vm.AddVideo(name, bytes);
        RefreshAll();
    }

    private void AddAsset()
    {
        string? path;
        if (AddAssetPathOverride is { } ov) path = ov();
        else
        {
            var dlg = new Microsoft.Win32.OpenFileDialog();
            path = dlg.ShowDialog(this) == true ? dlg.FileName : null;
        }
        if (path is null) return;
        if (RunVideoAdjust(path) is not { } turn) return;
        if (ImportVideoWithProgress(path, turn) is not var (name, bytes, _, _)) return;
        var result = _assets.Import(name, bytes);
        RefreshAll(); // first: it rewrites ReportBox with the validation list
        ReportBox.Text = result.Error ?? result.Notice ?? result.Status.ToString();
        if (result.Error is not null) OnVmMessage("edt.msg.imgfail", ("file", name), ("error", result.Error));
    }

    // T263a: Runs the import on a background task behind the modal VideoProgressWindow; returns (name, bytes) or null.
    // T875: extractStill also returns a frame-0 PNG of the converted file; a file that is not a video is then an error, not a raw asset.
    private (string Name, byte[] Bytes, string? Still, byte[]? StillBytes)? ImportVideoWithProgress(string path, VideoTransform? transform, bool extractStill = false)
    {
        int snapshotW = Doc.Model.Canvas.Width;
        int snapshotH = Doc.Model.Canvas.Height;
        _importCancelled = false;
        var dlg = new VideoProgressWindow();
        VideoProgressDialogFactory?.Invoke(dlg);
        dlg.Owner = this;
        dlg.CancelRequested += (_, _) => CancelVideoImport();
        // T726: while the worker runs, prevent the dialog from closing on Esc/Cancel/X; Close() from ContinueWith will close it after the worker exits.
        var task = Task.Run(() => RunImportOnWorker(path, snapshotW, snapshotH, transform, extractStill, new Progress<double>(p => dlg.Dispatcher.BeginInvoke(new Action(() => dlg.SetPercent(p))))));
        System.ComponentModel.CancelEventHandler? preventClose = null;
        preventClose = (_, e) =>
        {
            if (!task.IsCompleted)
            {
                e.Cancel = true;
                CancelVideoImport();
            }
        };
        dlg.Closing += preventClose;
        task.ContinueWith(_ =>
        {
            dlg.Dispatcher.BeginInvoke(new Action(() =>
            {
                dlg.Closing -= preventClose;
                dlg.Close();
            }));
        });
        if (ShowProgressDialog is { } showFn) showFn(dlg);
        else dlg.ShowDialog();
        var result = task.Result;
        if (result.IsCancel) return null;
        if (result.ErrorName is not null)
        {
            ReportVideoError(result.ErrorName, result.ErrorText!);
            return null;
        }
        return result.Success;
    }

    // T617: adjust dialog on a still of the picked video. null = abort (cancelled, or the still failure was reported).
    private VideoTransform? RunVideoAdjust(string path)
    {
        var (w, h) = (Doc.Model.Canvas.Width, Doc.Model.Canvas.Height);
        var runDir = Path.Combine(VideoOutputDirectoryOverride ?? Path.Combine(Path.GetTempPath(), "OpenTurzx", "video"), Guid.NewGuid().ToString("N"));
        // Not a video, or a name the import rejects: no dialog, the import handles the file as before.
        if (VideoImportPlanner.Plan(path, 0, 0, w, h, DateTime.Now, runDir).Kind != VideoImportKind.Convert) return new VideoTransform();
        _importCancelled = false;
        // T740: same modal progress + Closing guard as the import (T726), so the UI keeps pumping while ffmpeg runs.
        var progress = new VideoProgressWindow { Owner = this };
        progress.CancelRequested += (_, _) => CancelVideoImport();
        var task = Task.Run(() => ExtractStillOnWorker(path, w, h, runDir));
        System.ComponentModel.CancelEventHandler preventClose = (_, e) =>
        {
            if (!task.IsCompleted)
            {
                e.Cancel = true;
                CancelVideoImport();
            }
        };
        progress.Closing += preventClose;
        task.ContinueWith(_ =>
        {
            progress.Dispatcher.BeginInvoke(new Action(() =>
            {
                progress.Closing -= preventClose;
                progress.Close();
            }));
        });
        if (ShowProgressDialog is { } showFn) showFn(progress);
        else progress.ShowDialog();
        BitmapSource? src;
        string? error;
        try
        {
            (src, error) = task.Result;
        }
        finally
        {
            DeleteVideoRunDirectory(runDir);
        }
        if (_importCancelled) return null;
        if (src is null)
        {
            ReportVideoError(Path.GetFileName(path), error!);
            return null;
        }
        if (VideoAdjustOverride is not null) return VideoAdjustOverride(src, w, h);
        var dlg = new VideoAdjustDialog(src, w, h) { Owner = this };
        dlg.ShowDialog();
        return VideoAdjustOutcome(dlg.Result, dlg.Transform);
    }

    // T741: the dialog outcome mapping (Cancel/Close -> null, OK -> the picked transform).
    internal static VideoTransform? VideoAdjustOutcome(bool? result, VideoTransform? transform) =>
        result == true ? transform : null;

    // T740: worker-thread body of the pre-dialog still; no UI access.
    private (BitmapSource? Still, string? Error) ExtractStillOnWorker(string path, int canvasW, int canvasH, string runDir)
    {
        var host = VideoToolHostOverride ?? new ProcessVideoToolHost();
        _importHost = host as ProcessVideoToolHost;
        try
        {
            var still = new VideoImportRunner(host, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"))
                .ExtractStill(path, Path.Combine(runDir, "still.png"));
            var src = still.Success ? DecodeImage(File.ReadAllBytes(still.OutputPath!)) : null;
            return src is null ? (null, T("dev.sub.err.video")) : (src, null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("ExtractStillOnWorker: " + canvasW + "x" + canvasH + " " + ex);
            return (null, T("dev.sub.err.video"));
        }
        finally
        {
            _importHost = null;
        }
    }

    // Worker-thread body: builds host, wires progress, calls VideoImportRunner.Import.
    private WorkerResult RunImportOnWorker(string path, int canvasW, int canvasH, VideoTransform? transform, bool extractStill, Progress<double> dialogProgress)
    {
        var host = new ProcessVideoToolHost();
        var progress = ProgressSink ?? dialogProgress;
        host.Progress = progress;
        if (VideoToolHostOverride is { } ov) ov.Progress = progress;
        _importHost = host;
        var name = Path.GetFileName(path);
        var runDir = Path.Combine(VideoOutputDirectoryOverride ?? Path.Combine(Path.GetTempPath(), "OpenTurzx", "video"), Guid.NewGuid().ToString("N"));
        try
        {
            if (_importCancelled) return WorkerResult.Cancelled;
            var runner = VideoToolHostOverride is not null
                ? new VideoImportRunner(VideoToolHostOverride, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"))
                : new VideoImportRunner(host, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));
            var run = runner.Import(path, canvasW, canvasH, DateTime.Now, runDir, transform);
            if (_importCancelled) return WorkerResult.Cancelled;
            if (run.Success)
            {
                var videoBytes = File.ReadAllBytes(run.FinalPath!);
                if (!extractStill) return new WorkerResult((run.TargetFileName!, videoBytes, null, null));
                var still = runner.ExtractStill(run.FinalPath!, Path.Combine(runDir, "still.png"));
                if (_importCancelled) return WorkerResult.Cancelled;
                if (!still.Success) return new WorkerResult(name, T("dev.sub.err.video"));
                return new WorkerResult((run.TargetFileName!, videoBytes,
                    Path.GetFileNameWithoutExtension(run.TargetFileName!) + ".still.png", File.ReadAllBytes(still.OutputPath!)));
            }
            if (!extractStill && run.Error is VideoImportRunError.NotVideo)
                return new WorkerResult((name, File.ReadAllBytes(path), null, null));
            var error = T(run.Error == VideoImportRunError.InvalidName ? "dev.sub.err.name" : "dev.sub.err.video");
            if (run.Error is VideoImportRunError.ResolutionMismatch or VideoImportRunError.ResultProbeFailed)
                error += ": " + canvasW + "x" + canvasH;
            return new WorkerResult(name, error);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("RunImportOnWorker: " + ex);
            return new WorkerResult(name, T("dev.sub.err.video"));
        }
        finally
        {
            _importHost = null;
            DeleteVideoRunDirectory(runDir);
        }
    }

    private void ReportVideoError(string name, string error)
    {
        ReportBox.Text = error;
        OnVmMessage("edt.msg.imgfail", ("file", name), ("error", error));
    }

    private static void DeleteVideoRunDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (IOException)
        {
            // Best effort: the converted intermediate lives in the temp folder only.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, see above.
        }
    }

    // T45b: a dirty editor asks Save and apply / Save / Close without changes / Stay; the seam replaces the real dialog in tests.
    internal Func<int>? UnsavedChoiceOverride { get; set; }

    internal void AutosaveTick(bool force = false)
    {
        // T1597: an unapplied colour never reaches the safety copy, also while its popup is hidden.
        if (Document is null || Document.History.IsPreviewing) return;
        _autosave.Tick(_recoveryKey, Document, _dirty.IsDirty, force);
        if (_autosave.WriteError is { } error)
        {
            // Log only the first failure of a row.
            if (_autosaveWarning is null) AppLog?.Write(OpenTurzx.Core.Logging.LogLevel.Warn, "autosave", "Safety copy could not be saved: " + error);
            _autosaveWarning = T("edt.msg.autosavefail");
            StatusStrip.SetMessage(_autosaveWarning);
        }
        else if (_autosaveWarning is not null)
        {
            if (StatusStrip.MessageText.Text == _autosaveWarning) StatusStrip.SetMessage("");
            _autosaveWarning = null;
        }
    }

    // App-exit path: never prompts; a dirty document gets an immediate recovery snapshot first.
    public void ForceClose()
    {
        _forceClose = true;
        OpenColourPicker?.Cancel(); // before the dirty check and the safety copy
        if (Document is not null && _dirty.IsDirty) AutosaveTick(force: true);
        Close();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        OpenColourPicker?.Cancel(); // before the dirty check
        if (_forceClose || Document is null || !_dirty.IsDirty) return;
        e.Cancel = !ConfirmUnsaved();
    }

    private bool _requestCloseOpen;
    internal Func<Window, bool>? FlashWindowOverride { get; set; }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    private void FlashWindow()
    {
        if (FlashWindowOverride is { } fn) { fn(this); return; }
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var info = new FLASHWINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<FLASHWINFO>(), hwnd = hwnd, dwFlags = 3 | 12, uCount = 3, dwTimeout = 0 };
        FlashWindowEx(ref info);
    }

    /// <summary>Restores and asks to save/apply/discard if dirty; flashes if a dialog is already open. false = stay/cancel/failed.</summary>
    internal bool RequestClose()
    {
        if (_closed) return true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        BringToFront();
        if (_requestCloseOpen || HasModalDialogOpen())
        {
            FlashWindow();
            return false;
        }
        OpenColourPicker?.Cancel();
        if (!_dirty.IsDirty)
        {
            Close();
            return true;
        }
        _requestCloseOpen = true;
        try
        {
            if (!ConfirmUnsaved()) return false;
            _forceClose = true;
            Close();
            return true;
        }
        finally
        {
            _requestCloseOpen = false;
        }
    }

    /// <summary>true = ok to continue (clean, saved, applied or discarded); false = stayed or save failed.</summary>
    internal bool ConfirmUnsaved() => ConfirmUnsaved(keepRecoveryCopies: false);

    /// <summary>As <see cref="ConfirmUnsaved()"/>; a discard can leave the recovery copies in place.</summary>
    internal bool ConfirmUnsaved(bool keepRecoveryCopies)
    {
        OpenColourPicker?.Cancel(); // before the dirty check
        if (!_dirty.IsDirty) return true;
        int choice;
        if (UnsavedChoiceOverride is { } ov) choice = ov();
        else { var d = new UnsavedPromptDialog { Owner = this, ThemeName = Document?.Model.Name }; d.ShowDialog(); choice = d.Choice; }
        if (choice == 2) { if (!keepRecoveryCopies) _autosave.Discard(_recoveryKey); return true; }
        if (choice == 0) return false;
        if (choice == 3) { if (!SaveTheme()) return false; MarkSavedClean(); if (ApplyTheme?.Invoke() != null) return false; RefreshAll(); return true; }
        Save(false);
        return !_dirty.IsDirty;
    }
}
