// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Reflection;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using System.IO;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;
using OpenTurzx.Core.Video;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// S15 P5 RED: Studio EditorWindow layout (spec sec 1, 2.1, 3). Off-screen, non-activating window; UIA patterns only.
// No input emulation, no screen capture. Shares the "Views" collection (UiSession is process-serial).
[Collection("Views")]
public class StudioEditorWindowTests
{
    private static readonly string[] ToolbarGroupIds =
    {
        "Edt.Tb.File.New", "Edt.Tb.File.Open", "Edt.Tb.File.Save", "Edt.Tb.File.SaveAs", "Edt.Tb.File.Apply", "Edt.Tb.File.Export",
        "Edt.Tb.History.Undo", "Edt.Tb.History.Redo",
        "Edt.Tb.View.ZoomOut", "Edt.Tb.View.ZoomIn", "Edt.Tb.View.Fit", "Edt.Tb.View.Actual100",
        "Edt.Tb.Data.SampleToggle", "Edt.Tb.Data.Preview",
    };

    // Sec 2.1 v1 rows: one item id per row, Edt.Tb.<Group>.<Item>.
    private static readonly IReadOnlyDictionary<string, string[]> DropdownItems = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["Align"] = new[] { "Left", "Centre", "Right", "Top", "Middle", "Bottom", "DistributeH", "DistributeV", "SameWidth", "SameHeight", "SameSize" },
        ["Add"] = new[] { "Text", "Data", "StatusBar", "DynamicBar", "ArcBar", "Needle", "Chart", "Clock", "Weather", "WeatherForecastRow", "WeatherForecastCol", "MoonPhase", "Image", "Animation" },
        ["Orientation"] = new[] { "Horizontal", "Vertical" },
        ["Background"] = new[] { "Colour", "Transparent", "Image", "Adjust", "Video" },
        ["Edit"] = new[] { "Copy", "Cut", "Paste", "Duplicate", "Rename", "Delete", "BringToFront", "Forward", "Backward", "SendToBack" },
    };

    // Sec 3: every current Edt.* AutomationId is kept.
    private static readonly string[] OldEditorIds =
    {
        "Edt.New", "Edt.Undo", "Edt.Redo",
        "Edt.Layers", "Edt.Canvas", "Edt.Props", "Edt.Zoom", "Edt.State", "Edt.Recover", "Edt.Scrub",
        "Edt.Assets", "Edt.Binding.Pick", "Edt.Validation", "Edt.Report",
    };

    // Studio palette keys (Themes\StudioLight.xaml / StudioDark.xaml).
    private static readonly string[] StudioBrushKeys =
    {
        "Studio.Accent", "Studio.AccentText", "Studio.Bg", "Studio.Border", "Studio.CanvasBg", "Studio.CheckerA",
        "Studio.CheckerB", "Studio.Hover", "Studio.Input", "Studio.LayerKey", "Studio.LayerSel", "Studio.Pressed",
        "Studio.ScrollThumb", "Studio.Selected", "Studio.Surface", "Studio.SurfaceAlt", "Studio.Text", "Studio.TextMuted",
    };

    // T426: toolbar labels must resolve to language text, never raw edt.tb.* lang keys. In-process, off-screen,
    // no input. Language = DialogHelper.Translate fallback to lang/en.json (same as the other editor tests).
    // Also writes a RenderTargetBitmap PNG of the toolbar for visual review.
    [Fact]
    public void Toolbar_Labels_AreLocalized_NoRawEdtTbKeys()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        var shotPath = Environment.GetEnvironmentVariable("OPENTURZX_T426_SHOT")
            ?? Path.Combine(Path.GetTempPath(), "OpenTurzx", "T426", "editor-toolbar.png");

        var result = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var toolbar = ToolbarRootOf(window);
            if (toolbar is null) return (Labels: new List<string>(), Width: 0.0, Height: 0.0, Found: false);
            var labels = new List<string>();
            CollectToolbarLabels(toolbar, labels, new HashSet<DependencyObject>(ReferenceEqualityComparer.Instance));
            var width = toolbar.ActualWidth;
            var height = toolbar.ActualHeight;
            if (width > 0 && height > 0)
            {
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(toolbar);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                Directory.CreateDirectory(Path.GetDirectoryName(shotPath)!);
                using var fs = File.Create(shotPath);
                encoder.Save(fs);
            }
            return (Labels: labels, Width: width, Height: height, Found: true);
        });

        Assert.True(result.Found, "T426: toolbar root (ancestor of Edt.New containing Edt.Tb.Data.SampleToggle) not found.");
        Assert.True(result.Width > 0 && result.Height > 0, $"T426: toolbar has no layout size ({result.Width}x{result.Height}).");
        Assert.True(File.Exists(shotPath), "T426: toolbar PNG not written to " + shotPath);
        Assert.True(result.Labels.Count > 0, "T426: no toolbar labels collected (TextBlock/Content/ToolTip/AutomationName).");
        var offenders = result.Labels.Where(s => RawToolbarKey.IsMatch(s.Trim())).Distinct().ToList();
        Assert.True(offenders.Count == 0, "T426: raw edt.tb.* lang keys shown in toolbar: " + string.Join(", ", offenders));
    }

    private static readonly System.Text.RegularExpressions.Regex RawToolbarKey =
        new(@"^edt\.tb\.", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    // Toolbar root = nearest visual ancestor of Edt.New that also contains the last toolbar item (SampleToggle).
    private static FrameworkElement? ToolbarRootOf(Window window)
    {
        DependencyObject? cur = Find(window, "Edt.New");
        while (cur is not null)
        {
            if (cur is FrameworkElement fe && Find(fe, "Edt.Tb.Data.SampleToggle") is not null) return fe;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return null;
    }

    private static void CollectToolbarLabels(DependencyObject node, List<string> into, HashSet<DependencyObject> seen)
    {
        if (!seen.Add(node)) return;
        if (node is TextBlock tb && !string.IsNullOrWhiteSpace(tb.Text)) into.Add(tb.Text);
        if (node is ContentControl cc && cc.Content is string cs && !string.IsNullOrWhiteSpace(cs)) into.Add(cs);
        if (node is FrameworkElement fe)
        {
            if (fe.ToolTip is string ts && !string.IsNullOrWhiteSpace(ts)) into.Add(ts);
            if (fe.ToolTip is ToolTip tt && tt.Content is string tcs && !string.IsNullOrWhiteSpace(tcs)) into.Add(tcs);
            var name = AutomationProperties.GetName(fe);
            if (!string.IsNullOrWhiteSpace(name)) into.Add(name);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) CollectToolbarLabels(child, into, seen);
        int visualCount = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < visualCount; i++) CollectToolbarLabels(VisualTreeHelper.GetChild(node, i), into, seen);
    }

    // Spec sec 3 / P5 test 1: toolbar dropdown opens and each item invocation runs its MenuCommands entry.
    [Fact]
    public void Toolbar_HasFileHistoryViewDataButtons_AndFiveDropdownToggles()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var expectedIds = ToolbarGroupIds.Concat(DropdownItems.Keys.Select(g => "Edt.Tb." + g)).ToList();
        var missing = ui.Invoke(() => expectedIds.Where(id => Find(window, id) is null).ToList());
        Assert.Empty(missing);

        var withoutPattern = ui.Invoke(() => DropdownItems.Keys
            .Where(g => Find(window, "Edt.Tb." + g) is not { } toggle || !HasExpandOrToggle(toggle))
            .ToList());
        Assert.Empty(withoutPattern);
    }

    [Fact]
    public void Dropdowns_ExposeExactlyTheSec21V1Items()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var mismatches = new List<string>();
        foreach (var (group, expected) in DropdownItems)
        {
            OpenDropdown(ui, window, group);
            var actual = ui.Invoke(() => ItemsOf(window, group));
            var want = expected.OrderBy(x => x, StringComparer.Ordinal).ToList();
            var got = actual.OrderBy(x => x, StringComparer.Ordinal).ToList();
            if (!want.SequenceEqual(got))
            {
                mismatches.Add($"{group}: want {want.Count} [{string.Join(",", want)}] got {got.Count} [{string.Join(",", got)}]");
            }
        }
        Assert.Empty(mismatches);
    }

    [Fact]
    public void DropdownItem_Invoke_ExecutesMatchingMenuCommand()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);

        OpenDropdown(ui, window, "Add");
        InvokeItem(ui, window, "Edt.Tb.Add.Text");

        // Observable effect of EditorViewModel.MenuCommands["Add.Text"] on the document: one label element added.
        Assert.Single(ui.Invoke(() => document.Elements.ToList()));
    }

    // T002: Verify toolbar group toggle buttons exist (Edt.Tb.Align, Orientation, Background, More)
    [Fact]
    public void ToolbarGroups_AlignOrientationBackgroundMore_Exist()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var groupIds = new[] { "Edt.Tb.Align", "Edt.Tb.Orientation", "Edt.Tb.Background", "Edt.Tb.More" };
        var missing = ui.Invoke(() => groupIds.Where(id => Find(window, id) is null).ToList());
        Assert.Empty(missing);

        var withoutPattern = ui.Invoke(() => groupIds
            .Where(id => Find(window, id) is not { } toggle || !HasExpandOrToggle(toggle))
            .ToList());
        Assert.Empty(withoutPattern);
    }

    // T002: Verify Align dropdown items are disabled with empty selection, enabled with 2+ elements
    [Fact]
    public void AlignDropdown_ItemsDisabledWithEmptySelection_EnabledWith2Elements()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);

        // With empty selection, Align dropdown toggle should be enabled (can open), but items disabled
        ui.Invoke(() => { document.Selection.Clear(); return true; });

        // Open the Align dropdown
        OpenDropdown(ui, window, "Align");

        // Verify all Align items exist
        var alignPrefix = "Edt.Tb.Align.";
        var alignIds = ui.Invoke(() => ItemsOf(window, "Align").Select(i => alignPrefix + i).ToList());
        Assert.Equal(11, alignIds.Count); // Left, Centre, Right, Top, Middle, Bottom, DistributeH, DistributeV, SameWidth, SameHeight, SameSize

        // Add 2 elements to enable the align commands
        AddTextViaDropdown(ui, window);
        AddTextViaDropdown(ui, window);
        var ids = ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray());
        Assert.Equal(2, ids.Length);
        ui.Invoke(() => { document.Selection.SelectOnly(ids[0]); document.Selection.Toggle(ids[1]); return true; });

        // Now the align commands should be enabled (Sel predicate returns true)
        var vm = typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var cmdDict = vm.GetType().GetProperty("MenuCommands")!.GetValue(vm) as IReadOnlyDictionary<string, ICommand?>;
        Assert.NotNull(cmdDict);
        var canExecute = ui.Invoke(() => new
        {
            Left = cmdDict["Align.Left"]?.CanExecute(null),
            SameWidth = cmdDict["Align.SameWidth"]?.CanExecute(null),
            SameHeight = cmdDict["Align.SameHeight"]?.CanExecute(null)
        });
        Assert.NotNull(canExecute.Left);
        Assert.NotNull(canExecute.SameWidth);
        Assert.NotNull(canExecute.SameHeight);
        Assert.True(canExecute.Left.Value);
        Assert.True(canExecute.SameWidth.Value);
        Assert.True(canExecute.SameHeight.Value);
    }

    // T002: Verify InputBindings exist for Ctrl+D0 (View.Fit) and Ctrl+D1 (View.Actual100)
    [Fact]
    public void InputBindings_CtrlD0_CtrlD1_Exist()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        List<KeyBinding> bindings = null!;
        ui.Invoke(() => { bindings = window.InputBindings.OfType<KeyBinding>().ToList(); return true; });
        // There are 8 total bindings in EditorWindow.xaml (N, O, S, S+Shift, Z, Y, D0, D1)
        Assert.Equal(8, bindings.Count);

        bool fitOk = false;
        ui.Invoke(() => {
            var fitBinding = bindings.FirstOrDefault(b => b.Key == Key.D0 && b.Modifiers == ModifierKeys.Control);
            Assert.NotNull(fitBinding);
            Assert.NotNull(fitBinding!.Command);
            fitOk = fitBinding.Command.CanExecute(fitBinding.CommandParameter);
            return true;
        });
        Assert.True(fitOk);

        bool actual100Ok = false;
        ui.Invoke(() => {
            var actual100Binding = bindings.FirstOrDefault(b => b.Key == Key.D1 && b.Modifiers == ModifierKeys.Control);
            Assert.NotNull(actual100Binding);
            Assert.NotNull(actual100Binding!.Command);
            actual100Ok = actual100Binding.Command.CanExecute(actual100Binding.CommandParameter);
            return true;
        });
        Assert.True(actual100Ok);
    }

    // T002: Verify View.Actual100 shows "100 %" in Edt.Status.Zoom
    [Fact]
    public void View_Actual100_Shows100PercentInStatus()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        // Get initial zoom text
        var initialZoom = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var zoomText = Find(window, "Edt.Status.Zoom") as TextBlock;
            Assert.NotNull(zoomText);
            return zoomText!.Text;
        });

        // Execute View.Actual100 via InputBinding (Ctrl+D1)
        KeyBinding? binding = null;
        bool canExecute = false;
        ui.Invoke(() => {
            binding = window.InputBindings
                .OfType<KeyBinding>()
                .FirstOrDefault(b => b.Key == Key.D1 && b.Modifiers == ModifierKeys.Control);
            Assert.NotNull(binding);
            Assert.NotNull(binding.Command);
            canExecute = binding.Command.CanExecute(binding.CommandParameter);
            return true;
        });
        Assert.True(canExecute);
        ui.Invoke(() => { binding!.Command.Execute(binding!.CommandParameter); return true; });

        // Verify status shows "100 %"
        var zoomText = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var tb = Find(window, "Edt.Status.Zoom") as TextBlock;
            Assert.NotNull(tb);
            return tb!.Text;
        });
        Assert.Equal("100 %", zoomText);
    }

    // T002: Verify View.Actual100 is idempotent (executing at 100% doesn't throw)
    [Fact]
    public void View_Actual100_IdempotentAt100Percent()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        // Execute View.Actual100 twice
        KeyBinding? binding = null;
        bool canExecute = false;
        ui.Invoke(() => {
            binding = window.InputBindings
                .OfType<KeyBinding>()
                .FirstOrDefault(b => b.Key == Key.D1 && b.Modifiers == ModifierKeys.Control);
            Assert.NotNull(binding);
            Assert.NotNull(binding.Command);
            canExecute = binding.Command.CanExecute(binding.CommandParameter);
            return true;
        });
        Assert.True(canExecute);
        ui.Invoke(() => { binding!.Command.Execute(binding!.CommandParameter); return true; });
        ui.Invoke(() => { binding!.Command.Execute(binding!.CommandParameter); return true; });

        // Verify status still shows "100 %"
        var zoomText = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var tb = Find(window, "Edt.Status.Zoom") as TextBlock;
            Assert.NotNull(tb);
            return tb!.Text;
        });
        Assert.Equal("100 %", zoomText);
    }

    // T002: Verify View.Fit changes zoom to fit value
    [Fact]
    public void View_Fit_ChangesZoom()
    {
        using var ui = new UiSession();
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(800, 600), () => NewDocument(800, 600), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        OpenerOf.AddOrUpdate(window, editor);

        // Premise: AutoFit runs at load, so the initial zoom is the fit value, not 100 %.
        // Set 100 % first via View.Actual100 (Ctrl+D1), then fit via Ctrl+D0 below.
        KeyBinding? actualBinding = null;
        ui.Invoke(() =>
        {
            actualBinding = window.InputBindings
                .OfType<KeyBinding>()
                .FirstOrDefault(b => b.Key == Key.D1 && b.Modifiers == ModifierKeys.Control);
            Assert.NotNull(actualBinding);
            return true;
        });
        ui.Invoke(() => { actualBinding!.Command.Execute(actualBinding!.CommandParameter); return true; });
        var actualZoomText = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var tb = Find(window, "Edt.Status.Zoom") as TextBlock;
            Assert.NotNull(tb);
            return tb!.Text;
        });
        Assert.Equal("100 %", actualZoomText);

        // Execute View.Fit via InputBinding (Ctrl+D0)
        KeyBinding? binding = null;
        bool canExecute = false;
        ui.Invoke(() => {
            binding = window.InputBindings
                .OfType<KeyBinding>()
                .FirstOrDefault(b => b.Key == Key.D0 && b.Modifiers == ModifierKeys.Control);
            Assert.NotNull(binding);
            Assert.NotNull(binding.Command);
            canExecute = binding.Command.CanExecute(binding.CommandParameter);
            return true;
        });
        Assert.True(canExecute);
        ui.Invoke(() => { binding!.Command.Execute(binding!.CommandParameter); return true; });

        // Verify zoom changed (fit value depends on canvas size vs viewport)
        var fitZoomText = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var tb = Find(window, "Edt.Status.Zoom") as TextBlock;
            Assert.NotNull(tb);
            return tb!.Text;
        });
        // Fit zoom should be different from 100% for non-square canvas in a typical window
        Assert.NotEqual("100 %", fitZoomText);
        // Parse and verify it's a valid percentage
        Assert.True(int.TryParse(fitZoomText.Replace(" %", ""), out int fitPct));
        Assert.True(fitPct >= 25 && fitPct <= 800); // Valid range
    }

    // Sec 3: KEEP every Edt.* id. S11 A01-A10 are run separately as the regression gate.
    [Fact]
    public void AllOldEdtIds_StillPresent()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var missing = ui.Invoke(() => OldEditorIds.Where(id => Find(window, id) is null).ToList());
        Assert.Empty(missing);
    }

    // Sec 1: Layers left, canvas centre, Properties right, status bar bottom (relative bounds only).
    [Fact]
    public void Layout_LayersLeft_CanvasCentre_PropertiesRight_StatusBottom()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var (layers, canvas, props, state) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (BoundsOf(window, "Edt.Layers"), BoundsOf(window, "Edt.Canvas"), BoundsOf(window, "Edt.Props"), BoundsOf(window, "Edt.State"));
        });
        Assert.NotNull(layers);
        Assert.NotNull(canvas);
        Assert.NotNull(props);
        Assert.NotNull(state);

        var l = layers!.Value;
        var c = canvas!.Value;
        var p = props!.Value;
        var s = state!.Value;
        Assert.True(l.Right <= c.Left, $"layers pane must sit left of canvas (layers {l}, canvas {c})");
        Assert.True(c.Right <= p.Left, $"properties pane must sit right of canvas (canvas {c}, props {p})");
        Assert.True(c.Left + c.Width / 2 > l.Right && c.Left + c.Width / 2 < p.Left, "canvas must be the centre region");
        Assert.True(s.Top >= c.Bottom && s.Top >= p.Bottom && s.Top >= l.Bottom, $"status must sit below all panes (status {s})");
    }

    // Sec 1 / P5 test 4: every Studio.* brush resolves for Light, Dark and HighContrast.
    [Fact]
    public void StudioBrushes_ResolveInLightDarkAndHighContrast()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var unresolved = new List<string>();
        foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark, ThemeMode.HighContrast })
        {
            ui.Invoke(() =>
            {
                OpenTurzx.App.Shell.ThemeManager.Apply(mode, window.Resources);
                return true;
            });
            foreach (var key in StudioBrushKeys)
            {
                var brush = ui.Invoke(() => window.TryFindResource(key));
                if (brush is not Brush) unresolved.Add($"{mode}:{key}");
            }
        }
        Assert.Empty(unresolved);
    }

    // Zero focus: opening the Studio window and opening a dropdown never activates it or steals foreground.
    [Fact]
    public void StudioWindow_OpenAndDropdown_DoNotActivateOrStealForeground()
    {
        using var ui = new UiSession();
        var foregroundBefore = NativeMethods.GetForegroundWindow();
        var (window, _) = OpenStudioWindow(ui);

        OpenDropdown(ui, window, "Align");

        Assert.False(ui.Invoke(() => window.ShowActivated));
        Assert.False(ui.Invoke(() => window.IsActive));
        Assert.Equal(foregroundBefore, NativeMethods.GetForegroundWindow());
    }

    // S15 P5b RED / spec sec 1 "Layout": Layers pane 272 DIP, Properties pane 320 DIP (fixed).
    [Fact]
    public void LayersPane_Is272Dip_PropertiesPane_Is320Dip()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var (layers, props) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (PaneWidthOf(window, "Edt.Layers"), PaneWidthOf(window, "Edt.Props"));
        });
        Assert.NotNull(layers);
        Assert.NotNull(props);
        Assert.Equal(272d, layers!.Value, precision: 1);
        Assert.Equal(320d, props!.Value, precision: 1);
    }

    // S15 P5b RED / spec sec 1 "Layers": each row = name + kind subtitle, eye toggle.
    // Eye toggle hides the element (undoable via Edt.Undo); A-014b: no lock toggle (old Studio has none).
    [Fact]
    public void LayerRows_ExposeNameKindSubtitle_EyeToggleOnly_AndToggleEditDocument()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddTextViaDropdown(ui, window);
        AddTextViaDropdown(ui, window);

        var elements = ui.Invoke(() => document.Elements.ToList());
        Assert.Equal(2, elements.Count);

        var missing = new List<string>();
        for (var n = 0; n < elements.Count; n++)
        {
            var row = "Edt.Layers." + n;
            var checks = ui.Invoke(() => new[]
            {
                (Id: row, Ok: Find(window, row) is not null),
                (Id: row + ".Kind", Ok: Find(window, row + ".Kind") is TextBlock kind && !string.IsNullOrWhiteSpace(kind.Text)),
                (Id: row + ".Visible", Ok: Find(window, row + ".Visible") is not null),
                (Id: row + ".Lock", Ok: Find(window, row + ".Lock") is not null),
            });
            missing.AddRange(checks.Where(c => !c.Ok).Select(c => c.Id));
        }
        Assert.Empty(missing);

        // T47 CEO rule (old Theme Studio order): topmost z = last in Doc.Elements is row 0 (top of the list).
        ToggleControl(ui, window, "Edt.Layers.0.Visible");
        Assert.False(ui.Invoke(() => document.Elements[^1].Visible));

        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.True(ui.Invoke(() => document.Elements[^1].Visible));
    }

    // S15 P5b RED / spec sec 1: no per-kind add buttons and no Up/Down/Duplicate/Delete/Show-hide/Lock grid.
    // Adds go via Edt.Tb.Add dropdown; order via Edt.Tb.Edit dropdown.
    [Fact]
    public void OldPerKindAddButtons_AndLayerButtonGrid_AreAbsent()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var stale = new[] { "image", "video", "label", "ring", "bar", "chart", "hand", "datetime", "weather" }
            .Select(k => "Edt.Add." + k)
            .Concat(new[] { "Up", "Down", "Duplicate", "Delete", "Visible", "Lock" }.Select(a => "Edt.Layer." + a))
            .ToList();
        var present = ui.Invoke(() => stale.Where(id => Find(window, id) is not null).ToList());
        Assert.Empty(present);
    }

    // T354: visible Up/Down element order buttons next to the Edit dropdown.
    private static string[] DocumentOrder(UiSession ui, EditorDocument document) =>
        ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray());

    private static int SelectedLayerRow(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            var layers = (ListBox)Find(window, "Edt.Layers")!;
            return layers.SelectedItem is ListBoxItem item ? ElementRows(layers).IndexOf(item) : -1;
        });

    // The list also holds group header rows without an element id: element rows are counted without them.
    private static List<ListBoxItem> ElementRows(ListBox layers) =>
        layers.Items.OfType<ListBoxItem>().Where(i => i.Tag is string { Length: > 0 }).ToList();

    // Selects through the layer list (the user's path); the view does not observe programmatic Selection changes.
    private static void SelectLayerRows(UiSession ui, Window window, int row) => ui.Invoke(() =>
    {
        var layers = (ListBox)Find(window, "Edt.Layers")!;
        layers.UnselectAll();
        if (row >= 0) layers.SelectedItem = ElementRows(layers)[row];
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return true;
    });

    private static string[] AddThreeAndPickLayer(UiSession ui, Window window, EditorDocument document, int selectIndex)
    {
        var ids = AddThreeAndSelect(ui, window, document, selectIndex);
        SelectLayerRows(ui, window, ids.Length - 1 - selectIndex); // list is reversed document order
        Assert.Equal(new[] { ids[selectIndex] }, ui.Invoke(() => document.Selection.Ids.ToArray()));
        return ids;
    }

    [Fact]
    public void EditorOrder_UpDownButtons_SwapWithNeighbour_AndKeepSelection()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndPickLayer(ui, window, document, 1);
        Assert.Equal(1, SelectedLayerRow(ui, window));

        UiNavigation.InvokeControl(ui, window, "Edt.Tb.Up");

        Assert.Equal(new[] { ids[0], ids[2], ids[1] }, DocumentOrder(ui, document));
        Assert.Equal(0, SelectedLayerRow(ui, window));

        UiNavigation.InvokeControl(ui, window, "Edt.Tb.Down");
        UiNavigation.InvokeControl(ui, window, "Edt.Tb.Down");

        Assert.Equal(new[] { ids[1], ids[0], ids[2] }, DocumentOrder(ui, document));
        Assert.Equal(2, SelectedLayerRow(ui, window));
        Assert.Equal(new[] { ids[1] }, ui.Invoke(() => document.Selection.Ids.ToArray()));
    }

    [Theory]
    [InlineData("Edt.Tb.Up", 2)]
    [InlineData("Edt.Tb.Down", 0)]
    public void EditorOrder_AtEnd_NoChangeAndNoUndoStep(string button, int selectIndex)
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndPickLayer(ui, window, document, selectIndex);

        UiNavigation.InvokeControl(ui, window, button);

        Assert.Equal(ids, DocumentOrder(ui, document));
        UiNavigation.InvokeControl(ui, window, "Edt.Undo"); // undoes the third add, not a reorder
        Assert.Equal(new[] { ids[0], ids[1] }, DocumentOrder(ui, document));
    }

    [Fact]
    public void EditorOrder_OnePress_IsOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndPickLayer(ui, window, document, 0);

        UiNavigation.InvokeControl(ui, window, "Edt.Tb.Up");
        Assert.Equal(new[] { ids[1], ids[0], ids[2] }, DocumentOrder(ui, document));

        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.Equal(ids, DocumentOrder(ui, document));
        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.Equal(new[] { ids[0], ids[1] }, DocumentOrder(ui, document));
    }

    [Fact]
    public void EditorOrder_NoSelection_ButtonsDisabled_SelectionEnables()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndPickLayer(ui, window, document, 1);
        bool[] Enabled() => ui.Invoke(() => new[] { "Edt.Tb.Up", "Edt.Tb.Down" }
            .Select(id => Assert.IsType<Button>(Find(window, id)).IsEnabled).ToArray());

        Assert.Equal(new[] { true, true }, Enabled());

        SelectLayerRows(ui, window, -1);
        Assert.Empty(ui.Invoke(() => document.Selection.Ids.ToArray()));

        Assert.Equal(new[] { false, false }, Enabled());
    }

    // T43 RED: editor-window dead keys (Ctrl+C/X/V/D, F2, Ctrl+[ ] (+Shift)); ignored while a TextBox has focus.
    // Modifiers are set on the test thread's own keyboard state (SetKeyboardState), no OS input is sent.
    private static string[] AddThreeAndSelect(UiSession ui, Window window, EditorDocument document, int selectIndex)
    {
        AddTextViaDropdown(ui, window);
        AddTextViaDropdown(ui, window);
        AddTextViaDropdown(ui, window);
        var ids = ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray());
        Assert.Equal(3, ids.Length);
        ui.Invoke(() => { document.Selection.SelectOnly(ids[selectIndex]); return true; });
        return ids;
    }

    // KeyboardDevice whose modifier keys are scripted (WPF reads real modifiers via Win32 GetKeyState, which a test must not fake with OS input).
    private sealed class ScriptedKeyboard : KeyboardDevice
    {
        private readonly ModifierKeys _mods;

        public ScriptedKeyboard(ModifierKeys mods) : base(InputManager.Current) { _mods = mods; }

        protected override KeyStates GetKeyStatesFromSystem(Key key)
        {
            var down = key switch
            {
                Key.LeftCtrl or Key.RightCtrl => (_mods & ModifierKeys.Control) != 0,
                Key.LeftShift or Key.RightShift => (_mods & ModifierKeys.Shift) != 0,
                Key.LeftAlt or Key.RightAlt => (_mods & ModifierKeys.Alt) != 0,
                _ => false,
            };
            return down ? KeyStates.Down : KeyStates.None;
        }
    }

    private static bool Press(UiSession ui, Window window, Key key, ModifierKeys mods)
    {
        return ui.Invoke(() =>
        {
            var device = new ScriptedKeyboard(mods);
            var src = PresentationSource.FromVisual(window);
            Assert.NotNull(src);
            var e = new KeyEventArgs(device, src!, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            Assert.Equal(mods, e.KeyboardDevice.Modifiers);
            window.RaiseEvent(e);
            return e.Handled;
        });
    }

    private static void FocusReportBox(UiSession ui, Window window)
    {
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var box = Find(window, "Edt.Report") as TextBox;
            Assert.NotNull(box);
            box.Focus();
            Assert.IsType<TextBox>(Keyboard.FocusedElement);
            return true;
        });
    }

    // Replaces the VM ActionRequested subscribers (the modal rename dialog) with a recorder.
    private static List<string> RecordActions(UiSession ui, Window window)
    {
        var log = new List<string>();
        ui.Invoke(() =>
        {
            var vm = typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            vm.GetType().GetField("ActionRequested", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(vm, (Action<string>)(k => log.Add(k)));
            return true;
        });
        return log;
    }

    [Fact]
    public void DeadKeys_CtrlD_DuplicatesSelection_AsOneUndoStep_AndMarksDirty()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 1);

        var handled = Press(ui, window, Key.D, ModifierKeys.Control);

        Assert.True(handled);
        Assert.Equal(4, ui.Invoke(() => document.Elements.Count));
        Assert.False(ui.Invoke(() => document.History.IsAtSavedPoint));
        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.Equal(3, ui.Invoke(() => document.Elements.Count));
    }

    // Non-interference: clipboard tests swap the VM's ClipboardService for one over an in-memory store (system clipboard never touched).
    private sealed class InMemoryClipboardStore : OpenTurzx.Editor.IClipboardStore
    {
        private string? _text;
        public void SetText(string text) => _text = text;
        public string? GetText() => _text;
    }

    private static InMemoryClipboardStore InstallInMemoryClipboard(UiSession ui, Window window)
    {
        var store = new InMemoryClipboardStore();
        ui.Invoke(() =>
        {
            var vm = typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var field = vm.GetType().GetField("_clipboard", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            field!.SetValue(vm, new OpenTurzx.Editor.ClipboardService(store));
            return true;
        });
        return store;
    }

    [Fact]
    public void DeadKeys_CtrlX_CutsSelection_AndCtrlV_PastesIt()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        InstallInMemoryClipboard(ui, window);
        AddThreeAndSelect(ui, window, document, 1);

        Assert.True(Press(ui, window, Key.X, ModifierKeys.Control));
        Assert.Equal(2, ui.Invoke(() => document.Elements.Count));

        Assert.True(Press(ui, window, Key.V, ModifierKeys.Control));
        Assert.Equal(3, ui.Invoke(() => document.Elements.Count));
    }

    [Fact]
    public void DeadKeys_CtrlC_CopiesWithoutChangingDocument_ThenCtrlVPastes()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        InstallInMemoryClipboard(ui, window);
        AddThreeAndSelect(ui, window, document, 0);

        Assert.True(Press(ui, window, Key.C, ModifierKeys.Control));
        Assert.Equal(3, ui.Invoke(() => document.Elements.Count));
        Assert.True(Press(ui, window, Key.V, ModifierKeys.Control));
        Assert.Equal(4, ui.Invoke(() => document.Elements.Count));
    }

    [Fact]
    public void DeadKeys_CtrlV_WithEmptySelection_PastesCopiedElement()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var store = InstallInMemoryClipboard(ui, window);
        AddThreeAndSelect(ui, window, document, 0);
        Assert.True(Press(ui, window, Key.C, ModifierKeys.Control));
        Assert.False(string.IsNullOrEmpty(store.GetText()));
        ui.Invoke(() => { document.Selection.Clear(); return true; });

        Assert.True(Press(ui, window, Key.V, ModifierKeys.Control));
        Assert.Equal(4, ui.Invoke(() => document.Elements.Count));
    }

    [Fact]
    public void DeadKeys_F2_RequestsRename_OnlyWithSelection_AndNoModifier()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 0);
        var log = RecordActions(ui, window);

        Assert.True(Press(ui, window, Key.F2, ModifierKeys.None));
        Assert.Equal(new[] { "Edit.Rename" }, log.ToArray());

        log.Clear();
        Assert.False(Press(ui, window, Key.F2, ModifierKeys.Control));
        ui.Invoke(() => { document.Selection.Clear(); return true; });
        Assert.False(Press(ui, window, Key.F2, ModifierKeys.None));
        Assert.Empty(log);
    }

    [Fact]
    public void DeadKeys_Brackets_ReorderSelection_ShiftGoesToEnds()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        int Idx() => ui.Invoke(() => document.IndexOf(ids[0]));

        Assert.True(Press(ui, window, Key.OemCloseBrackets, ModifierKeys.Control));
        Assert.Equal(1, Idx());
        Assert.True(Press(ui, window, Key.OemCloseBrackets, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal(2, Idx());
        Assert.True(Press(ui, window, Key.OemOpenBrackets, ModifierKeys.Control));
        Assert.Equal(1, Idx());
        Assert.True(Press(ui, window, Key.OemOpenBrackets, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal(0, Idx());
    }

    [Fact]
    public void DeadKeys_BracketOnTopmost_IsNotHandled_AndAddsNoUndoStep()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 2);

        Assert.False(Press(ui, window, Key.OemCloseBrackets, ModifierKeys.Control));
        Assert.Equal(2, ui.Invoke(() => document.IndexOf(ids[2])));
        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.Equal(2, ui.Invoke(() => document.Elements.Count));
    }

    [Fact]
    public void DeadKeys_EmptySelection_DoesNothing_AndIsNotHandled()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 0);
        ui.Invoke(() => { document.Selection.Clear(); return true; });

        foreach (var key in new[] { Key.C, Key.X, Key.D })
        {
            Assert.False(Press(ui, window, key, ModifierKeys.Control));
        }
        Assert.False(Press(ui, window, Key.OemCloseBrackets, ModifierKeys.Control));
        Assert.False(Press(ui, window, Key.OemOpenBrackets, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.Equal(3, ui.Invoke(() => document.Elements.Count));
    }

    [Fact]
    public void DeadKeys_WrongModifiers_AreIgnored()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 0);

        Assert.False(Press(ui, window, Key.D, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.False(Press(ui, window, Key.C, ModifierKeys.Control | ModifierKeys.Shift));
        Assert.False(Press(ui, window, Key.D, ModifierKeys.None));
        Assert.Equal(3, ui.Invoke(() => document.Elements.Count));
    }

    [Fact]
    [Trait("Category", "Activation")]
    public void DeadKeys_AreIgnoredAndNotHandled_WhileTextBoxHasFocus()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        var log = RecordActions(ui, window);
        FocusReportBox(ui, window);

        Assert.False(Press(ui, window, Key.D, ModifierKeys.Control));
        Assert.False(Press(ui, window, Key.F2, ModifierKeys.None));
        Assert.False(Press(ui, window, Key.OemCloseBrackets, ModifierKeys.Control));
        Assert.Equal(3, ui.Invoke(() => document.Elements.Count));
        Assert.Equal(0, ui.Invoke(() => document.IndexOf(ids[0])));
        Assert.Empty(log);
    }

    private static void AddTextViaDropdown(UiSession ui, Window window)
    {
        OpenDropdown(ui, window, "Add");
        InvokeItem(ui, window, "Edt.Tb.Add.Text");
    }

    private static void ToggleControl(UiSession ui, Window window, string id)
    {
        ui.Invoke(() =>
        {
            var el = Find(window, id);
            Assert.NotNull(el);
            var toggle = UIElementAutomationPeer.CreatePeerForElement(el!)?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
            Assert.NotNull(toggle);
            toggle!.Toggle();
            return true;
        });
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static double? PaneWidthOf(Window window, string id)
    {
        // Pane = the direct child of the 3-column body Grid that contains the element.
        DependencyObject? cur = Find(window, id);
        while (cur is not null)
        {
            var parent = VisualTreeHelper.GetParent(cur);
            if (parent is Grid g && g.ColumnDefinitions.Count == 3 && cur is FrameworkElement fe) return fe.ActualWidth;
            cur = parent;
        }
        return null;
    }

    [Fact]
    public void EditorTranslate_NonEnglishPack_ShowsLocalizedText_OnEdtTbUpDown()
    {
        var prevTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            using var ui = new UiSession();
            var langDir = Path.Combine(AppContext.BaseDirectory, "lang");
            Assert.True(Directory.Exists(langDir), "T759: lang dir missing from test output");
            var csPack = new LocalizationService(new LocalizationOptions { ShippedDir = langDir, Setting = "cs" });
            Assert.Equal("cs", csPack.ResolvedTag);
            var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService(), csPack) { BeforeShow = UiSession.PlaceOffscreen };
            ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
            var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
            var result = ui.Invoke(() =>
            {
                window.UpdateLayout();
                var up = Find(window, "Edt.Tb.Up");
                var down = Find(window, "Edt.Tb.Down");
                Assert.NotNull(up);
                Assert.NotNull(down);
                var upText = System.Windows.Automation.AutomationProperties.GetName(up) ?? "";
                var downText = System.Windows.Automation.AutomationProperties.GetName(down) ?? "";
                return (Up: upText, Down: downText);
            });
            Assert.NotEqual("Up", csPack.Get("edt.layer.up.btn"));
            Assert.NotEqual("Down", csPack.Get("edt.layer.down.btn"));
            Assert.Equal(csPack.Get("edt.layer.up.btn"), result.Up);
            Assert.Equal(csPack.Get("edt.layer.down.btn"), result.Down);
            Assert.Null(OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate("t759.no.such.key"));
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = prevTranslate;
        }
    }

    [Fact]
    public void EditorLiveLanguage_SwitchUpdatesXamlTexts()
    {
        var prevTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            using var ui = new UiSession();
            var langDir = Path.Combine(AppContext.BaseDirectory, "lang");
            var csPack = new LocalizationService(new LocalizationOptions { ShippedDir = langDir, Setting = "cs" });
            var enPack = new LocalizationService(new LocalizationOptions { ShippedDir = langDir, Setting = "en" });
            Dictionary<string, string> Load(string tag) =>
                System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(langDir, tag + ".json")))!.AsObject()
                    .ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "");
            var en = Load("en");
            var enValues = en.Values.ToHashSet();
            var csOnly = Load("cs").Where(p => p.Key.StartsWith("edt.") && !enValues.Contains(p.Value)).Select(p => p.Value).ToHashSet();
            var (window, _) = OpenStudioWindow(ui, csPack);
            ui.Invoke(() =>
            {
                var pick = window.GetType().GetMethod("OnLanguagePicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                List<string> Stale()
                {
                    var found = new List<string>();
                    void Walk(DependencyObject node)
                    {
                        var values = node.GetLocalValueEnumerator();
                        while (values.MoveNext())
                            if (values.Current.Value is string s && csOnly.Contains(s))
                                found.Add(System.Windows.Automation.AutomationProperties.GetAutomationId(node) + "." + values.Current.Property.Name + "=" + s);
                        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Walk(child);
                    }
                    Walk(window);
                    return found;
                }
                Assert.NotEmpty(Stale());
                // twice: a repeated switch must stay idempotent
                pick.Invoke(window, new object[] { "en" });
                pick.Invoke(window, new object[] { "en" });
                window.UpdateLayout();
                Assert.Equal(en["edt.layer.up.btn"], System.Windows.Automation.AutomationProperties.GetName(Find(window, "Edt.Tb.Up")!));
                Assert.Equal(en["edt.layer.down.btn"], System.Windows.Automation.AutomationProperties.GetName(Find(window, "Edt.Tb.Down")!));
                Assert.Equal(enPack.Get("edt.tb.align.left"), Assert.IsAssignableFrom<ContentControl>(Find(window, "Edt.Tb.Align.Left")).Content);
                Assert.Empty(Stale());
                Assert.Null(OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate("t760.no.such.key"));
                // and back again
                pick.Invoke(window, new object[] { "cs" });
                Assert.Equal(csPack.Get("edt.layer.up.btn"), System.Windows.Automation.AutomationProperties.GetName(Find(window, "Edt.Tb.Up")!));
                return true;
            });
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = prevTranslate;
        }
    }

    // T1090: long validation messages wrap inside the list instead of being cut off; selection still works.
    [Fact]
    public void Validation_LongMessage_Wraps_NoHorizontalScroll_AndSelectionSelectsElement()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        var message = "W-KIND: " + string.Join(" ", Enumerable.Repeat("element has an unknown kind", 8));

        var (wrapping, textWidth, listWidth, textHeight, lineHeight, scroll, scrollable) = ui.Invoke(() =>
        {
            var w = (EditorWindow)window;
            var list = (ListBox)w.FindName("ValidationList");
            var field = typeof(EditorWindow).GetField("_items", BindingFlags.Instance | BindingFlags.NonPublic)!;
            field.SetValue(w, new[] { new ValidationItem("W-KIND", ValidationSeverity.Warning, message, ids[1]) });
            list.Items.Clear();
            list.Items.Add(message);
            w.UpdateLayout();
            var container = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
            var text = Descendants<TextBlock>(container).Single();
            var viewer = Descendants<ScrollViewer>(list).First();
            return (text.TextWrapping, text.ActualWidth, list.ActualWidth, text.ActualHeight,
                text.FontSize * text.FontFamily.LineSpacing, ScrollViewer.GetHorizontalScrollBarVisibility(list), viewer.ScrollableWidth);
        });

        Assert.Equal(TextWrapping.Wrap, wrapping);
        Assert.True(listWidth > 0 && textWidth <= listWidth, $"text {textWidth} list {listWidth}");
        Assert.True(textHeight > 1.5 * lineHeight, $"height {textHeight} line {lineHeight}");
        Assert.Equal(ScrollBarVisibility.Disabled, scroll);
        Assert.Equal(0, scrollable);

        ui.Invoke(() => { ((ListBox)window.FindName("ValidationList")).SelectedIndex = 0; return true; });
        Assert.Equal(ids[1], Assert.Single(ui.Invoke(() => document.Selection.Ids.ToList())));
    }

    // T1095: the report box inherited ReadBox Height=32, so the second report line was cut.
    [Fact]
    public void T1095_ReportBox_ShowsTwoFullLines_PanelScrolledToEnd()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 0);

        var m = ui.Invoke(() =>
        {
            var w = (EditorWindow)window;
            var box = (TextBox)w.FindName("ReportBox");
            // RefreshSide() revalidates _items, so feed the two lines through its _pendingSaveError branch.
            typeof(EditorWindow).GetField("_pendingSaveError", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(w, "Warning W-VERSION" + Environment.NewLine + "Warning W-BINDING");
            typeof(EditorWindow).GetMethod("RefreshSide", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            w.UpdateLayout();
            var sv = Descendants<ScrollViewer>(w).Single(x => x.Content is StackPanel sp && sp.Children.Contains(box));
            sv.ScrollToEnd();
            w.UpdateLayout();
            var inner = Descendants<ScrollViewer>(box).First();
            return (box.ActualHeight, box.ActualWidth, Line: box.FontSize * box.FontFamily.LineSpacing,
                inner.ViewportHeight, inner.ExtentHeight, inner.ViewportWidth, box.LineCount, sv.VerticalOffset, sv.ScrollableHeight,
                Bar: ScrollViewer.GetVerticalScrollBarVisibility(box), WindowWidth: w.ActualWidth, box.Text);
        });

        Assert.Equal(2, m.Text.Split(Environment.NewLine).Length);
        Assert.True(m.ActualHeight >= 40, $"height {m.ActualHeight}");
        Assert.True(m.ActualHeight <= 100, $"height {m.ActualHeight}");
        Assert.True(m.ActualHeight >= 2.2 * m.Line, $"height {m.ActualHeight} line {m.Line}");
        Assert.Equal(2, m.LineCount);
        Assert.True(m.ViewportHeight >= m.ExtentHeight - 0.5 && m.ViewportHeight >= 2 * m.Line - 1, $"viewport {m.ViewportHeight} extent {m.ExtentHeight} line {m.Line}");
        Assert.True(m.ScrollableHeight > 0);
        Assert.True(m.VerticalOffset >= m.ScrollableHeight - 0.5, $"offset {m.VerticalOffset} of {m.ScrollableHeight}");
        Assert.Equal(ScrollBarVisibility.Auto, m.Bar);
        Assert.True(m.ViewportWidth > 0 && m.ActualWidth <= m.WindowWidth - 32, $"width {m.ActualWidth}");
    }

    // T1091: ValidationText maps (code, English message) -> lang key; the fake translator returns a template
    // containing the English placeholders, so the test proves the key match and that the args are preserved.
    public static IEnumerable<object[]> ValidationCatalogRows()
    {
        yield return Row("E-ZIP", "zip archive could not be read: boom", "zip.read", "T:zip archive could not be read: {error}", "T:zip archive could not be read: boom");
        yield return Row("E-ZIP", "not a valid zip: boom", "zip.invalid", "T:not a valid zip: {error}", "T:not a valid zip: boom");
        yield return Row("E-ZIP", "cannot read theme.json: boom", "zip.themejson", "T:cannot read theme.json: {error}", "T:cannot read theme.json: boom");
        yield return Row("E-ZIP", "cannot read entry: boom", "zip.entry", "T:cannot read entry: {error}", "T:cannot read entry: boom");
        yield return Row("E-PATH", "unsafe zip entry name", "path.entry", "T:unsafe zip entry name", "T:unsafe zip entry name");
        yield return Row("E-PATH", "duplicate zip entry name", "path.duplicate", "T:duplicate zip entry name", "T:duplicate zip entry name");
        yield return Row("E-PATH", "unsafe asset reference", "path.asset", "T:unsafe asset reference", "T:unsafe asset reference");
        yield return Row("E-ASSET", "asset entry missing: a/b.png", "asset.missing", "T:asset entry missing: {path}", "T:asset entry missing: a/b.png");
        yield return Row("E-JSON", "theme.json could not be processed: boom", "json.process", "T:theme.json could not be processed: {error}", "T:theme.json could not be processed: boom");
        yield return Row("E-JSON", "theme.json is not valid JSON: boom", "json.invalid", "T:theme.json is not valid JSON: {error}", "T:theme.json is not valid JSON: boom");
        yield return Row("E-ROOT", "theme.json root must be an object", "root", "T:theme.json root must be an object", "T:theme.json root must be an object");
        yield return Row("E-NOJSON", "theme.json missing", "missing", "T:{name} is missing", "T:theme.json is missing");
        yield return Row("E-VERSION", "schemaVersion missing", "missing", "T:{name} is missing", "T:schemaVersion is missing");
        yield return Row("E-REQUIRED", "canvas.width missing", "missing", "T:{name} is missing", "T:canvas.width is missing");
        yield return Row("E-VERSION", "schemaVersion malformed", "version.malformed", "T:schemaVersion is malformed", "T:schemaVersion is malformed");
        yield return Row("E-VERSION", "unsupported schema major 9", "version.major", "T:Unsupported schema major version {major}", "T:Unsupported schema major version 9");
        yield return Row("W-VERSION", "higher minor version 1.1", "version.minor", "T:Newer minor schema version {version}", "T:Newer minor schema version 1.1");
        yield return Row("E-RANGE", "canvas.width out of range 64..4096", "range", "T:{name} is out of range {min}..{max}", "T:canvas.width is out of range 64..4096");
        yield return Row("E-RANGE", "number out of range for 'x'", "range.number", "T:Number out of range for '{name}'", "T:Number out of range for 'x'");
        yield return Row("E-TYPE", "wrong type for 'x'", "type", "T:Wrong type for '{name}'", "T:Wrong type for 'x'");
        yield return Row("E-TYPE", "element 2 is not an object", "element.notobject", "T:Element {index} is not an object", "T:Element 2 is not an object");
        yield return Row("E-REQUIRED", "element 0: kind missing", "element.missing", "T:Element {index}: {name} is missing", "T:Element 0: kind is missing");
        yield return Row("E-REQUIRED", "element 0: source missing", "element.missing", "T:Element {index}: {name} is missing", "T:Element 0: source is missing");
        yield return Row("E-COUNT", "more than 512 elements", "count", "T:More than 512 elements", "T:More than 512 elements");
        yield return Row("E-COLOR", "bad colour syntax: zz", "color", "T:Invalid colour syntax: {color}", "T:Invalid colour syntax: zz");
        yield return Row("E-DUPID", "duplicate id 'a'", "dupid", "T:Duplicate id '{id}'", "T:Duplicate id 'a'");
        yield return Row("W-VIDEO", "more than one active video element; first one wins", "video", "T:More than one active video element; the first one is used", "T:More than one active video element; the first one is used");
        yield return Row("W-KIND", "element 1: unknown kind 'foo'", "element.kind", "T:Element {index}: unknown kind '{kind}'", "T:Element 1: unknown kind 'foo'");
        yield return Row("W-BINDING", "element 1: binding.key missing, element skipped", "element.nokey", "T:Element {index}: binding.key is missing, element skipped", "T:Element 1: binding.key is missing, element skipped");
        yield return Row("W-BINDING", "element 1: binding missing, element skipped", "element.nobinding", "T:Element {index}: binding is missing, element skipped", "T:Element 1: binding is missing, element skipped");
        yield return Row("E-STRLEN", "element 1: binding.key longer than 64", "element.keylong", "T:Element {index}: binding.key is longer than 64 characters", "T:Element 1: binding.key is longer than 64 characters");
        yield return Row("E-SCHEMA", "element 1: binding.key must not contain '|'", "element.keypipe", "T:Element {index}: binding.key must not contain '|'", "T:Element 1: binding.key must not contain '|'");
        yield return Row("E-LIMIT", "theme.json larger than 4 MB", "limit.themejson", "T:theme.json is larger than 4 MiB", "T:theme.json is larger than 4 MiB");
        yield return Row("E-LIMIT", "more than 1024 zip entries", "limit.entries", "T:More than {max} zip entries", "T:More than 1024 zip entries");
        yield return Row("E-LIMIT", "entry larger than 256 MB", "limit.entry", "T:Entry larger than 256 MiB", "T:Entry larger than 256 MiB");
        yield return Row("E-LIMIT", "compression ratio above 200:1", "limit.ratio", "T:Compression ratio above 200:1", "T:Compression ratio above 200:1");
        yield return Row("E-LIMIT", "total uncompressed size above 512 MB", "limit.total", "T:Total uncompressed size above 512 MiB", "T:Total uncompressed size above 512 MiB");
        yield return Row("E-LIMIT", "entry exceeds its declared or allowed size", "limit.exceeds", "T:Entry exceeds its declared or allowed size", "T:Entry exceeds its declared or allowed size");
        yield return Row("E-LIMIT", "header scan exceeds limit", "limit.header", "T:Header scan exceeds limit", "T:Header scan exceeds limit");
        yield return Row("E-LIMIT", "unsupported image format (only PNG/JPEG)", "limit.format", "T:Unsupported image format (only PNG/JPEG)", "T:Unsupported image format (only PNG/JPEG)");
        yield return Row("E-LIMIT", "truncated or malformed PNG header", "limit.png", "T:Truncated or malformed PNG header", "T:Truncated or malformed PNG header");
        yield return Row("E-LIMIT", "truncated or malformed JPEG", "limit.jpeg", "T:Truncated or malformed JPEG", "T:Truncated or malformed JPEG");
        yield return Row("E-LIMIT", "image 9000x10 is empty or exceeds 8192x8192 / 64 MP", "limit.imagesize", "T:Image {w}x{h} is empty or exceeds 8192x8192 / 64 MP", "T:Image 9000x10 is empty or exceeds 8192x8192 / 64 MP");
    }

    private static object[] Row(string code, string message, string key, string template, string expected) =>
        new object[] { code, message, key, template, expected };

    [Theory]
    [MemberData(nameof(ValidationCatalogRows))]
    public void ValidationText_CatalogRow_MapsToKeyAndKeepsArgs(string code, string message, string key, string template, string expected)
    {
        var result = ValidationText.Translate(code, message, k => k == key ? template : null);
        Assert.Equal(expected, result);
    }

    [Fact]
    public void ValidationText_UnknownMessage_FallsBackToEnglish()
    {
        Assert.Equal("something new happened", ValidationText.Translate("E-ZIP", "something new happened", _ => "T:x"));
    }

    [Fact]
    public void ValidationText_NullTranslation_FallsBackToEnglish()
    {
        var message = "zip archive could not be read: boom";
        Assert.Equal(message, ValidationText.Translate("E-ZIP", message, _ => null));
    }

    [Fact]
    public void ValidationText_ArgValueWithPlaceholderSyntax_IsNotReExpanded()
    {
        var result = ValidationText.Translate("E-DUPID", "duplicate id '{name}'", k => k == "dupid" ? "Dup '{id}'" : null);
        Assert.Equal("Dup '{name}'", result);
    }

    [Fact]
    public void ValidationText_MultilineError_IsPreserved()
    {
        var result = ValidationText.Translate("E-ZIP", "zip archive could not be read: a\nb", k => k == "zip.read" ? "Z {error}" : null);
        Assert.Equal("Z a\nb", result);
    }

    [Fact]
    public void Validation_ListAndReport_TranslatedInCs()
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(AppContext.BaseDirectory, "lang"), Setting = "cs" });
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui, loc);
        var english = "element 0: binding missing, element skipped";
        var expectedText = "W-BINDING: " + loc.Get("edt.vmsg.element.nobinding").Replace("{index}", "0");
        Assert.NotEqual("[!edt.vmsg.element.nobinding]", loc.Get("edt.vmsg.element.nobinding"));

        var (listText, reportTexts) = ui.Invoke(() =>
        {
            var w = (EditorWindow)window;
            var ring = ElementFactory.Create(document, "ring")!;
            ring.Binding = null; // the real Validator reports it
            document.Model.Elements = new List<OpenElement> { ring };
            typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            w.UpdateLayout();
            var list = (ListBox)w.FindName("ValidationList");
            return ((string)list.Items[0]!, ((TextBox)w.FindName("ReportBox")).Text);
        });

        Assert.Equal(expectedText, listText);
        Assert.NotEqual("W-BINDING: " + english, listText);
        Assert.Equal(loc.Get("edt.vmsg.severity.warning") + " W-BINDING", reportTexts);
    }

    [Fact]
    public void Binding_NoneEntry_TranslatedInCs_ModelValueUnchanged()
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(AppContext.BaseDirectory, "lang"), Setting = "cs" });
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui, loc);
        var expectedName = loc.Get("edt.binding.none");
        Assert.NotEqual("[!edt.binding.none]", expectedName);
        Assert.NotEqual("none", expectedName);

        var items = ui.Invoke(() =>
        {
            var ring = ElementFactory.Create(document, "ring")!;
            document.Model.Elements = new List<OpenElement> { ring };
            document.Selection.SelectOnly(ring.Id);
            typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            return ((ComboBox)window.FindName("BindingBox")).Items.Cast<object>().ToList();
        });
        var none = items.Single(i => (string?)i.GetType().GetProperty("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(i) == "none");
        Assert.Equal(expectedName, none.ToString());
    }

    // T1101: the editor's yes/no boxes have the S21.Check look (13x13 box, S18 brushes), centred on the row label.
    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void T1101_PropertyCheckBox_HasAppCheckLook_CentredOnRowLabel(ThemeMode mode)
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(AppContext.BaseDirectory, "lang"), Setting = "cs" });
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui, loc);
        SelectRing(ui, window, document, mode);

        ui.Invoke(() =>
        {
            // 1:1 PNG of the whole editor for visual review (tall, so every property row is in view).
            window.Height = 1500;
            window.UpdateLayout();
            var root = (FrameworkElement)VisualTreeHelper.GetChild(window, 0);
            var shot = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            shot.Render(root);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(shot));
            var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "OpenTurzx", "T1101")).FullName;
            using (var fs = File.Create(Path.Combine(dir, $"T1101-cs-{mode.ToString().ToLowerInvariant()}.png")))
                png.Save(fs);

            foreach (var field in new[] { "visible", "roundCaps", "segments", "reverse", "trackVisible", "border" })
            {
                var cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop." + field));
                var box = Assert.Single(Descendants<Border>(cb), b => b.ActualWidth > 0 && b.BorderThickness.Left > 0);
                var tick = Assert.Single(Descendants<System.Windows.Shapes.Path>(cb));
                Assert.Equal(13.0, box.ActualWidth);
                Assert.Equal(13.0, box.ActualHeight);
                Color Res(string key) => Assert.IsType<SolidColorBrush>(cb.FindResource(key)).Color;
                Assert.Equal(Res("S18.Br.FFFFFFFF"), Assert.IsType<SolidColorBrush>(box.Background).Color);
                Assert.Equal(Res("S18.Br.FF707070"), Assert.IsType<SolidColorBrush>(box.BorderBrush).Color);
                Assert.Equal(Res("S18.Br.FF000000"), Assert.IsType<SolidColorBrush>(tick.Stroke).Color);
                Assert.Equal(2.0, tick.StrokeThickness);

                var node = (FrameworkElement)cb.Parent;
                while (node is not DockPanel) node = (FrameworkElement)node.Parent;
                var row = (DockPanel)node;
                var label = Assert.IsType<TextBlock>(row.Children[0]);
                double boxMid = box.TransformToAncestor(row).Transform(new Point(0, box.ActualHeight / 2)).Y;
                double labelMid = label.TransformToAncestor(row).Transform(new Point(0, label.ActualHeight / 2)).Y;
                Assert.True(Math.Abs(boxMid - labelMid) <= 1.0, $"{field}: box centre {boxMid} vs label centre {labelMid}");
                Assert.Equal(label.ActualHeight, row.ActualHeight); // row height is still set by the label

                foreach (var (on, enabled) in new[] { (false, true), (true, true), (false, false), (true, false) })
                {
                    // Render state only; the model is not under test here.
                    cb.IsChecked = on;
                    // A changed value rebuilds the property rows: take the live box again.
                    window.UpdateLayout();
                    cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop." + field));
                    cb.IsEnabled = enabled;
                    window.UpdateLayout();
                    tick = Assert.Single(Descendants<System.Windows.Shapes.Path>(cb));
                    box = Assert.Single(Descendants<Border>(cb), b => b.ActualWidth > 0 && b.BorderThickness.Left > 0);
                    Assert.Equal(13.0, box.ActualWidth);
                    Assert.Equal(enabled ? 1.0 : 0.5, cb.Opacity);
                    Assert.Equal(on ? Visibility.Visible : Visibility.Collapsed, tick.Visibility);
                }
            }

            // Rendered pixels of one box: fill, border and tick.
            var one = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.border"));
            one.IsEnabled = true;
            foreach (var on in new[] { false, true })
            {
                one.IsChecked = on;
                window.UpdateLayout();
                one = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.border"));
                one.IsEnabled = true;
                window.UpdateLayout();
                var box = Assert.Single(Descendants<Border>(one), b => b.ActualWidth > 0 && b.BorderThickness.Left > 0);
                var at = box.TransformToAncestor(one).Transform(new Point(0, 0));
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                    (int)Math.Ceiling(one.ActualWidth), (int)Math.Ceiling(one.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(one);
                var px = new byte[13 * 13 * 4];
                rtb.CopyPixels(new Int32Rect((int)Math.Round(at.X), (int)Math.Round(at.Y), 13, 13), px, 13 * 4, 0);
                Color At(int x, int y) => Color.FromRgb(px[(y * 13 + x) * 4 + 2], px[(y * 13 + x) * 4 + 1], px[(y * 13 + x) * 4]);
                Color Res(string key) => Assert.IsType<SolidColorBrush>(one.FindResource(key)).Color;
                Assert.Equal(Res("S18.Br.FFFFFFFF"), At(2, 2));
                Assert.Equal(Res("S18.Br.FF707070"), At(0, 6));
                var ink = Res("S18.Br.FF000000");
                bool hasTick = Enumerable.Range(1, 11).Any(y => Enumerable.Range(1, 11).Any(x =>
                    Math.Abs(At(x, y).R - ink.R) + Math.Abs(At(x, y).G - ink.G) + Math.Abs(At(x, y).B - ink.B) < 60));
                Assert.Equal(on, hasTick);
            }

            return true;
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void T1101_PropertyCheckBox_SpaceKeyToggles(ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        SelectRing(ui, window, document, mode);
        ui.Invoke(() =>
        {
            var cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.border"));
            Assert.True(cb.Focusable);
            Assert.NotNull(cb.FocusVisualStyle);
            bool before = cb.IsChecked == true;
            var source = PresentationSource.FromVisual(cb)!;
            foreach (var routed in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
                cb.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = routed });
            Assert.Equal(!before, cb.IsChecked == true);
            return true;
        });
    }

    private static void SelectRing(UiSession ui, Window window, EditorDocument document, ThemeMode mode)
    {
        ui.Invoke(() =>
        {
            ThemeManager.Apply(mode, window.Resources);
            var ring = ElementFactory.Create(document, "ring")!;
            document.Model.Elements = new List<OpenElement> { ring };
            document.Selection.SelectOnly(ring.Id);
            typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
            window.UpdateLayout();
            return true;
        });
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit) yield return hit;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    private static (Window Window, EditorDocument Document) OpenStudioWindow(UiSession ui, LocalizationService? loc = null)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService(), loc) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        StubVideoPicker(ui, window); // T574: before any Add command can run
        OpenerOf.AddOrUpdate(window, editor);
        TrackForCleanup(ui, window);
        return (window, document!);
    }

    // T574: Add > Animation asks the window for a file (AddAssetPathOverride ?? OpenFileDialog). Every window opened
    // here gets a fake picker (a temp clip) and a fake video tool host before any Add command can run, so no real
    // file dialog opens and no ffmpeg runs. The picked file is imported through the same path as a real pick.
    private static void StubVideoPicker(UiSession ui, Window window)
    {
        var dir = Path.Combine(Path.GetTempPath(), "t574-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var clip = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(clip, Mp4Bytes(2));
        ui.Invoke(() =>
        {
            var w = (EditorWindow)window;
            w.VideoToolHostOverride = new StubVideoToolHost();
            w.VideoOutputDirectoryOverride = Path.Combine(dir, "out");
            w.AddAssetPathOverride = () => clip;
            w.VideoAdjustOverride = (_, _, _) => new VideoTransform(); // T617: answer Apply (identity), no modal dialog
            window.Closed += (_, _) => { try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ } };
            return true;
        });
    }

    private static byte[] Mp4Bytes(byte salt)
    {
        var b = new byte[16];
        b[4] = (byte)'f'; b[5] = (byte)'t'; b[6] = (byte)'y'; b[7] = (byte)'p'; b[8] = salt;
        return b;
    }

    // Fake external tool boundary (ffprobe/ffmpeg): reports tools present, answers probes, writes the converted output.
    private sealed class StubVideoToolHost : IVideoToolHost
    {
        private int _probes;
        public IProgress<double>? Progress { get; set; }
        public VideoToolOutput Run(string exePath, IReadOnlyList<string> args, TimeSpan? timeout)
        {
            if (exePath.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                return _probes++ == 0 ? new VideoToolOutput(0, "320x240\r\n", "") : new VideoToolOutput(0, "480x1920\r\n", "");
            if (args.Contains("-frames:v")) // T617: still extraction before the adjust dialog
            {
                var png = args[^2];
                Directory.CreateDirectory(Path.GetDirectoryName(png)!);
                File.WriteAllBytes(png, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg=="));
                return new VideoToolOutput(0, "", "");
            }
            var output = args[^2];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            File.WriteAllBytes(output, Mp4Bytes(1));
            return new VideoToolOutput(0, "", "");
        }
        public bool FileExists(string path) => true;
        public void DeleteFile(string path) { if (File.Exists(path)) File.Delete(path); }
    }

    // T423: EditorWindowOpener windows are not in UiSession's tracked list, so UiSession.Dispose never closed them
    // (left dirty editors alive past their session). Register them with the harness cleanup list (reflection on the
    // private field, asserted non-null) and make close discard via the existing UnsavedChoiceOverride seam.
    private static void TrackForCleanup(UiSession ui, Window w)
    {
        var field = typeof(UiSession).GetField("_windows", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        ui.Invoke(() =>
        {
            ((System.Collections.IList)field!.GetValue(ui)!).Add(w);
            return true;
        });
    }

    // T423: closes every editor window the opener still holds (discard, never the real unsaved prompt).
    private static void CloseAllEditors(UiSession ui, Window window)
    {
        ui.Invoke(() =>
        {
            foreach (var w in OpenerWindows(window).Append(window).Distinct())
            {
                if (!w.IsLoaded && !w.IsVisible) continue;
                UnsavedSeam()?.SetValue(w, (Func<int>)(() => 2));
                w.Close();
            }
            return true;
        });
    }

    private static EditorDocument NewDocument(int width = 320, int height = 240) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    // Walks the logical tree, which includes popup children of the dropdown ToggleButtons.
    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var hit = Find(child, id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static void CollectIds(DependencyObject root, ICollection<string> into)
    {
        if (root is FrameworkElement fe)
        {
            var id = AutomationProperties.GetAutomationId(fe);
            if (!string.IsNullOrEmpty(id)) into.Add(id);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) CollectIds(child, into);
    }

    private static List<string> ItemsOf(Window window, string group)
    {
        var ids = new List<string>();
        CollectIds(window, ids);
        var prefix = "Edt.Tb." + group + ".";
        return ids.Where(i => i.StartsWith(prefix, StringComparison.Ordinal)).Select(i => i[prefix.Length..]).ToList();
    }

    private static bool HasExpandOrToggle(FrameworkElement el)
    {
        var peer = UIElementAutomationPeer.CreatePeerForElement(el);
        return peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider
            || peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider;
    }

    private static void OpenDropdown(UiSession ui, Window window, string group)
    {
        ui.Invoke(() =>
        {
            if (Find(window, "Edt.Tb." + group) is not { } toggle) return true;
            var peer = UIElementAutomationPeer.CreatePeerForElement(toggle);
            if (peer?.GetPattern(PatternInterface.ExpandCollapse) is IExpandCollapseProvider expand)
            {
                expand.Expand();
            }
            else if (peer?.GetPattern(PatternInterface.Toggle) is IToggleProvider toggleProvider && toggleProvider.ToggleState == ToggleState.Off)
            {
                toggleProvider.Toggle();
            }
            return true;
        });
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static void InvokeItem(UiSession ui, Window window, string id)
    {
        ui.Invoke(() =>
        {
            var el = Find(window, id);
            Assert.NotNull(el);
            var invoke = UIElementAutomationPeer.CreatePeerForElement(el!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.NotNull(invoke);
            invoke!.Invoke();
            return true;
        });
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    private static Rect? BoundsOf(Window window, string id)
    {
        var el = Find(window, id);
        if (el is null || !el.IsVisible) return null;
        return el.TransformToAncestor(window).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll")]
        internal static extern IntPtr GetForegroundWindow();
    }

    // ---- T44 RED: File.New dialog values reach the new document ----

    // Seam named in T44 manifest: internal Func<NewThemeDialog?>? NewDialogFactory on EditorWindow (production still ShowDialog()s the returned dialog).
    private static PropertyInfo? NewDialogSeam() =>
        typeof(EditorWindow).GetProperty("NewDialogFactory", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    [Fact]
    public void T44_NewDialogFactorySeam_ExistsAsFuncReturningDialog()
    {
        var seam = NewDialogSeam();
        Assert.NotNull(seam);
        Assert.Equal(typeof(Func<OpenTurzx.App.Editor.Dialogs.NewThemeDialog?>), seam!.PropertyType);
    }

    public enum DlgAction { Ok, Cancel, Close }

    // All windows of the opener that created the given window (registered by OpenStudioWindow).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, EditorWindowOpener> OpenerOf = new();

    private static List<EditorWindow> OpenerWindows(Window w) => OpenerOf.TryGetValue(w, out var o) ? o.Windows.ToList() : new();

    // Drives File.New via UIA Invoke on Edt.New; the dialog (off-screen, non-activating) is filled/closed from its Loaded event.
    private static (int FactoryCalls, int WindowCount, EditorDocument? NewDoc, string? NewKey, EditorDocument First) RunNew(
        int deviceW, int deviceH, bool vertical, string colour, DlgAction action)
    {
        using var ui = new UiSession();
        var (window, first) = OpenStudioWindow(ui);
        var oldW = OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceW;
        var oldH = OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceH;
        var calls = 0;
        try
        {
            OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceW = deviceW;
            OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceH = deviceH;
            var seam = NewDialogSeam();
            Assert.NotNull(seam);
            Func<OpenTurzx.App.Editor.Dialogs.NewThemeDialog?> factory = () =>
            {
                calls++;
                var d = new OpenTurzx.App.Editor.Dialogs.NewThemeDialog
                {
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false,
                };
                d.Loaded += (_, _) =>
                {
                    if (action == DlgAction.Close) { d.Close(); return; }
                    ((TextBox)d.FindName("NameBox")).Text = "NewT";
                    var orient = (RadioButton)d.FindName(vertical ? "OrientV" : "OrientH");
                    orient.IsChecked = true;
                    var btn = (Button)d.FindName(action == DlgAction.Ok ? "OkBtn" : "CancelBtn");
                    ((IInvokeProvider)new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke)!).Invoke();
                };
                return d;
            };
            ui.Invoke(() => { seam!.SetValue(window, factory); return true; });
            ui.Invoke(() =>
            {
                var newBtn = (Button)Find(window, "Edt.New")!;
                ((IInvokeProvider)new ButtonAutomationPeer(newBtn).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
            // Window opens synchronously or via dispatcher: poll with a limit; negative cases wait a short pump.
            var deadline = DateTime.UtcNow.AddSeconds(action == DlgAction.Ok ? 5 : 1);
            while (DateTime.UtcNow < deadline)
            {
                if (action == DlgAction.Ok && ui.Invoke(() => OpenerWindows(window).Any(x => !ReferenceEquals(x, window))) && ui.Invoke(() => !window.IsVisible)) break;
                Thread.Sleep(50);
            }
            var wins = ui.Invoke(() => OpenerWindows(window));
            var added = wins.FirstOrDefault(x => !ReferenceEquals(x, window));
            var doc = added is null ? null : ui.Invoke(() => added.Document);
            var key = added is null ? null : ui.Invoke(() => added.ThemeKey);
            var result = (calls, wins.Count, doc, key, first);
            ui.Invoke(() => { foreach (var w in wins.Where(x => !ReferenceEquals(x, window))) w.Close(); return true; });
            return result;
        }
        finally
        {
            CloseAllEditors(ui, window);
            OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceW = oldW;
            OpenTurzx.App.Editor.Dialogs.NewThemeDialog.DeviceH = oldH;
        }
    }

    [Theory]
    [InlineData(1920, 480, false, "#336699", 1920, 480)]
    [InlineData(1920, 480, true, "#336699", 480, 1920)]
    [InlineData(480, 1920, false, "#336699", 1920, 480)]
    [InlineData(16, 16, false, "#336699", 16, 16)]
    [InlineData(4096, 4096, true, "#336699", 4096, 4096)]
    [InlineData(800, 800, false, "#336699", 800, 800)]
    public void T44_FileNew_DialogSizeAndOrientationReachNewDocument(int dw, int dh, bool vertical, string colour, int expW, int expH)
    {
        var r = RunNew(dw, dh, vertical, colour, DlgAction.Ok);
        Assert.Equal(1, r.FactoryCalls);
        Assert.Equal(1, r.WindowCount); // T46: New replaces the window
        Assert.NotNull(r.NewDoc);
        Assert.Equal(expW, r.NewDoc!.Model.Canvas.Width);
        Assert.Equal(expH, r.NewDoc.Model.Canvas.Height);
    }

    // Q2=B (2026-12-03): the dialog has no colour field; new themes get the default opaque background #202020.
    [Fact]
    public void T44_FileNew_BackgroundIsDefaultOpaque202020()
    {
        var r = RunNew(1920, 480, false, "", DlgAction.Ok);
        Assert.NotNull(r.NewDoc);
        Assert.Equal("#FF202020", r.NewDoc!.Model.Background.ToUpperInvariant());
        Assert.Equal(9, r.NewDoc.Model.Background.Length);
    }

    [Fact]
    public void T44_FileNew_NewDocumentCleanUntitledWithEmptyUndo_AndSharedDocUntouched()
    {
        var r = RunNew(1920, 480, true, "#336699", DlgAction.Ok);
        Assert.NotNull(r.NewDoc);
        Assert.Null(r.NewKey);
        Assert.False(r.NewDoc!.History.CanUndo);
        Assert.False(r.NewDoc.History.CanRedo);
        Assert.Equal(0, r.NewDoc.History.UndoDepth);
        Assert.True(r.NewDoc.History.IsAtSavedPoint);
        Assert.NotSame(r.First, r.NewDoc);
        Assert.Equal(320, r.First.Model.Canvas.Width);
        Assert.Equal(240, r.First.Model.Canvas.Height);
        Assert.Equal("#000000", r.First.Model.Background);
    }

    [Theory]
    [InlineData(DlgAction.Cancel)]
    [InlineData(DlgAction.Close)]
    public void T44_FileNew_CancelOrClosedDialog_OpensNoWindow(DlgAction action)
    {
        var r = RunNew(1920, 480, false, "#336699", action);
        Assert.Equal(1, r.FactoryCalls);
        Assert.Equal(1, r.WindowCount);
        Assert.Null(r.NewDoc);
    }

    [Fact]
    public void T44_ParameterlessOpenNew_StillYieldsDefaultDocument()
    {
        using var ui = new UiSession();
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenNew(); return true; });
        var w = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var doc = ui.Invoke(() => w.Document)!;
        Assert.Equal(320, doc.Model.Canvas.Width);
        Assert.Equal(240, doc.Model.Canvas.Height);
        Assert.Equal("#000000", doc.Model.Background);
        ui.Invoke(() => { w.Close(); return true; });
    }

    // ---- T44b RED: Rename + Background.Colour dialogs apply their result (dialogs set Result, not DialogResult) ----

    private static volatile Action<Window>? _t44bDialogHook;
    private static int _t44bHandlerRegistered;

    // Class handler cannot be unregistered: registered once; it no-ops unless a test installed a hook.
    private static void EnsureT44bHandler()
    {
        if (Interlocked.Exchange(ref _t44bHandlerRegistered, 1) == 1) return;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var hook = _t44bDialogHook;
            if (hook is null || sender is not Window w) return;
            var id = AutomationProperties.GetAutomationId(w);
            if (id != "Edt.Dlg.TextPrompt" && id != "Edt.Dlg.BgColor") return;
            w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => hook(w)));
        }));
    }

    private static void ClickDialogButton(Window dlg, string id)
    {
        var btn = (Button)Find(dlg, id)!;
        btn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    // Called from the test thread; the hook runs on the UI thread inside the modal loop and always closes the dialog.
    private static int RunToolbarDialog(UiSession ui, Window window, string group, string itemId, string dialogId, Action<Window> drive)
    {
        EnsureT44bHandler();
        var shown = 0;
        _t44bDialogHook = w =>
        {
            if (AutomationProperties.GetAutomationId(w) != dialogId) return;
            shown++;
            try { drive(w); }
            finally { if (w.IsLoaded) w.Close(); }
        };
        try
        {
            OpenDropdown(ui, window, group);
            InvokeItem(ui, window, itemId);
        }
        finally { _t44bDialogHook = null; }
        return shown;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T44b_EditRename_AppliesTitleOnOk_AndLeavesItOnCancel(bool ok)
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddTextViaDropdown(ui, window);
        var id = ui.Invoke(() => { var e = document.Elements[0]; document.Selection.SelectOnly(e.Id); return e.Id; });
        var oldTitle = ui.Invoke(() => document.Find(id)!.Title);
        var depth = ui.Invoke(() => document.History.UndoDepth);

        var shown = RunToolbarDialog(ui, window, "Edit", "Edt.Tb.Edit.Rename", "Edt.Dlg.TextPrompt", w =>
        {
            ((TextBox)Find(w, "Edt.Dlg.TextPrompt.Text")!).Text = "T44b Renamed";
            ClickDialogButton(w, ok ? "Edt.Dlg.TextPrompt.Ok" : "Edt.Dlg.TextPrompt.Cancel");
        });

        Assert.Equal(1, shown);
        if (ok)
        {
            Assert.Equal("T44b Renamed", ui.Invoke(() => document.Find(id)!.Title));
            Assert.Equal(depth + 1, ui.Invoke(() => document.History.UndoDepth));
            UiNavigation.InvokeControl(ui, window, "Edt.Undo");
            Assert.Equal(oldTitle, ui.Invoke(() => document.Find(id)!.Title));
        }
        else
        {
            Assert.Equal(oldTitle, ui.Invoke(() => document.Find(id)!.Title));
            Assert.Equal(depth, ui.Invoke(() => document.History.UndoDepth));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T44b_BackgroundColour_AppliesOnOk_AndLeavesItOnCancel(bool ok)
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var oldBg = ui.Invoke(() => document.Model.Background);
        var depth = ui.Invoke(() => document.History.UndoDepth);

        var shown = RunToolbarDialog(ui, window, "Background", "Edt.Tb.Background.Colour", "Edt.Dlg.BgColor", w =>
        {
            var picker = w.GetType().GetField("_picker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
            picker.GetType().GetProperty("Value")!.SetValue(picker, Color.FromArgb(0xFF, 0x12, 0x34, 0x56));
            ClickDialogButton(w, ok ? "Edt.Dlg.BgColor.Ok" : "Edt.Dlg.BgColor.Cancel");
        });

        Assert.Equal(1, shown);
        if (ok)
        {
            Assert.Equal("#FF123456", ui.Invoke(() => document.Model.Background));
            Assert.Equal(depth + 1, ui.Invoke(() => document.History.UndoDepth));
        }
        else
        {
            Assert.Equal(oldBg, ui.Invoke(() => document.Model.Background));
            Assert.Equal(depth, ui.Invoke(() => document.History.UndoDepth));
        }
    }

    [Fact]
    public void T44b_BackgroundColour_TransparentButton_SetsTransparentBackground()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var depth = ui.Invoke(() => document.History.UndoDepth);

        var shown = RunToolbarDialog(ui, window, "Background", "Edt.Tb.Background.Colour", "Edt.Dlg.BgColor", w =>
            ClickDialogButton(w, "Edt.Dlg.BgColor.Transparent"));

        Assert.Equal(1, shown);
        Assert.Equal("#00000000", ui.Invoke(() => document.Model.Background));
        Assert.Equal(depth + 1, ui.Invoke(() => document.History.UndoDepth));
    }

    // ---- T45a RED: File.Save shows SaveChoiceDialog (Save / Save and apply / Cancel) ----

    // Seam named in T45 manifest: internal Func<int>? SaveChoiceOverride on EditorWindow (0 cancel, 1 save, 2 save+apply; null = real dialog).
    private static PropertyInfo? SaveChoiceSeam() =>
        typeof(EditorWindow).GetProperty("SaveChoiceOverride", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private sealed class T45MemFs : OpenTurzx.Editor.IEditorFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool FailWrites { get; set; }
        public bool Exists(string path) => Files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes)
        {
            if (FailWrites) throw new System.IO.IOException("disk full (test)");
            Files[path] = bytes;
        }
        public void Replace(string sourcePath, string destinationPath) { Files[destinationPath] = Files[sourcePath]; Files.Remove(sourcePath); }
        public void Delete(string path) => Files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) { }
    }

    private const string T45Path = @"C:\t45a-memory\theme.otheme"; // in-memory only, never touches disk

    private sealed record T45Ctx(UiSession Ui, Window Window, EditorDocument Doc, T45MemFs Fs, List<string> Actions, int[] Calls);

    // Window with in-memory file system, a preset save path (no Win32 SaveFileDialog), a dirty document,
    // and File.Apply/File.SaveAs recorded instead of run (their Win32 file dialogs would block).
    private static T45Ctx T45Open(UiSession ui, int? choice, bool failWrites = false)
    {
        var (window, doc) = OpenStudioWindow(ui);
        var fs = new T45MemFs { FailWrites = failWrites };
        var actions = new List<string>();
        var calls = new int[1];
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
        ui.Invoke(() =>
        {
            var vm = typeof(EditorWindow).GetField("_vm", NP)!.GetValue(window)!;
            var save = vm.GetType().GetField("_save", NP)!.GetValue(vm)!;
            save.GetType().GetField("<FileSystem>k__BackingField", NP)!.SetValue(save, fs);
            typeof(EditorWindow).GetField("_path", NP)!.SetValue(window, T45Path);
            vm.GetType().GetField("_themePath", NP)!.SetValue(vm, T45Path);
            var actionField = vm.GetType().GetField("ActionRequested", NP)!;
            var orig = (Action<string>)actionField.GetValue(vm)!;
            actionField.SetValue(vm, (Action<string>)(k =>
            {
                if (k is "File.Apply" or "File.SaveAs") actions.Add(k); else orig(k);
            }));
            doc.Model.Background = "#FF000000"; // T242: Save validates; a colour background makes the fixture theme valid
            ((EditorViewModel)vm).MenuCommands["Add.Text"]!.Execute(null);
            return true;
        });
        if (choice is { } c)
        {
            var seam = SaveChoiceSeam();
            Assert.NotNull(seam);
            Func<int> f = () => { calls[0]++; return c; };
            ui.Invoke(() => { seam!.SetValue(window, f); return true; });
        }
        Assert.False(ui.Invoke(() => doc.History.IsAtSavedPoint), "precondition: document must be dirty");
        return new T45Ctx(ui, window, doc, fs, actions, calls);
    }

    private static void ClickSave(T45Ctx c) => c.Ui.Invoke(() =>
    {
        var btn = (Button)Find(c.Window, "Edt.Save")!;
        ((IInvokeProvider)new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke)!).Invoke();
        c.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); // Invoke posts the command asynchronously
        return true;
    });

    // ---- T51 RED: status bar Message line, animation-exists notice, sticky save error ----

    private const string MessageId = "Edt.Status.Message";
    private const BindingFlags T51NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static string? MessageText(T45Ctx c) => c.Ui.Invoke(() => (Find(c.Window, MessageId) as TextBlock)?.Text);
    private static string ReportText(T45Ctx c) => c.Ui.Invoke(() => ((TextBox)c.Window.FindName("ReportBox")).Text);
    private static string AnimNotice(T45Ctx c) => c.Ui.Invoke(() =>
        (string)typeof(EditorWindow).GetMethod("T", T51NP)!.Invoke(c.Window, new object[] { "edt.msg.animexists" })!);
    private static void RefreshAllTwice(T45Ctx c) => c.Ui.Invoke(() =>
    {
        var m = typeof(EditorWindow).GetMethod("RefreshAll", T51NP)!;
        m.Invoke(c.Window, null);
        m.Invoke(c.Window, null);
        c.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return true;
    });
    private static void VmExecute(T45Ctx c, string key) => c.Ui.Invoke(() =>
    {
        var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", T51NP)!.GetValue(c.Window)!;
        vm.MenuCommands[key]!.Execute(null);
        return true;
    });
    private static void AddAnimation(UiSession ui, Window window)
    {
        OpenDropdown(ui, window, "Add");
        InvokeItem(ui, window, "Edt.Tb.Add.Animation");
        // The import runs on a worker behind a modal dialog, so InvokeItem can return before the element is added.
        var doc = ui.Invoke(() => ((EditorViewModel)window.DataContext).Document);
        var end = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < end && !ui.Invoke(() => doc.Elements.Any(e => e.Kind == "video"))) Thread.Sleep(50);
        Assert.True(ui.Invoke(() => doc.Elements.Any(e => e.Kind == "video")), "video import did not finish");
    }

    [Fact]
    public void T51_StatusBar_HasMessageField_EmptyAtStart()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var c = new T45Ctx(ui, window, doc, new T45MemFs(), new List<string>(), new int[1]);
        Assert.Equal(string.Empty, MessageText(c) ?? "<missing Edt.Status.Message>");
    }

    [Fact]
    public void T51_AddAnimationTwice_ShowsNoticeInMessage_AddsNoSecondVideo_NoUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        AddAnimation(ui, window);
        var depth = ui.Invoke(() => doc.History.UndoDepth);
        Assert.Equal(1, ui.Invoke(() => doc.Elements.Count(e => e.Kind == "video")));
        AddAnimation(ui, window);
        var c = new T45Ctx(ui, window, doc, new T45MemFs(), new List<string>(), new int[1]);
        var notice = AnimNotice(c);
        Assert.DoesNotContain("[!", notice);
        Assert.Equal(notice, MessageText(c));
        Assert.Equal(1, ui.Invoke(() => doc.Elements.Count(e => e.Kind == "video")));
        Assert.Equal(depth, ui.Invoke(() => doc.History.UndoDepth));
        AddAnimation(ui, window); // shown each time
        Assert.Equal(notice, MessageText(c));
    }

    [Fact]
    public void T51_AnimationNotice_StaysAfterRefreshAll_NoTimer()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        AddAnimation(ui, window);
        AddAnimation(ui, window);
        var c = new T45Ctx(ui, window, doc, new T45MemFs(), new List<string>(), new int[1]);
        var notice = AnimNotice(c);
        RefreshAllTwice(c);
        Assert.Equal(notice, MessageText(c));
    }

    [Fact]
    public void T51_SaveFailure_ShowsErrorInMessageAndReportBox_AndItStaysAfterRefreshAll()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1, failWrites: true);
        ClickSave(c);
        Assert.Contains("disk full", MessageText(c) ?? "<missing Edt.Status.Message>");
        Assert.Contains("disk full", ReportText(c));
        RefreshAllTwice(c); // T45a debt: RefreshSide must not wipe the error (no dispatcher-priority timing patch)
        Assert.Contains("disk full", ReportText(c));
        Assert.Contains("disk full", MessageText(c) ?? "<missing Edt.Status.Message>");
    }

    [Fact]
    public void T51_SuccessfulSaveAfterFailure_ClearsMessageAndPendingError()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1, failWrites: true);
        ClickSave(c);
        Assert.Contains("disk full", MessageText(c) ?? "<missing Edt.Status.Message>");
        c.Fs.FailWrites = false;
        ClickSave(c);
        Assert.True(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        Assert.DoesNotContain("disk full", MessageText(c) ?? "");
        Assert.DoesNotContain("disk full", ReportText(c));
    }

    [Fact]
    public void T51_NextMessageReplacesPrevious()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1, failWrites: true);
        VmExecute(c, "Add.Animation");
        VmExecute(c, "Add.Animation");
        var notice = AnimNotice(c);
        Assert.Equal(notice, MessageText(c));
        ClickSave(c);
        var after = MessageText(c) ?? "<missing Edt.Status.Message>";
        Assert.Contains("disk full", after);
        Assert.DoesNotContain(notice, after);
    }

    [Fact]
    public void T45a_SaveChoiceOverrideSeam_ExistsAsFuncInt()
    {
        var seam = SaveChoiceSeam();
        Assert.NotNull(seam);
        Assert.Equal(typeof(Func<int>), seam!.PropertyType);
    }

    [Fact]
    public void T45a_ChoiceSave_WritesFile_ClearsDirty_NoApply()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1);
        ClickSave(c);
        Assert.Equal(1, c.Calls[0]);
        Assert.True(c.Fs.Files.ContainsKey(T45Path), "choice 1 must write the theme file");
        Assert.True(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        Assert.DoesNotContain("File.Apply", c.Actions);
    }

    [Fact]
    public void T45a_ChoiceSaveAndApply_SavesThenRequestsExistingFileApply()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 2);
        ClickSave(c);
        Assert.Equal(1, c.Calls[0]);
        Assert.True(c.Fs.Files.ContainsKey(T45Path), "choice 2 must save first");
        Assert.True(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        Assert.Equal(new[] { "File.Apply" }, c.Actions); // binding: Apply goes through the VM ActionRequested("File.Apply") path
    }

    [Fact]
    public void T45a_ChoiceCancel_SavesNothing_StaysDirty_UndoUntouched()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 0);
        var depth = ui.Invoke(() => c.Doc.History.UndoDepth);
        ClickSave(c);
        Assert.Equal(1, c.Calls[0]);
        Assert.Empty(c.Fs.Files);
        Assert.False(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        Assert.Equal(depth, ui.Invoke(() => c.Doc.History.UndoDepth));
        Assert.Empty(c.Actions);
    }

    [Fact]
    public void T45a_SaveFailure_ChoiceSave_StaysDirty_ReportsError()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1, failWrites: true);
        ClickSave(c);
        Assert.Equal(1, c.Calls[0]);
        Assert.Empty(c.Fs.Files);
        Assert.False(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        Assert.Contains("disk full", ui.Invoke(() => ((TextBox)c.Window.FindName("ReportBox")).Text));
    }

    [Fact]
    public void T45a_SaveFailure_ChoiceSaveAndApply_DoesNotApply()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 2, failWrites: true);
        ClickSave(c);
        Assert.Equal(1, c.Calls[0]);
        Assert.False(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        Assert.Empty(c.Actions);
    }

    [Fact]
    [Trait("Category", "Activation")] // FocusReportBox gets no keyboard focus on the hidden desktop (same as T43 DeadKeys)
    public void T45a_CtrlS_Command_WithTextBoxFocused_StillShowsChoice()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1);
        FocusReportBox(ui, c.Window);
        ui.Invoke(() =>
        {
            var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(c.Window)!;
            vm.MenuCommands["File.Save"]!.Execute(null); // the command Ctrl+S is bound to in EditorWindow.xaml
            return true;
        });
        Assert.Equal(1, c.Calls[0]);
        Assert.True(c.Fs.Files.ContainsKey(T45Path));
    }

    [Fact]
    public void T45a_SaveAs_UnchangedNoChoiceDialog()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1);
        ui.Invoke(() =>
        {
            var btn = (Button)Find(c.Window, "Edt.SaveAs")!;
            ((IInvokeProvider)new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke)!).Invoke();
            c.Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); // async command post
            return true;
        });
        Assert.Equal(0, c.Calls[0]);
        Assert.Equal(new[] { "File.SaveAs" }, c.Actions);
        Assert.Empty(c.Fs.Files);
        Assert.False(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        // behaviour half (fails until File.Save is routed through the choice dialog): Save must consult the seam.
        ClickSave(c);
        Assert.Equal(1, c.Calls[0]);
    }

    // ---- real SaveChoiceDialog (seam null): driven from a Loaded class handler with a static guard, ButtonBase.ClickEvent ----

    private static Action<SaveChoiceDialog>? s_t45Dialog;
    private static int s_t45Shown;
    private static bool s_t45Hooked;

    private static void T45Hook()
    {
        if (s_t45Hooked) return;
        s_t45Hooked = true;
        EventManager.RegisterClassHandler(typeof(SaveChoiceDialog), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            var act = s_t45Dialog; // static guard: null outside T45 tests
            if (act is null) return;
            s_t45Shown++;
            var d = (SaveChoiceDialog)s;
            d.Dispatcher.BeginInvoke(new Action(() => act(d)), DispatcherPriority.Background);
        }));
    }

    private static int T45RealDialog(int? clickIdx, out bool saved, out bool dirty)
    {
        T45Hook();
        s_t45Shown = 0;
        string[] ids = { "Edt.Dlg.SaveChoice.Cancel", "Edt.Dlg.SaveChoice.Ok", "Edt.Dlg.SaveChoice.Apply" };
        s_t45Dialog = d =>
        {
            if (clickIdx is null) { d.Close(); return; }
            var b = (Button)Find(d, ids[clickIdx.Value])!;
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
        };
        try
        {
            using var ui = new UiSession();
            var c = T45Open(ui, null);
            ClickSave(c);
            saved = c.Fs.Files.ContainsKey(T45Path);
            dirty = !ui.Invoke(() => c.Doc.History.IsAtSavedPoint);
            return s_t45Shown;
        }
        finally { s_t45Dialog = null; }
    }

    [Fact]
    public void T45a_RealDialog_SaveButton_Saves()
    {
        var shown = T45RealDialog(1, out var saved, out var dirty);
        Assert.Equal(1, shown);
        Assert.True(saved);
        Assert.False(dirty);
    }

    [Fact]
    public void T45a_RealDialog_CancelButton_SavesNothing()
    {
        var shown = T45RealDialog(0, out var saved, out var dirty);
        Assert.Equal(1, shown);
        Assert.False(saved);
        Assert.True(dirty);
    }

    [Fact]
    public void T45a_RealDialog_ClosedWithX_SavesNothing()
    {
        var shown = T45RealDialog(null, out var saved, out var dirty);
        Assert.Equal(1, shown);
        Assert.False(saved);
        Assert.True(dirty);
    }

    // ---- T45b RED: unsaved close prompt Save / Discard / Cancel (UnsavedPromptDialog + ConfirmUnsaved, reused by T46) ----

    // Seam named in T45 manifest: internal Func<int>? UnsavedChoiceOverride on EditorWindow (0 cancel, 1 save, 2 discard; null = real dialog).
    private static PropertyInfo? UnsavedSeam() =>
        typeof(EditorWindow).GetProperty("UnsavedChoiceOverride", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    private sealed class T45bCtx
    {
        public T45Ctx C = null!;
        public bool[] Closed = new bool[1];
        public int[] Calls = new int[1];
    }

    // Reuses T45Open (in-memory fs, preset path, dirty doc); then installs the T45b seam and a Closed flag.
    private static T45bCtx T45bOpen(UiSession ui, int? choice, bool failWrites = false, bool dirty = true)
    {
        var c = T45Open(ui, null, failWrites);
        var x = new T45bCtx { C = c };
        if (!dirty)
        {
            ui.Invoke(() =>
            {
                var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(c.Window)!;
                Assert.True(vm.Save());
                var d = typeof(EditorWindow).GetField("_dirty", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(c.Window)!;
                d.GetType().GetMethod("MarkSaved")!.Invoke(d, null);
                return true;
            });
            Assert.True(ui.Invoke(() => c.Doc.History.IsAtSavedPoint), "precondition: document must be clean");
        }
        ui.Invoke(() => { c.Window.Closed += (_, _) => x.Closed[0] = true; return true; });
        if (choice is { } ch)
        {
            var seam = UnsavedSeam();
            Assert.NotNull(seam);
            Func<int> f = () => { x.Calls[0]++; return ch; };
            ui.Invoke(() => { seam!.SetValue(c.Window, f); return true; });
        }
        return x;
    }

    private static void T45bClose(UiSession ui, Window w) => ui.Invoke(() =>
    {
        w.Close(); // what X / Alt+F4 does
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return true;
    });

    [Fact]
    public void T45b_UnsavedChoiceOverrideSeam_ExistsAsFuncInt()
    {
        var seam = UnsavedSeam();
        Assert.NotNull(seam);
        Assert.Equal(typeof(Func<int>), seam!.PropertyType);
    }

    [Fact]
    public void T45b_ConfirmUnsaved_ExistsAsBoolNoArgs()
    {
        var m = typeof(EditorWindow).GetMethod("ConfirmUnsaved", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, Type.EmptyTypes);
        Assert.NotNull(m);
        Assert.Equal(typeof(bool), m!.ReturnType);
    }

    [Fact]
    public void T45b_DirtyClose_ChoiceSave_SavesThenCloses()
    {
        using var ui = new UiSession();
        var x = T45bOpen(ui, 1);
        T45bClose(ui, x.C.Window);
        Assert.Equal(1, x.Calls[0]);
        Assert.True(x.C.Fs.Files.ContainsKey(T45Path), "Save must write the theme file");
        Assert.True(x.Closed[0], "window must close after a successful save");
    }

    [Fact]
    public void T45b_DirtyClose_ChoiceSave_SaveFails_WindowStaysOpen()
    {
        using var ui = new UiSession();
        var x = T45bOpen(ui, 1, failWrites: true);
        T45bClose(ui, x.C.Window);
        Assert.Equal(1, x.Calls[0]);
        Assert.Empty(x.C.Fs.Files);
        Assert.False(x.Closed[0], "failed save must keep the window open");
        Assert.False(ui.Invoke(() => x.C.Doc.History.IsAtSavedPoint));
    }

    [Fact]
    public void T45b_DirtyClose_ChoiceDiscard_ClosesWithoutSaving_PromptsOnce()
    {
        using var ui = new UiSession();
        var x = T45bOpen(ui, 2);
        T45bClose(ui, x.C.Window);
        Assert.Equal(1, x.Calls[0]); // _forceClose / re-entry: never a second prompt
        Assert.Empty(x.C.Fs.Files);
        Assert.True(x.Closed[0]);
    }

    [Fact]
    public void T45b_DirtyClose_ChoiceCancel_WindowStays_DocStillDirty_UndoUntouched()
    {
        using var ui = new UiSession();
        var x = T45bOpen(ui, 0);
        var depth = ui.Invoke(() => x.C.Doc.History.UndoDepth);
        T45bClose(ui, x.C.Window);
        Assert.Equal(1, x.Calls[0]);
        Assert.Empty(x.C.Fs.Files);
        Assert.False(x.Closed[0]);
        Assert.False(ui.Invoke(() => x.C.Doc.History.IsAtSavedPoint));
        Assert.Equal(depth, ui.Invoke(() => x.C.Doc.History.UndoDepth));
    }

    [Fact]
    public void T45b_Cancel_ThenDiscard_SecondCloseStillPrompts_AndCloses()
    {
        using var ui = new UiSession();
        var x = T45bOpen(ui, null);
        var answers = new Queue<int>(new[] { 0, 2 });
        Func<int> f = () => { x.Calls[0]++; return answers.Dequeue(); };
        ui.Invoke(() => { UnsavedSeam()!.SetValue(x.C.Window, f); return true; });
        T45bClose(ui, x.C.Window);
        Assert.False(x.Closed[0]);
        T45bClose(ui, x.C.Window);
        Assert.Equal(2, x.Calls[0]); // Cancel must not leave a sticky "closing" / force flag behind
        Assert.True(x.Closed[0]);
    }

    [Fact]
    public void T45b_CleanClose_NoPrompt()
    {
        using var ui = new UiSession();
        var x = T45bOpen(ui, 0, dirty: false);
        T45bClose(ui, x.C.Window);
        Assert.Equal(0, x.Calls[0]);
        Assert.True(x.Closed[0]);
    }

    [Fact]
    public void T45b_ForceClose_Flag_BypassesPrompt_ForAppExitPaths()
    {
        // Pipe EXIT / installer / SessionEnding must never show the prompt (CEO ruling, T14d3): they close with _forceClose set.
        using var ui = new UiSession();
        var x = T45bOpen(ui, 0);
        ui.Invoke(() => { typeof(EditorWindow).GetField("_forceClose", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(x.C.Window, true); return true; });
        T45bClose(ui, x.C.Window);
        Assert.Equal(0, x.Calls[0]);
        Assert.True(x.Closed[0]);
    }

    [Fact]
    public void T45b_SeveralDirtyEditors_EachPromptsIndependently()
    {
        using var ui = new UiSession();
        var a = T45bOpen(ui, 2);
        var b = T45bOpen(ui, 0);
        T45bClose(ui, a.C.Window);
        T45bClose(ui, b.C.Window);
        Assert.Equal(1, a.Calls[0]);
        Assert.Equal(1, b.Calls[0]);
        Assert.True(a.Closed[0]);
        Assert.False(b.Closed[0]);
    }

    [Fact]
    public void T45b_LangKeys_ExistInEveryPack()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "OpenTurzx.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var packs = System.IO.Directory.GetFiles(System.IO.Path.Combine(dir!.FullName, "lang"), "*.json");
        Assert.NotEmpty(packs);
        var missing = new List<string>();
        foreach (var p in packs)
        {
            var txt = System.IO.File.ReadAllText(p);
            foreach (var k in new[] { "title", "prompt", "save", "discard", "cancel" })
                if (!txt.Contains("\"edt.dlg.unsaved." + k + "\"", StringComparison.Ordinal)) missing.Add(System.IO.Path.GetFileName(p) + ":" + k);
        }
        Assert.Empty(missing);
    }

    // T1006: new editor-dialog keys (unsaved ask/close-discard/stay, need-main, restore) in every pack.
    [Fact]
    public void T1006_LangKeys_ExistInEveryPack()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "OpenTurzx.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var packs = System.IO.Directory.GetFiles(System.IO.Path.Combine(dir!.FullName, "lang"), "*.json");
        Assert.Equal(13, packs.Length);
        var keys = new[]
        {
            "edt.dlg.unsaved.ask", "edt.dlg.unsaved.closediscard", "edt.dlg.unsaved.stay",
            "edt.dlg.needmain.title", "edt.dlg.needmain.msg", "edt.dlg.needmain.start",
            "edt.dlg.restore.title", "edt.dlg.restore.msg", "edt.dlg.restore.ok", "edt.dlg.restore.discard",
        };
        var missing = new List<string>();
        foreach (var p in packs)
        {
            var txt = System.IO.File.ReadAllText(p);
            foreach (var k in keys)
                if (!txt.Contains("\"" + k + "\"", StringComparison.Ordinal)) missing.Add(System.IO.Path.GetFileName(p) + ":" + k);
        }
        Assert.Empty(missing);
    }

    // ---- real UnsavedPromptDialog (seam null) via Loaded class handler + static guard, ButtonBase.ClickEvent ----

    private static readonly Type? s_unsavedType = typeof(EditorWindow).Assembly.GetType("OpenTurzx.App.Editor.Dialogs.UnsavedPromptDialog");
    private static Action<Window>? s_t45bDialog;
    private static int s_t45bShown;
    private static bool s_t45bHooked;

    private static void T45bHook()
    {
        UiSession.KeepRealUnsavedPrompt = () => s_t45bDialog is not null; // T45e: only T45b real-dialog tests see the real prompt
        if (s_t45bHooked) return;
        s_t45bHooked = true;
        EventManager.RegisterClassHandler(s_unsavedType!, FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            var act = s_t45bDialog; // static guard: null outside T45b tests
            if (act is null) return;
            s_t45bShown++;
            var d = (Window)s;
            d.Dispatcher.BeginInvoke(new Action(() => act(d)), DispatcherPriority.Background);
        }));
    }

    // clickIdx: 0 Cancel, 1 Save, 2 Discard; null = close with X.
    private static T45bCtx T45bRealDialog(int? clickIdx, out int shown)
    {
        Assert.NotNull(s_unsavedType);
        T45bHook();
        s_t45bShown = 0;
        string[] ids = { "Edt.Dlg.Unsaved.Stay", "Edt.Dlg.Unsaved.Save", "Edt.Dlg.Unsaved.Discard" };
        s_t45bDialog = d =>
        {
            if (clickIdx is null) { d.Close(); return; }
            var b = (Button)Find(d, ids[clickIdx.Value])!;
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
        };
        try
        {
            using var ui = new UiSession();
            var x = T45bOpen(ui, null);
            T45bClose(ui, x.C.Window);
            shown = s_t45bShown;
            return x;
        }
        finally { s_t45bDialog = null; }
    }

    [Fact]
    public void T45b_RealDialog_Save_SavesAndCloses()
    {
        var x = T45bRealDialog(1, out var shown);
        Assert.Equal(1, shown);
        Assert.True(x.C.Fs.Files.ContainsKey(T45Path));
        Assert.True(x.Closed[0]);
    }

    [Fact]
    public void T45b_RealDialog_Discard_ClosesWithoutSaving()
    {
        var x = T45bRealDialog(2, out var shown);
        Assert.Equal(1, shown);
        Assert.Empty(x.C.Fs.Files);
        Assert.True(x.Closed[0]);
    }

    [Fact]
    public void T45b_RealDialog_CancelButton_WindowStays()
    {
        var x = T45bRealDialog(0, out var shown);
        Assert.Equal(1, shown);
        Assert.Empty(x.C.Fs.Files);
        Assert.False(x.Closed[0]);
    }

    [Fact]
    public void T45b_RealDialog_ClosedWithX_IsCancel_WindowStays()
    {
        var x = T45bRealDialog(null, out var shown);
        Assert.Equal(1, shown);
        Assert.Empty(x.C.Fs.Files);
        Assert.False(x.Closed[0]);
    }

    [Fact]
    public void T45b_RealDialog_StayIsEscButton_NoDefault()
    {
        // T1004: Esc = Stay, no default button. Inspect the dialog while shown, then close it.
        Assert.NotNull(s_unsavedType);
        T45bHook();
        s_t45bShown = 0;
        bool isDefault = false, isCancel = false, saveIsDefault = true;
        s_t45bDialog = d =>
        {
            var cancel = (Button)Find(d, "Edt.Dlg.Unsaved.Stay")!;
            var save = (Button)Find(d, "Edt.Dlg.Unsaved.Save")!;
            isDefault = cancel.IsDefault; isCancel = cancel.IsCancel; saveIsDefault = save.IsDefault;
            d.Close();
        };
        int shownAtClose;
        try
        {
            using var ui = new UiSession();
            var x = T45bOpen(ui, null);
            T45bClose(ui, x.C.Window);
            // T423: Dispose closes the still-open dirty editor again (real prompt); count only the close under test.
            shownAtClose = s_t45bShown;
        }
        finally { s_t45bDialog = null; }
        Assert.Equal(1, shownAtClose);
        Assert.False(isDefault, "Stay must not be the default button");
        Assert.True(isCancel, "Esc must map to Stay");
        Assert.False(saveIsDefault);
    }

    // ---- T45c RED: ForceClose / CloseAll (no unsaved prompt, recovery snapshot written for a dirty document) ----

    private sealed class T45cAdvancingClock : IEditorClock
    {
        private DateTimeOffset _now = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow { get { _now = _now.AddSeconds(61); return _now; } } // every read is past AutosaveService.Interval
    }

    private const string T45cRecoveryDir = @"C:\t45c-memory\recovery"; // in-memory only

    private static MethodInfo? T45cForceCloseMethod() => typeof(EditorWindow).GetMethod("ForceClose", BindingFlags.Instance | BindingFlags.Public, Type.EmptyTypes);
    private static MethodInfo? T45cCloseAllMethod() => typeof(EditorWindowOpener).GetMethod("CloseAll", BindingFlags.Instance | BindingFlags.Public, Type.EmptyTypes);

    private static void T45cPrepare(EditorWindow window, T45MemFs mem, Func<int> prompt, bool dirty)
    {
        const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
        typeof(EditorWindow).GetField("_autosave", NP)!.SetValue(window, new AutosaveService(mem, new T45cAdvancingClock(), T45cRecoveryDir));
        var seam = UnsavedSeam();
        Assert.NotNull(seam);
        seam!.SetValue(window, prompt);
        if (dirty)
        {
            var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", NP)!.GetValue(window)!;
            vm.MenuCommands["Add.Text"]!.Execute(null);
        }
    }

    // Opens a window (in-memory autosave fs, prompt counter returning Discard) and optionally dirties it.
    private static (EditorWindow Window, EditorDocument Doc, T45MemFs Mem, int[] Prompts, bool[] Closed) T45cOpen(UiSession ui, bool dirty)
    {
        var (w, doc) = OpenStudioWindow(ui);
        var window = (EditorWindow)w;
        var mem = new T45MemFs();
        var prompts = new int[1];
        var closed = new bool[1];
        ui.Invoke(() =>
        {
            T45cPrepare(window, mem, () => { prompts[0]++; return 2; }, dirty);
            window.Closed += (_, _) => closed[0] = true;
            return true;
        });
        if (dirty) Assert.False(ui.Invoke(() => doc.History.IsAtSavedPoint), "precondition: dirty");
        return (window, doc, mem, prompts, closed);
    }

    private static int T45cRecoveryCount(T45MemFs mem) =>
        mem.Files.Keys.Count(k => k.StartsWith(T45cRecoveryDir, StringComparison.OrdinalIgnoreCase) && k.EndsWith(".otheme", StringComparison.OrdinalIgnoreCase));

    private static void T45cForceClose(UiSession ui, EditorWindow w)
    {
        var m = T45cForceCloseMethod();
        Assert.NotNull(m);
        ui.Invoke(() => { m!.Invoke(w, null); w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
    }

    private static EditorWindowOpener T45cOpener() =>
        new(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };

    [Fact]
    public void T45c_ForceClose_ExistsPublicVoidNoArgs()
    {
        var m = T45cForceCloseMethod();
        Assert.NotNull(m);
        Assert.Equal(typeof(void), m!.ReturnType);
    }

    [Fact]
    public void T45c_CloseAll_ExistsPublicVoidNoArgs_NotOnInterface()
    {
        var m = T45cCloseAllMethod();
        Assert.NotNull(m);
        Assert.Equal(typeof(void), m!.ReturnType);
        Assert.Null(typeof(OpenTurzx.App.ViewModels.IEditorWindowOpener).GetMethod("CloseAll"));
    }

    [Fact]
    public void T45c_ForceClose_DirtyWindow_ClosesWithoutPrompt()
    {
        using var ui = new UiSession();
        var x = T45cOpen(ui, dirty: true);
        T45cForceClose(ui, x.Window);
        Assert.Equal(0, x.Prompts[0]);
        Assert.True(x.Closed[0], "window must be closed");
    }

    [Fact]
    public void T45c_ForceClose_DirtyWindow_WritesRecoverySnapshot()
    {
        using var ui = new UiSession();
        var x = T45cOpen(ui, dirty: true);
        Assert.Equal(0, T45cRecoveryCount(x.Mem));
        T45cForceClose(ui, x.Window);
        Assert.True(x.Closed[0]);
        Assert.Equal(1, T45cRecoveryCount(x.Mem));
        Assert.DoesNotContain(x.Mem.Files.Keys, k => k.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void T45c_ForceClose_CleanWindow_ClosesWithoutPrompt_NoRecoveryFile()
    {
        using var ui = new UiSession();
        var x = T45cOpen(ui, dirty: false);
        T45cForceClose(ui, x.Window);
        Assert.Equal(0, x.Prompts[0]);
        Assert.True(x.Closed[0]);
        Assert.Equal(0, T45cRecoveryCount(x.Mem));
    }

    [Fact]
    public void T45c_NormalClose_DirtyWindow_StillPrompts_NoRecovery()
    {
        using var ui = new UiSession();
        var x = T45cOpen(ui, dirty: true);
        T45bClose(ui, x.Window);
        Assert.Equal(1, x.Prompts[0]);
        Assert.Equal(0, T45cRecoveryCount(x.Mem));
    }

    [Fact]
    public void T45c_CloseAll_SingleDirtyEditor_AfterThreeOpenNew_Closed_NoPrompt_ListEmpty_OneRecovery()
    {
        using var ui = new UiSession();
        var opener = T45cOpener();
        var mem = new T45MemFs();
        var prompts = new int[1];
        ui.Invoke(() =>
        {
            opener.OpenNew(); opener.OpenNew(); opener.OpenNew();
            foreach (var w in opener.Windows) T45cPrepare(w, mem, () => { prompts[0]++; return 2; }, dirty: true);
            return true;
        });
        Assert.Equal(1, ui.Invoke(() => opener.Windows.Count)); // user decision: only one editor window
        var m = T45cCloseAllMethod();
        Assert.NotNull(m);
        ui.Invoke(() => { m!.Invoke(opener, null); return true; });
        Assert.Equal(0, prompts[0]);
        Assert.Equal(0, ui.Invoke(() => opener.Windows.Count));
        Assert.Equal(1, T45cRecoveryCount(mem));
    }

    [Fact]
    public void T45c_CloseAll_ZeroEditors_NoOp_AndDoubleCallSafe()
    {
        using var ui = new UiSession();
        var opener = T45cOpener();
        var m = T45cCloseAllMethod();
        Assert.NotNull(m);
        ui.Invoke(() => { m!.Invoke(opener, null); return true; });
        Assert.Equal(0, ui.Invoke(() => opener.Windows.Count));
        ui.Invoke(() => { opener.OpenNew(); return true; });
        Assert.Equal(1, ui.Invoke(() => opener.Windows.Count));
        ui.Invoke(() => { m!.Invoke(opener, null); m.Invoke(opener, null); return true; });
        Assert.Equal(0, ui.Invoke(() => opener.Windows.Count));
    }

    [Fact]
    public void T45c_ForceClose_NeverConsultsPrompt_EvenIfItWouldCancel()
    {
        // Prompt-open edge: Closing after ForceClose must not consult the seam; a cancelling prompt cannot keep the window open.
        using var ui = new UiSession();
        var x = T45cOpen(ui, dirty: true);
        var cancelCalls = new int[1];
        ui.Invoke(() => { UnsavedSeam()!.SetValue(x.Window, (Func<int>)(() => { cancelCalls[0]++; return 0; })); return true; });
        T45cForceClose(ui, x.Window);
        Assert.Equal(0, cancelCalls[0]);
        Assert.True(x.Closed[0]);
    }

    private static string? T45cLangDir()
    {
        for (var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var p = System.IO.Path.Combine(d.FullName, "lang");
            if (System.IO.Directory.Exists(p) && System.IO.File.Exists(System.IO.Path.Combine(p, "en.json"))) return p;
        }
        return null;
    }

    [Fact]
    public void T45c_OrphanKeys_EdtCloseTitleAndMsg_RemovedFromAllPacks()
    {
        var dir = T45cLangDir();
        Assert.NotNull(dir);
        var packs = System.IO.Directory.GetFiles(dir!, "*.json");
        Assert.True(packs.Length >= 10, "expected the 10 shipped packs, found " + packs.Length);
        foreach (var f in packs)
        {
            var text = System.IO.File.ReadAllText(f);
            Assert.DoesNotContain("\"edt.close.title\"", text);
            Assert.DoesNotContain("\"edt.close.msg\"", text);
        }
    }

    // ---- T47 RED: layer list order (topmost z at top), display names, drag reorder via DropLayer seam ----
    private static string[] RowTags(UiSession ui, Window window) => ui.Invoke(() =>
    {
        var tags = new List<string>();
        for (var n = 0; Find(window, "Edt.Layers." + n) is ListBoxItem item; n++) tags.Add((string)item.Tag);
        return tags.ToArray();
    });

    private static string[] RowNames(UiSession ui, Window window) => ui.Invoke(() =>
    {
        var names = new List<string>();
        for (var n = 0; Find(window, "Edt.Layers." + n) is ListBoxItem; n++)
        {
            var kind = Find(window, "Edt.Layers." + n + ".Kind")!;
            names.Add(((TextBlock)((Panel)kind.Parent).Children[0]).Text);
        }
        return names.ToArray();
    });

    private static void DropLayer(UiSession ui, Window window, string moving, string target, bool above) => ui.Invoke(() =>
    {
        var m = window.GetType().GetMethod("DropLayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(m);
        m!.Invoke(window, new object[] { moving, target, above });
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return true;
    });

    private static string[] DocIds(UiSession ui, EditorDocument document) => ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray());

    private static (Window Window, EditorDocument Doc, string[] Ids) ThreeLayers(UiSession ui)
    {
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        return (window, document, ids);
    }

    [Fact]
    public void T47_LayerList_ListsTopmostZFirst_ReverseOfDocOrder()
    {
        using var ui = new UiSession();
        var (window, _, ids) = ThreeLayers(ui);
        Assert.Equal(ids.Reverse().ToArray(), RowTags(ui, window));
    }

    [Fact]
    public void T47_LayerList_AllowsDrop()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        Assert.True(ui.Invoke(() => ((ListBox)Find(window, "Edt.Layers")!).AllowDrop));
    }

    [Fact]
    public void T47_RowName_IsDisplayName_NeverRawId_AndTitleWins()
    {
        using var ui = new UiSession();
        var (window, document, ids) = ThreeLayers(ui);
        var names = RowNames(ui, window);
        var tags = RowTags(ui, window);
        Assert.Equal(3, names.Length);
        for (var i = 0; i < 3; i++)
        {
            Assert.False(string.IsNullOrWhiteSpace(names[i]));
            Assert.NotEqual(tags[i], names[i]);
        }
        ui.Invoke(() => { document.Find(ids[1])!.Title = "  Mine  "; document.Find(ids[2])!.Title = "   "; return true; });
        DropLayer(ui, window, ids[0], ids[2], true); // forces a row rebuild
        var after = RowNames(ui, window);
        var tags2 = RowTags(ui, window);
        Assert.Equal("Mine", after[Array.IndexOf(tags2, ids[1])]);
        var blank = after[Array.IndexOf(tags2, ids[2])];
        Assert.False(string.IsNullOrWhiteSpace(blank)); // whitespace title falls through to the kind name
        Assert.NotEqual(ids[2], blank);
    }

    [Fact]
    public void T47_RowName_UpdatesOnRename()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddTextViaDropdown(ui, window);
        ui.Invoke(() => { document.Selection.SelectOnly(document.Elements[0].Id); return true; });
        RunToolbarDialog(ui, window, "Edit", "Edt.Tb.Edit.Rename", "Edt.Dlg.TextPrompt", w =>
        {
            ((TextBox)Find(w, "Edt.Dlg.TextPrompt.Text")!).Text = "T47 Renamed";
            ClickDialogButton(w, "Edt.Dlg.TextPrompt.Ok");
        });
        Assert.Equal("T47 Renamed", RowNames(ui, window)[0]);
    }

    [Theory]
    [InlineData(0, 2, true, new[] { 1, 2, 0 })]   // a above c (c is on top) -> a topmost
    [InlineData(2, 0, false, new[] { 2, 0, 1 })]  // c below a (a is bottom) -> c bottommost
    [InlineData(0, 1, true, new[] { 1, 0, 2 })]   // a above b -> a directly over b
    [InlineData(2, 1, false, new[] { 0, 2, 1 })]  // c below b
    public void T47_DropLayer_AboveBelowTarget_ReordersDoc_OneUndoStep_ListRefreshed_SelectionKept(int mov, int tgt, bool above, int[] expected)
    {
        using var ui = new UiSession();
        var (window, document, ids) = ThreeLayers(ui);
        ui.Invoke(() => { document.Selection.SelectOnly(ids[mov]); return true; });
        var depth = ui.Invoke(() => document.History.UndoDepth);

        DropLayer(ui, window, ids[mov], ids[tgt], above);

        var want = expected.Select(i => ids[i]).ToArray();
        Assert.Equal(want, DocIds(ui, document));
        Assert.Equal(depth + 1, ui.Invoke(() => document.History.UndoDepth));
        Assert.Equal(want.Reverse().ToArray(), RowTags(ui, window));
        Assert.Equal(new[] { ids[mov] }, ui.Invoke(() => document.Selection.Ids.ToArray()));

        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.Equal(ids, DocIds(ui, document));
        Assert.Equal(ids.Reverse().ToArray(), RowTags(ui, window));
    }

    [Theory]
    [InlineData(0, 0, true)]    // on itself
    [InlineData(1, 1, false)]
    [InlineData(1, 2, false)]   // b below c: already there
    [InlineData(2, 1, true)]    // c above b: already there
    public void T47_DropLayer_NoOps_AddNoUndoStep(int mov, int tgt, bool above)
    {
        using var ui = new UiSession();
        var (window, document, ids) = ThreeLayers(ui);
        var depth = ui.Invoke(() => document.History.UndoDepth);
        DropLayer(ui, window, ids[mov], ids[tgt], above);
        Assert.Equal(ids, DocIds(ui, document));
        Assert.Equal(depth, ui.Invoke(() => document.History.UndoDepth));
    }

    [Fact]
    public void T47_DropLayer_StaleIds_AreIgnored()
    {
        using var ui = new UiSession();
        var (window, document, ids) = ThreeLayers(ui);
        var depth = ui.Invoke(() => document.History.UndoDepth);
        DropLayer(ui, window, "gone", ids[0], true);
        DropLayer(ui, window, ids[0], "gone", false);
        Assert.Equal(ids, DocIds(ui, document));
        Assert.Equal(depth, ui.Invoke(() => document.History.UndoDepth));
    }

    [Fact]
    public void T47_DropLayer_SingleElement_NoOp()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddTextViaDropdown(ui, window);
        var id = ui.Invoke(() => document.Elements[0].Id);
        DropLayer(ui, window, id, id, true);
        Assert.Equal(new[] { id }, RowTags(ui, window));
    }

    [Fact]
    public void T47_DropLayer_MultiSelection_MovesSetKeepingRelativeOrder_OneUndoStep()
    {
        using var ui = new UiSession();
        var (window, document, ids) = ThreeLayers(ui);
        ui.Invoke(() => { document.Selection.SelectOnly(ids[0]); document.Selection.Toggle(ids[1]); return true; });
        var depth = ui.Invoke(() => document.History.UndoDepth);
        DropLayer(ui, window, ids[0], ids[2], true); // a and b both go above c (topmost)
        Assert.Equal(new[] { ids[2], ids[0], ids[1] }, DocIds(ui, document));
        Assert.Equal(depth + 1, ui.Invoke(() => document.History.UndoDepth));
        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.Equal(ids, DocIds(ui, document));
    }

    [Fact]
    public void T47_DropLayer_HiddenElement_StillMoves_AndRowIdsStayContiguous()
    {
        using var ui = new UiSession();
        var (window, document, ids) = ThreeLayers(ui);
        ui.Invoke(() => { document.Execute(new SetVisibleCommand(ids[0], false)); return true; });
        DropLayer(ui, window, ids[0], ids[2], true);
        Assert.Equal(ids[0], ui.Invoke(() => document.Elements[^1].Id));
        Assert.False(ui.Invoke(() => document.Find(ids[0])!.Visible));
        Assert.Equal(3, RowTags(ui, window).Length);
        Assert.Null(ui.Invoke(() => Find(window, "Edt.Layers.3")));
    }

    // ---- T48 RED: selecting one element scrolls its layer row into view (old SyncList); F2 with a row focused renames ----
    private static string[] T48Open(UiSession ui, out Window window, out EditorDocument document, int count = 60)
    {
        (window, document) = OpenStudioWindow(ui);
        var w = window;
        var d = document;
        // T716: add layers directly to the document (same element type, order and ids as the dropdown path).
        // Replicates EditorViewModel Add("Add.Text"): OpenLabelElement, Text="Input Text", Font.Align="center",
        // centred on canvas via AddCentred, executed through AddElementCommand.
        ui.Invoke(() =>
        {
            var canvas = d.Model.Canvas;
            for (var n = 0; n < count; n++)
            {
                // Same element as Make("label", 120, 100, null) + Add("Add.Text"): factory defaults give Font/Kind/Id.
                OpenElement el = ElementFactory.Create(d, "label")!;
                el.X = 120;
                el.Y = 100;
                ((OpenLabelElement)el).Text = "Input Text";
                ((OpenLabelElement)el).Font.Align = "center";
                // AddCentred: origin/box at X,Y before re-centring; ElementGeometry uses the element's own X/Y.
                var (ox, oy) = ElementGeometry.Origin(el, null);
                var (bw, bh) = ElementGeometry.BoxSize(el, null);
                el.X = (int)Math.Round((canvas.Width - bw) / 2 - (ox - el.X));
                el.Y = (int)Math.Round((canvas.Height - bh) / 2 - (oy - el.Y));
                d.Execute(new AddElementCommand(el));
            }
            return true;
        });
        // The dropdown path refreshed the layer list per add (OnToolbarClick); direct adds need one refresh.
        ui.Invoke(() => { w.GetType().GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null); return true; });
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        return ui.Invoke(() => d.Elements.Select(e => e.Id).ToArray());
    }

    // Selection has no change event; the window re-syncs rows in RefreshAll (canvas input calls the same refresh).
    private static void T48Select(UiSession ui, Window window, EditorDocument document, params string[] picks) => ui.Invoke(() =>
    {
        document.Selection.Clear();
        foreach (var id in picks) document.Selection.Toggle(id);
        window.GetType().GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return true;
    });

    private static ScrollViewer T48Scroller(Window window)
    {
        var list = (ListBox)window.FindName("LayersList");
        Assert.NotNull(list);
        ScrollViewer? sv = null;
        void Walk(DependencyObject o)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o) && sv is null; i++)
            {
                var c = VisualTreeHelper.GetChild(o, i);
                if (c is ScrollViewer s) sv = s; else Walk(c);
            }
        }
        Walk(list);
        Assert.NotNull(sv);
        return sv!;
    }

    // True when the row of element id is realized and lies inside the list viewport.
    private static bool T48RowInView(UiSession ui, Window window, string id) => ui.Invoke(() =>
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var list = (ListBox)window.FindName("LayersList");
        var sv = T48Scroller(window);
        var item = list.Items.Cast<object>().OfType<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == id);
        Assert.NotNull(item);
        if (!item!.IsLoaded || !item.IsVisible) return false;
        // pixels: ViewportHeight/VerticalOffset are item counts when CanContentScroll=true, so use ActualHeight.
        var top = item.TransformToAncestor(sv).Transform(new Point(0, 0)).Y;
        return top >= 0 && top + item.ActualHeight <= sv.ActualHeight;
    });

    [Fact]
    public void T48_SelectLastRowFromDocument_ScrollsRowIntoView_AndBackAgain()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document);
        Assert.Equal(60, ids.Length);
        Assert.True(ui.Invoke(() => T48Scroller(window).ScrollableHeight) > 0);

        // topmost z is the top row, so the first-added element is the bottom row.
        T48Select(ui, window, document, ids[0]);
        Assert.True(ui.Invoke(() => T48Scroller(window).VerticalOffset) > 0);
        Assert.True(T48RowInView(ui, window, ids[0]));

        T48Select(ui, window, document, ids[^1]);
        Assert.True(T48RowInView(ui, window, ids[^1]));
        // Only the group header row above the first element may stay scrolled out (offset counts rows).
        Assert.InRange(ui.Invoke(() => T48Scroller(window).VerticalOffset), 0, 1);
    }

    private static void T48Refresh(UiSession ui, Window window) => ui.Invoke(() =>
    {
        window.GetType().GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        return true;
    });

    [Fact]
    public void T48_RefreshWithSameSelection_DoesNotReScroll()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document);
        T48Select(ui, window, document, ids[0]);
        Assert.True(T48RowInView(ui, window, ids[0]));
        Assert.True(ui.Invoke(() => T48Scroller(window).VerticalOffset) > 0);

        ui.Invoke(() => { T48Scroller(window).ScrollToTop(); window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        Assert.Equal(0, ui.Invoke(() => T48Scroller(window).VerticalOffset));
        T48Refresh(ui, window); // same selection set: must not scroll again
        Assert.Equal(0, ui.Invoke(() => T48Scroller(window).VerticalOffset));
    }

    [Fact]
    public void T48_SelectionFromListItself_DoesNotProgrammaticallyScroll()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document);
        T48Select(ui, window, document, ids[^1]);
        // user path: scroll to a middle offset, click a fully visible row in the list (OnLayerSelectionChanged).
        var (before, picked) = ui.Invoke(() =>
        {
            var sv = T48Scroller(window);
            var list = (ListBox)window.FindName("LayersList");
            sv.ScrollToVerticalOffset(sv.ScrollableHeight / 2);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var row = list.Items.OfType<ListBoxItem>().First(i =>
            {
                if (!i.IsLoaded || !i.IsVisible) return false;
                var y = i.TransformToAncestor(sv).Transform(new Point(0, 0)).Y;
                return y >= 0 && y + i.ActualHeight <= sv.ActualHeight;
            });
            return (sv.VerticalOffset, (string)row.Tag);
        });
        Assert.True(before > 0);
        ui.Invoke(() =>
        {
            var list = (ListBox)window.FindName("LayersList");
            list.SelectedItem = list.Items.OfType<ListBoxItem>().First(i => (string)i.Tag == picked);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
        Assert.Equal(new[] { picked }, ui.Invoke(() => document.Selection.Ids.ToArray()));
        Assert.Equal(before, ui.Invoke(() => T48Scroller(window).VerticalOffset));
    }

    [Fact]
    public void T48_MultiSelection_DoesNotScroll()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document);
        T48Select(ui, window, document, ids[^1]);
        var before = ui.Invoke(() => T48Scroller(window).VerticalOffset);
        T48Select(ui, window, document, ids[0], ids[1]);
        Assert.Equal(2, ui.Invoke(() => document.Selection.Ids.Count));
        Assert.Equal(before, ui.Invoke(() => T48Scroller(window).VerticalOffset));
    }

    [Fact]
    public void T48_SelectionClearedAndRowScrolls_DoNotThrow()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document);
        T48Select(ui, window, document);
        Assert.Equal(0, ui.Invoke(() => document.Selection.Ids.Count));
        T48Select(ui, window, document, ids[0]);
        Assert.True(T48RowInView(ui, window, ids[0]));
    }

    [Fact]
    public void T48_NewElementAdded_RebuildBranch_ScrollsNewRowIntoView()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document);
        T48Select(ui, window, document, ids[0]);
        AddTextViaDropdown(ui, window);
        var added = ui.Invoke(() => document.Elements.Select(e => e.Id).Except(ids).Single());
        Assert.True(T48RowInView(ui, window, added));
    }

    [Fact]
    [Trait("Category", "Activation")]
    public void T48_F2_WithLayerRowFocused_RequestsRename()
    {
        using var ui = new UiSession();
        var ids = T48Open(ui, out var window, out var document, 3);
        var log = RecordActions(ui, window);
        T48Select(ui, window, document, ids[1]);
        var handled = ui.Invoke(() =>
        {
            var row = (ListBoxItem)Find(window, "Edt.Layers.0")!;
            Assert.NotNull(row);
            var device = new ScriptedKeyboard(ModifierKeys.None);
            var src = PresentationSource.FromVisual(window);
            var e = new KeyEventArgs(device, src!, Environment.TickCount, Key.F2) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            row.RaiseEvent(e); // source is the list row, not the window
            return e.Handled;
        });
        Assert.True(handled);
        Assert.Equal(new[] { "Edit.Rename" }, log.ToArray());
    }

    // ---- T49b RED: canvas context menu (old item set/order, wired to MenuCommands), sort by type ----

    private static readonly string[] T49Edit1 = { "Edit.Copy", "Edit.Cut", "Edit.Paste", "Edit.Duplicate", "Edit.Rename", "Edit.Delete" };
    private static readonly string[] T49Order = { "Edit.BringToFront", "Edit.BringForward", "Edit.SendBackward", "Edit.SendToBack", "Edit.SortByType" };
    private static readonly string[] T49Arrange =
        { "Align.Left", "Align.Centre", "Align.Right", "Align.Top", "Align.Middle", "Align.Bottom", "Align.DistributeH", "Align.DistributeV", "Align.SameWidth", "Align.SameHeight", "Align.SameSize" };
    private static readonly string[] T49Add =
        { "Add.Text", "Add.Data", "Add.StatusBar", "Add.DynamicBar", "Add.ArcBar", "Add.Needle", "Add.Chart", "Add.Clock", "Add.Weather", "Add.WeatherForecastRow", "Add.WeatherForecastCol", "Add.MoonPhase", "Add.Image", "Add.Animation" };

    private static ContextMenu T49Build(UiSession ui, Window window) => ui.Invoke(() => T49BuildRaw(window));

    // T271: UI-thread-only variant; must be called inside ui.Invoke (a nested ui.Invoke on the UI thread self-deadlocks until the 90 s bound).
    private static ContextMenu T49BuildRaw(Window window)
    {
        var m = typeof(EditorWindow).GetMethod("BuildCanvasContextMenu", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(m is not null, "EditorWindow.BuildCanvasContextMenu missing");
        return (ContextMenu)m!.Invoke(window, null)!;
    }

    private static List<string> T49Ids(ItemsControl menu) =>
        menu.Items.Cast<object>().Select(i => i is MenuItem mi ? AutomationProperties.GetAutomationId(mi) : "-").ToList();

    private static MenuItem T49Item(ItemsControl menu, string id) =>
        menu.Items.OfType<MenuItem>().Single(m => AutomationProperties.GetAutomationId(m) == id);

    private static bool T49Open(UiSession ui, Window window, Point viewportPos)
    {
        var m = typeof(EditorWindow).GetMethod("OpenCanvasContextMenu", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(m is not null, "EditorWindow.OpenCanvasContextMenu missing");
        return ui.Invoke(() =>
        {
            var r = (bool)m!.Invoke(window, new object[] { viewportPos })!;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return r;
        });
    }

    private static FrameworkElement T49Field(Window window, string name) =>
        (FrameworkElement)typeof(EditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    // Spreads the elements apart, returns the viewport point inside element index (default-context text boxes are 1x1 px at the origin, so +0.5).
    private static Point T49PointOn(UiSession ui, Window window, EditorDocument document, int index) =>
        ui.Invoke(() =>
        {
            for (var i = 0; i < document.Elements.Count; i++) { document.Elements[i].X = 10 + i * 120; document.Elements[i].Y = 10; }
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var image = T49Field(window, "CanvasImage");
            var zoom = image.ActualWidth / document.Model.Canvas.Width;
            var el = document.Elements[index];
            return image.TranslatePoint(new Point((el.X + 0.5) * zoom, (el.Y + 0.5) * zoom), T49Field(window, "Viewport"));
        });

    private static void T49Close(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            foreach (var host in new[] { T49Field(window, "Viewport"), T49Field(window, "CanvasImage") })
                if (host.ContextMenu is { IsOpen: true } cm) cm.IsOpen = false;
            return true;
        });

    [Fact]
    public void T49_CanvasMenu_HasOldItemsInOldOrder_WithSelection()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 1);

        var menu = T49Build(ui, window);

        var expected = T49Edit1.Select(k => "Edt.Ctx." + k).Concat(new[] { "-" })
            .Concat(T49Order.Select(k => "Edt.Ctx." + k)).Concat(new[] { "-", "Edt.Ctx.Arrange", "-", "Edt.Ctx.Add" }).ToList();
        Assert.Equal(expected, ui.Invoke(() => T49Ids(menu)));
        Assert.Equal(T49Arrange.Select(k => "Edt.Ctx." + k).ToList(), ui.Invoke(() => T49Ids(T49Item(menu, "Edt.Ctx.Arrange")).Where(i => i != "-").ToList()));
        Assert.Equal(T49Add.Select(k => "Edt.Ctx." + k).ToList(), ui.Invoke(() => T49Ids(T49Item(menu, "Edt.Ctx.Add")).Where(i => i != "-").ToList()));
    }

    [Fact]
    public void T49_CanvasMenu_NoSelection_OmitsArrangeSubmenu()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 0);
        ui.Invoke(() => { document.Selection.Clear(); return true; });

        var ids = ui.Invoke(() => T49Ids(T49BuildRaw(window)));

        Assert.DoesNotContain("Edt.Ctx.Arrange", ids);
        Assert.Contains("Edt.Ctx.Add", ids);
        Assert.Contains("Edt.Ctx.Edit.SortByType", ids);
    }

    [Fact]
    public void T49_CanvasMenu_ItemsMirrorCommandCanExecute_PasteDisabledWhenClipboardEmpty()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 1);
        InstallInMemoryClipboard(ui, window);
        var menu = T49Build(ui, window);

        var (mismatch, withCommand, paste, cut) = ui.Invoke(() =>
        {
            var items = menu.Items.OfType<MenuItem>().Where(m => m.Command is not null).ToList();
            return (items.Where(m => m.IsEnabled != m.Command!.CanExecute(m.CommandParameter)).Select(m => AutomationProperties.GetAutomationId(m)).ToList(),
                items.Count, T49Item(menu, "Edt.Ctx.Edit.Paste").IsEnabled, T49Item(menu, "Edt.Ctx.Edit.Cut").IsEnabled);
        });
        Assert.Empty(mismatch);
        Assert.Equal(11, withCommand);
        Assert.False(paste);
        Assert.True(cut);
    }

    [Fact]
    public void T49_CanvasMenu_ItemCommand_RunsMenuCommand_BringToFront()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        var menu = T49Build(ui, window);

        ui.Invoke(() =>
        {
            var item = T49Item(menu, "Edt.Ctx.Edit.BringToFront");
            Assert.True(item.Command!.CanExecute(item.CommandParameter));
            item.Command.Execute(item.CommandParameter);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });

        Assert.Equal(new[] { ids[1], ids[2], ids[0] }, ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray()));
    }

    [Fact]
    public void T49_CanvasMenu_SortByType_ReordersByBand_OneUndoStep_ThenDisabled()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        AddThreeAndSelect(ui, window, document, 1);
        OpenDropdown(ui, window, "Add");
        InvokeItem(ui, window, "Edt.Tb.Add.Chart");
        var before = ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray());
        Assert.Equal(4, before.Length);
        var menu = T49Build(ui, window);
        var depth = ui.Invoke(() => document.History.UndoDepth);

        ui.Invoke(() =>
        {
            var item = T49Item(menu, "Edt.Ctx.Edit.SortByType");
            Assert.True(item.IsEnabled);
            item.Command!.Execute(item.CommandParameter);
            return true;
        });

        // chart (band 2) sorts before the three labels (band 3)
        Assert.Equal(before[3], ui.Invoke(() => document.Elements[0].Id));
        Assert.Equal(depth + 1, ui.Invoke(() => document.History.UndoDepth));
        Assert.False(ui.Invoke(() => T49Item(T49BuildRaw(window), "Edt.Ctx.Edit.SortByType").IsEnabled));
        Assert.True(ui.Invoke(() => document.History.Undo()));
        Assert.Equal(before, ui.Invoke(() => document.Elements.Select(e => e.Id).ToArray()));
    }

    [Fact]
    public void T49_RightClickOnUnselectedElement_SelectsOnlyIt_AndOpensMenu()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        var p = T49PointOn(ui, window, document, 2);

        Assert.True(T49Open(ui, window, p));

        var diag = ui.Invoke(() =>
        {
            var img = T49Field(window, "CanvasImage");
            var back = T49Field(window, "Viewport").TranslatePoint(p, img);
            return $"p={p} imgW={img.ActualWidth} canvasW={document.Model.Canvas.Width} back={back} els=" +
                string.Join(";", document.Elements.Select(e => $"{e.Id}@{e.X},{e.Y} org={OpenTurzx.Editor.ElementGeometry.Origin(e)} sz={OpenTurzx.Editor.ElementGeometry.BoxSize(e)} vis={e.Visible}"));
        });
        Assert.True(new[] { ids[2] }.SequenceEqual(ui.Invoke(() => document.Selection.Ids.ToArray())), diag);
        Assert.True(ui.Invoke(() => T49Field(window, "Viewport").ContextMenu?.IsOpen == true || T49Field(window, "CanvasImage").ContextMenu?.IsOpen == true));
        T49Close(ui, window);
    }

    [Fact]
    public void T49_RightClickInsideLabelText_NotAtOrigin_SelectsIt_AndOpensMenu()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        T49PointOn(ui, window, document, 2);
        var p = ui.Invoke(() =>
        {
            var ctx = new OpenTurzx.Core.Render.RenderGeometryContext((OpenTurzx.Core.Render.ITextRasterizer)T49Private(window, "_text"), null, DateTime.Now);
            var el = document.Elements[2];
            if (el is OpenTurzx.Core.OpenTheme.OpenLabelElement lbl) lbl.Text = "Visible label text";
            var (w, h) = OpenTurzx.Editor.ElementGeometry.BoxSize(el, ctx);
            Assert.True(w > 4 && h > 4, $"measured box too small {w}x{h}");
            var image = T49Field(window, "CanvasImage");
            var zoom = image.ActualWidth / document.Model.Canvas.Width;
            return image.TranslatePoint(new Point((el.X + w / 2) * zoom, (el.Y + h / 2) * zoom), T49Field(window, "Viewport"));
        });

        Assert.True(T49Open(ui, window, p));

        Assert.True(new[] { ids[2] }.SequenceEqual(ui.Invoke(() => document.Selection.Ids.ToArray())));
        Assert.True(ui.Invoke(() => T49Field(window, "Viewport").ContextMenu?.IsOpen == true));
        T49Close(ui, window);
    }

    private static object T49Private(Window window, string name) =>
        typeof(EditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    [Fact]
    public void T49_RightClickInsideMultiSelection_KeepsSelection()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 0);
        ui.Invoke(() => { document.Selection.SetIds(new[] { ids[0], ids[1] }); return true; });
        var p = T49PointOn(ui, window, document, 1);

        Assert.True(T49Open(ui, window, p));

        Assert.Equal(new[] { ids[0], ids[1] }.OrderBy(x => x).ToArray(), ui.Invoke(() => document.Selection.Ids.OrderBy(x => x).ToArray()));
        T49Close(ui, window);
    }

    [Fact]
    public void T49_RightClickOnEmptyCanvas_KeepsSelection_AndStillOpensMenu()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var ids = AddThreeAndSelect(ui, window, document, 1);
        T49PointOn(ui, window, document, 0);
        var empty = ui.Invoke(() => T49Field(window, "CanvasImage").TranslatePoint(new Point(T49Field(window, "CanvasImage").ActualWidth - 2, T49Field(window, "CanvasImage").ActualHeight - 2), T49Field(window, "Viewport")));

        Assert.True(T49Open(ui, window, empty));

        Assert.Equal(new[] { ids[1] }, ui.Invoke(() => document.Selection.Ids.ToArray()));
        T49Close(ui, window);
    }

    [Fact]
    public void T49_LangKey_SortByType_ExistsInEveryPack_AndEnglishNonEmpty()
    {
        var dir = T45cLangDir();
        Assert.NotNull(dir);
        var packs = System.IO.Directory.GetFiles(dir!, "*.json");
        Assert.True(packs.Length >= 10, "expected the 10 shipped packs, found " + packs.Length);
        var missing = packs.Where(f => !System.IO.File.ReadAllText(f).Contains("\"edt.tb.edit.sorttype\"", StringComparison.Ordinal))
            .Select(f => System.IO.Path.GetFileName(f)).ToList();
        Assert.Empty(missing);
        using var en = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(System.IO.Path.Combine(dir!, "en.json")));
        Assert.True(en.RootElement.TryGetProperty("edt.tb.edit.sorttype", out var v));
        Assert.False(string.IsNullOrWhiteSpace(v.GetString()));
    }
    
    [Theory]
    [InlineData(0, 0, true)]
    [InlineData(1, 1, true)]
    [InlineData(3.9, 0, true)]
    [InlineData(4, 0, false)]
    [InlineData(0, -4, false)]
    [InlineData(10, 0, false)]
    public void T49_RightButton_ClickVsDragThreshold(double dx, double dy, bool click)
    {
        var down = new System.Windows.Point(100, 100);
        Assert.Equal(click, OpenTurzx.App.Views.EditorWindow.IsRightClick(down, new System.Windows.Point(100 + dx, 100 + dy)));
    }

    // ---- T51c2 RED: window-side status messages (all lookups at runtime: RED without compile error) ----

    private const BindingFlags C2All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private static string C2T(Window w, string key, params (string Name, object Value)[] args) => w.Dispatcher.Invoke(() =>
    {
        var t = (string)typeof(EditorWindow).GetMethod("T", C2All)!.Invoke(w, new object[] { key })!;
        foreach (var (n, v) in args) t = t.Replace("{" + n + "}", Convert.ToString(v, System.Globalization.CultureInfo.CurrentCulture));
        return t;
    });

    private static string? C2Msg(UiSession ui, Window w) => ui.Invoke(() => (Find(w, MessageId) as TextBlock)?.Text);

    private static void C2AssertShown(string? text, string key)
    {
        Assert.False(string.IsNullOrEmpty(text), key + ": Edt.Status.Message is empty");
        Assert.DoesNotContain("[!", text!);
    }

    private static EditorViewModel C2Vm(Window w) => (EditorViewModel)typeof(EditorWindow).GetField("_vm", C2All)!.GetValue(w)!;

    private static string C2TurFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "t51c2-" + Guid.NewGuid().ToString("N") + ".turtheme");
        var ring = new OpenTurzx.Core.Turtheme.TurthemeArchBar
        {
            TypeName = "ArchBar", Enabled = true, AcceptDataList = new List<string>(),
            MData = new TurthemeMData { DataName = "CPULOAD", QueueLen = 0, ShowUnit = false, Content = null, DataQueue = new List<string>() },
            StartPer = 50, TotalAngel = 270, ArchWidth = 11, Diameter = 100, OwnRevert = true, Round = true, TrBack = true,
            FrontAlpha = 0, BackAlpha = 128, UseBlock = true, SplitBlockWidth = 0, SplitBlankWidth = 0, UseGradient = true,
            GradientColor = new TurthemeColor(null, 0xFF00FF00L, 0, 0),
        };
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme("Ring", 960, 320, false, 30, new TurthemeItem[] { ring }), ms, "3.1.1.0");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private static void C2SetOpenPath(UiSession ui, Window w, Func<string?> picker)
    {
        var p = typeof(EditorWindow).GetProperty("OpenPathOverride", C2All);
        Assert.True(p is not null, "seam missing: EditorWindow.OpenPathOverride");
        ui.Invoke(() => { p!.SetValue(w, picker); return true; });
    }

    [Fact]
    public void T51c2_VmMessage_ReachesStatusBarMessage()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        ui.Invoke(() => { doc.Selection.SelectOnly(doc.Elements.Count > 0 ? doc.Elements[0].Id : AddOneLabel(window, doc)); return true; });
        ui.Invoke(() => { C2Vm(window).MenuCommands["Edit.Copy"]!.Execute(null); return true; });
        var text = C2Msg(ui, window);
        C2AssertShown(text, "copied");
        Assert.Equal(C2T(window, "edt.msg.copied", ("count", 1)), text);
    }

    private static string AddOneLabel(Window window, EditorDocument doc)
    {
        C2Vm(window).MenuCommands["Add.Text"]!.Execute(null);
        return doc.Elements[0].Id;
    }

    [Fact]
    public void T51c2_Saved_ShowsSavedMessageWithFileName()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1);
        ClickSave(c);
        Assert.True(ui.Invoke(() => c.Doc.History.IsAtSavedPoint));
        var text = MessageText(c);
        C2AssertShown(text, "saved");
        Assert.Contains("theme.otheme", text!);
        Assert.Equal(C2T(c.Window, "edt.msg.saved", ("file", "theme.otheme")), text);
    }

    [Fact]
    public void T51c2_FailedSave_ShowsSaveFailNotSaved()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1, failWrites: true);
        ClickSave(c);
        var text = MessageText(c) ?? "";
        Assert.Contains("disk full", text);
        Assert.NotEqual(C2T(c.Window, "edt.msg.saved", ("file", "theme.otheme")), text);
        C2AssertShown(C2T(c.Window, "edt.msg.saved", ("file", "theme.otheme")), "saved key must exist in lang/en.json");
    }

    // T681: Up/Down at the minimum editor width in every shipped language (so also the one with the longest toolbar
    // texts): each button is on the toolbar or in the "..." panel, and is not clipped. The popup is not opened.
    [Fact]
    public void EditorOrder_ToolbarUpDown_ReachableAndUnclipped_AtMinWidth_AllLanguages()
    {
        using var ui = new UiSession();
        var languages = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "lang"), "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f)!).OrderBy(t => t, StringComparer.Ordinal).ToList();
        Assert.True(languages.Count >= 2, "T681: shipped lang files missing");

        var upLabels = new HashSet<string>(StringComparer.Ordinal);
        // {l:T} labels read DialogHelper.T once at XAML load; the opener sets DialogHelper.Translate from its
        // LocalizationService before building the window. A live switch is not covered.
        var previousTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            foreach (var tag in languages)
            {
                var pack = new LocalizationService(new LocalizationOptions
                {
                    ShippedDir = Path.Combine(AppContext.BaseDirectory, "lang"),
                    Setting = tag,
                });
                var (window, _) = OpenStudioWindow(ui, pack);
                var (width, labels, problems) = ui.Invoke(() =>
                {
                    var w = (EditorWindow)window;
                    w.Width = w.MinWidth;
                    typeof(EditorWindow).GetMethod("OnLanguagePicked", C2All)!.Invoke(w, new object[] { tag });
                    w.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle); // runs the queued TbRemeasure
                    w.UpdateLayout();

                    var found = new List<string>();
                    var texts = new List<string>();
                    foreach (var id in new[] { "Edt.Tb.Up", "Edt.Tb.Down" })
                    {
                        var onBar = w.ToolbarLeft.Children.OfType<Button>().SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == id);
                        var inMore = w.MorePanel.Children.OfType<Button>().SingleOrDefault(b => AutomationProperties.GetAutomationId(b) == id);
                        var button = onBar ?? inMore;
                        if (button is null) { found.Add(id + ": neither on toolbar nor in overflow"); continue; }

                        FrameworkElement host = w.ToolbarBorder;
                        if (onBar is null)
                        {
                            if (w.MoreHost.Visibility != Visibility.Visible || !w.MoreBtn.IsEnabled) found.Add(id + ": in overflow but '...' not available");
                            AddOutside(found, "'...' button", w.MoreBtn, w.ToolbarBorder);
                            host = (FrameworkElement)w.MorePanel.Parent; // popup content, laid out without opening the popup
                            host.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                            host.Arrange(new Rect(host.DesiredSize));
                            host.UpdateLayout();
                        }

                        if (button.Visibility != Visibility.Visible) found.Add(id + ": not visible");
                        AddOutside(found, id, button, host);
                        var pending = new Stack<DependencyObject>();
                        pending.Push(button);
                        var textBlocks = 0;
                        while (pending.Count > 0)
                        {
                            var node = pending.Pop();
                            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Push(VisualTreeHelper.GetChild(node, i));
                            if (node is not TextBlock { Visibility: Visibility.Visible, Text.Length: > 0 } text) continue;
                            if (onBar is not null && !text.IsVisible) continue; // the closed popup is never IsVisible
                            textBlocks++;
                            texts.Add(id + "=" + text.Text);
                            AddOutside(found, id + " text '" + text.Text + "'", text, button);
                        }
                        // Toolbar buttons must show something; the localized name also covers compact (glyph only) buttons.
                        if (textBlocks == 0) found.Add(id + ": no visible label or glyph");
                        texts.Add(id + " name=" + AutomationProperties.GetName(button));
                    }
                    return (w.ActualWidth, texts, found);
                });

                Assert.Equal(800, width, 1);
                Assert.True(problems.Count == 0, $"T681 [{tag}]: " + string.Join("; ", problems));
                upLabels.Add(string.Join("|", labels));
                ui.Invoke(() => { window.Close(); return true; });
            }
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previousTranslate;
        }
        Assert.True(upLabels.Count > 1, "T681: toolbar labels did not change with the language");
    }

    // Records element as clipped when layout cut it or it extends beyond the container.
    private static void AddOutside(List<string> problems, string what, FrameworkElement element, FrameworkElement container)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0) { problems.Add(what + ": zero size"); return; }
        if (System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(element) is not null) problems.Add(what + ": layout clip");
        var box = element.TransformToAncestor(container).TransformBounds(new Rect(element.RenderSize));
        if (box.Left < -0.5 || box.Top < -0.5 || box.Right > container.ActualWidth + 0.5 || box.Bottom > container.ActualHeight + 0.5)
            problems.Add($"{what}: {box} outside {container.ActualWidth}x{container.ActualHeight}");
    }

    [Fact]
    public void T51c2_SavedMessage_SurvivesRefreshAndLanguageSwitch()
    {
        using var ui = new UiSession();
        var c = T45Open(ui, 1);
        ClickSave(c);
        C2AssertShown(MessageText(c), "saved");
        RefreshAllTwice(c);
        C2AssertShown(MessageText(c), "saved after refresh");
        ui.Invoke(() => { typeof(EditorWindow).GetMethod("OnLanguagePicked", C2All)!.Invoke(c.Window, new object[] { "de" }); return true; });
        var after = MessageText(c);
        C2AssertShown(after, "saved after language switch");
        Assert.Contains("theme.otheme", after!);
    }

    [Fact]
    public void T51c2_OpenFail_ShowsOpenFailMessage()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        var bad = Path.Combine(Path.GetTempPath(), "t51c2-bad-" + Guid.NewGuid().ToString("N") + ".turtheme");
        File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4 });
        try
        {
            C2SetOpenPath(ui, window, () => bad);
            ui.Invoke(() => { C2Vm(window).MenuCommands["File.Open"]!.Execute(null); return true; });
            Assert.True(ui.Invoke(() => window.IsVisible), "failed open must keep the window");
            var text = C2Msg(ui, window);
            C2AssertShown(text, "openfail");
            Assert.False(C2T(window, "edt.msg.openfail", ("file", "x")).StartsWith("[!"), "edt.msg.openfail missing in lang");
        }
        finally { File.Delete(bad); }
    }

    [Fact]
    public void T51c2_CancelledOpen_RaisesNothing()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        C2SetOpenPath(ui, window, () => null);
        ui.Invoke(() => { C2Vm(window).MenuCommands["File.Open"]!.Execute(null); return true; });
        Assert.Equal(string.Empty, C2Msg(ui, window) ?? "<missing Edt.Status.Message>");
    }

    [Fact]
    public void T51c2_Opened_ShownInReplacementWindow()
    {
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        var path = C2TurFile();
        try
        {
            ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
            var old = ui.Invoke(() => opener.Windows[0]);
            C2SetOpenPath(ui, old, () => path);
            ui.Invoke(() => { C2Vm(old).MenuCommands["File.Open"]!.Execute(null); return true; });
            var end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && !ui.Invoke(() => opener.Windows.Count == 1 && !ReferenceEquals(opener.Windows[0], old))) Thread.Sleep(50);
            var neu = ui.Invoke(() => opener.Windows.Count == 1 ? opener.Windows[0] : null);
            Assert.NotNull(neu);
            Assert.False(ReferenceEquals(neu, old));
            var text = C2Msg(ui, neu!);
            C2AssertShown(text, "opened");
            Assert.Contains(Path.GetFileNameWithoutExtension(path), text!);
        }
        finally { ui.Invoke(() => { opener.CloseAll(); return true; }); File.Delete(path); }
    }

    [Fact]
    public void T51c2_NewTheme_ShownInReplacementWindow()
    {
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        var oldW = NewThemeDialog.DeviceW;
        var oldH = NewThemeDialog.DeviceH;
        try
        {
            NewThemeDialog.DeviceW = 1920;
            NewThemeDialog.DeviceH = 480;
            ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
            var old = ui.Invoke(() => opener.Windows[0]);
            var seam = NewDialogSeam();
            Assert.NotNull(seam);
            Func<NewThemeDialog?> factory = () =>
            {
                var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
                d.Loaded += (_, _) =>
                {
                    ((TextBox)d.FindName("NameBox")).Text = "NewT";
                    ((RadioButton)d.FindName("OrientH")).IsChecked = true;
                    ((IInvokeProvider)new ButtonAutomationPeer((Button)d.FindName("OkBtn")).GetPattern(PatternInterface.Invoke)!).Invoke();
                };
                return d;
            };
            ui.Invoke(() => { seam!.SetValue(old, factory); return true; });
            ui.Invoke(() => { C2Vm(old).MenuCommands["File.New"]!.Execute(null); return true; });
            var end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && !ui.Invoke(() => opener.Windows.Count == 1 && !ReferenceEquals(opener.Windows[0], old))) Thread.Sleep(50);
            var neu = ui.Invoke(() => opener.Windows.Count == 1 ? opener.Windows[0] : null);
            Assert.NotNull(neu);
            var text = C2Msg(ui, neu!);
            C2AssertShown(text, "newtheme");
            Assert.Contains("1920", text!);
            Assert.Contains("480", text!);
        }
        finally
        {
            NewThemeDialog.DeviceW = oldW;
            NewThemeDialog.DeviceH = oldH;
            ui.Invoke(() => { opener.CloseAll(); return true; });
        }
    }

    [Fact]
    public void T51c2_LayerDrag_RaisesReordered_AndNoOpRaisesNothing()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        ui.Invoke(() => { for (var i = 0; i < 3; i++) C2Vm(window).MenuCommands["Add.Text"]!.Execute(null); return true; });
        var ids = ui.Invoke(() => doc.Elements.Select(e => e.Id).ToList());
        ui.Invoke(() => { doc.Selection.Clear(); (Find(window, MessageId) as TextBlock)!.Text = ""; return true; });
        var drop = typeof(EditorWindow).GetMethod("DropLayer", C2All)!;
        ui.Invoke(() => { drop.Invoke(window, new object[] { ids[0], ids[0], true }); return true; }); // no-op: same target
        ui.Invoke(() => { drop.Invoke(window, new object[] { "nope", ids[1], true }); return true; }); // unknown id
        Assert.Equal(string.Empty, C2Msg(ui, window) ?? "<missing>");
        ui.Invoke(() => { drop.Invoke(window, new object[] { ids[0], ids[2], true }); return true; });
        Assert.Equal(ids[0], ui.Invoke(() => doc.Elements[2].Id));
        var text = C2Msg(ui, window);
        C2AssertShown(text, "reordered");
        Assert.Equal(C2T(window, "edt.msg.reordered"), text);
    }

    [Fact]
    public void T51c2_ImgFail_And_FontSet_UseWindowFormatter()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        var m = typeof(EditorWindow).GetMethod("OnVmMessage", C2All);
        Assert.True(m is not null, "EditorWindow.OnVmMessage(string key, (string Name, object Value)[] args) does not exist yet");
        ui.Invoke(() => { m!.Invoke(window, new object[] { "edt.msg.imgfail", new (string, object)[] { ("file", "pic.png"), ("error", "bad data") } }); return true; });
        var text = C2Msg(ui, window);
        C2AssertShown(text, "imgfail");
        Assert.Contains("pic.png", text!);
        Assert.Contains("bad data", text!);
        ui.Invoke(() => { m!.Invoke(window, new object[] { "edt.msg.imgfail", new (string, object)[] { ("file", ""), ("error", "") } }); return true; }); // empty args: still one line, no crash
        C2AssertShown(C2Msg(ui, window), "imgfail empty args");
        ui.Invoke(() => { m!.Invoke(window, new object[] { "edt.msg.fontset", new (string, object)[] { ("family", "Consolas"), ("size", "14") } }); return true; });
        text = C2Msg(ui, window);
        C2AssertShown(text, "fontset");
        Assert.Contains("Consolas", text!);
        Assert.Contains("14", text!);
    }

    [Fact]
    public void T51c2_FontPicker_Commit_RaisesFontSet_UnchangedRaisesNothing()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        ui.Invoke(() => { C2Vm(window).MenuCommands["Add.Text"]!.Execute(null); doc.Selection.SelectOnly(doc.Elements[0].Id); return true; });
        ui.Invoke(() => { typeof(EditorWindow).GetMethod("RefreshAll", T51NP)!.Invoke(window, null); window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        var addMsg = C2Msg(ui, window);
        Assert.False(string.IsNullOrEmpty(addMsg), "Add.Text must show an added message");
        Assert.False(addMsg!.TrimEnd().EndsWith(":"), "added message must name the element: " + addMsg);
        var host = ui.Invoke(() => Find(window, "Edt.Prop.font"));
        Assert.NotNull(host);
        var edit = ui.Invoke(() => ((host as Border)?.Child as FrameworkElement)?.DataContext);
        Assert.NotNull(edit);
        var fam = edit!.GetType().GetProperty("FontFamilyName")!;
        var current = (string)fam.GetValue(edit)!;
        ui.Invoke(() => { fam.SetValue(edit, current); return true; }); // unchanged value
        Assert.Equal(addMsg, C2Msg(ui, window));
        var target = current == "Consolas" ? "Segoe UI" : "Consolas";
        ui.Invoke(() => { fam.SetValue(edit, target); return true; });
        var text = C2Msg(ui, window);
        C2AssertShown(text, "fontset");
        Assert.Contains(target, text!);
    }
    // ---- T51c iter4: window status == VM message formatted; delete name == layer row name ----

    private static EditorViewModel VmOf(Window w) =>
        (EditorViewModel)typeof(EditorWindow).GetField("_vm", T51NP)!.GetValue(w)!;

    private static string FormatMsg(Window w, string key, (string Name, object Value)[] args)
    {
        var t = (string)typeof(EditorWindow).GetMethod("T", T51NP)!.Invoke(w, new object[] { "edt.msg." + key })!;
        foreach (var (n, v) in args) t = t.Replace("{" + n + "}", Convert.ToString(v, System.Globalization.CultureInfo.CurrentCulture));
        return t;
    }

    [Fact]
    public void T51c4_Delete_raises_no_status_and_selects_previous()
    {
        using var ui = new UiSession();
        var (window, document, _) = ThreeLayers(ui);
        // Previous = element before the target in document order at delete time (EditorViewModel.cs:583-587).
        var (order, victim, expectedPrev) = ui.Invoke(() =>
        {
            var order = document.Elements.Select(e => e.Id).ToList();
            Assert.Equal(3, order.Count);
            return (order, order[1], order[0]);
        });
        ui.Invoke(() => { document.Selection.SelectOnly(victim); return true; });
        var before = ui.Invoke(() => (Find(window, MessageId) as TextBlock)?.Text) ?? "<missing>";
        ui.Invoke(() => { VmOf(window).MenuCommands["Edit.Delete"]!.Execute(null); return true; });
        var after = ui.Invoke(() => (Find(window, MessageId) as TextBlock)?.Text) ?? "<missing>";
        Assert.Equal(before, after);
        var remaining = ui.Invoke(() => document.Elements.Select(e => e.Id).ToList());
        Assert.DoesNotContain(victim, remaining);
        Assert.Equal(order.Count - 1, remaining.Count);
        var selected = ui.Invoke(() => document.Selection.Ids.ToList());
        Assert.Equal(new[] { expectedPrev }, selected);
    }

    [Fact]
    public void T51c4_Add_clock_status_equals_translated_vm_arg_no_window_override()
    {
        using var ui = new UiSession();
        var (window, document) = OpenStudioWindow(ui);
        var args = new List<(string Name, object Value)[]>();
        ui.Invoke(() =>
        {
            VmOf(window).MessageRaised += (k, a) => { if (k == "edt.msg.added") args.Add(a); };
            VmOf(window).MenuCommands["Add.Clock"]!.Execute(null);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return true;
        });
        var vmArgs = Assert.Single(args);
        Assert.Equal("name", Assert.Single(vmArgs).Name);
        Assert.False(string.IsNullOrWhiteSpace(Convert.ToString(vmArgs[0].Value)));
        var text = ui.Invoke(() => (Find(window, MessageId) as TextBlock)?.Text) ?? "<missing>";
        Assert.Equal(FormatMsg(window, "added", vmArgs), text);
    }

    // ---- T58 RED: background gate + BgPrompt overlay (runtime lookup) ----

    private static readonly string[] GatedIds = { "Edt.Save", "Edt.SaveAs", "Edt.Export", "Edt.ExportTur" };

    private static Window OpenBlankWindow(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenNew();
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        OpenerOf.AddOrUpdate(window, editor);
        return window;
    }

    private static bool? EnabledOf(UiSession ui, Window window, string id) =>
        ui.Invoke(() => Find(window, id) is { } el ? el.IsEnabled : (bool?)null);

    private static bool PromptShown(UiSession ui, Window window) =>
        ui.Invoke(() => Find(window, "Edt.BgPrompt") is { } el && el.IsVisible);

    [Fact]
    public void T58_BlankTheme_SaveSaveAsApply_AreDisabled_AndPromptIsShown()
    {
        using var ui = new UiSession();
        var window = OpenBlankWindow(ui);

        foreach (var id in GatedIds) Assert.Equal(false, EnabledOf(ui, window, id));
        Assert.True(PromptShown(ui, window), "Edt.BgPrompt must be visible on a blank theme");
        foreach (var id in new[] { "Edt.BgPrompt.Colour", "Edt.BgPrompt.Transparent", "Edt.BgPrompt.Image", "Edt.BgPrompt.Video" })
            Assert.NotNull(ui.Invoke(() => Find(window, id)));
    }

    [Fact]
    public void T58_BlankTheme_CtrlS_AndCtrlShiftS_AreInert()
    {
        using var ui = new UiSession();
        var window = OpenBlankWindow(ui);
        var log = RecordActions(ui, window);
        Assert.NotNull(ui.Invoke(() => Find(window, "Edt.BgPrompt")));

        Press(ui, window, Key.S, ModifierKeys.Control);
        Press(ui, window, Key.S, ModifierKeys.Control | ModifierKeys.Shift);

        Assert.DoesNotContain("File.Save", log);
        Assert.DoesNotContain("File.SaveAs", log);
    }

    [Fact]
    public void T58_PromptTransparentButton_EnablesGate_AndHidesPrompt()
    {
        using var ui = new UiSession();
        var window = OpenBlankWindow(ui);

        InvokeItem(ui, window, "Edt.BgPrompt.Transparent");

        foreach (var id in GatedIds) Assert.Equal(true, EnabledOf(ui, window, id));
        Assert.False(PromptShown(ui, window), "prompt must hide once a background exists");
    }

    [Fact]
    public void T58_UndoOfBackground_ReshowsPrompt_AndRedoHidesIt()
    {
        using var ui = new UiSession();
        var window = OpenBlankWindow(ui);
        InvokeItem(ui, window, "Edt.BgPrompt.Transparent");

        UiNavigation.InvokeControl(ui, window, "Edt.Undo");
        Assert.True(PromptShown(ui, window));
        foreach (var id in GatedIds) Assert.Equal(false, EnabledOf(ui, window, id));

        UiNavigation.InvokeControl(ui, window, "Edt.Redo");
        Assert.False(PromptShown(ui, window));
        foreach (var id in GatedIds) Assert.Equal(true, EnabledOf(ui, window, id));
    }

    [Fact]
    public void T58_OpenedTheme_HasNoPrompt_AndGateIsOpen()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);
        Assert.NotNull(ui.Invoke(() => Find(window, "Edt.BgPrompt")));

        foreach (var id in GatedIds) Assert.Equal(true, EnabledOf(ui, window, id));
        Assert.False(PromptShown(ui, window));
    }

    [Fact]
    public void T58_HiddenPrompt_IsCollapsed_SoItCannotSwallowCanvasMouse()
    {
        using var ui = new UiSession();
        var (window, _) = OpenStudioWindow(ui);

        var vis = ui.Invoke(() => (Visibility?)(Find(window, "Edt.BgPrompt")?.Visibility));
        Assert.Equal(Visibility.Collapsed, vis);
    }

    [Fact]
    public void T58_NewDialogDefaultBackground_ThroughRealNewPath_EnablesSave_HidesPrompt_AndModelIsOpaque202020()
    {
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        var oldW = NewThemeDialog.DeviceW;
        var oldH = NewThemeDialog.DeviceH;
        try
        {
            NewThemeDialog.DeviceW = 1920;
            NewThemeDialog.DeviceH = 480;
            ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
            var old = ui.Invoke(() => opener.Windows[0]);
            var seam = NewDialogSeam();
            Assert.NotNull(seam);
            Func<NewThemeDialog?> factory = () =>
            {
                var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
                d.Loaded += (_, _) =>
                {
                    ((TextBox)d.FindName("NameBox")).Text = "NewT";
                    ((RadioButton)d.FindName("OrientH")).IsChecked = true;
                    ((IInvokeProvider)new ButtonAutomationPeer((Button)d.FindName("OkBtn")).GetPattern(PatternInterface.Invoke)!).Invoke();
                };
                return d;
            };
            ui.Invoke(() => { seam!.SetValue(old, factory); return true; });
            ui.Invoke(() => { C2Vm(old).MenuCommands["File.New"]!.Execute(null); return true; });
            var end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && !ui.Invoke(() => opener.Windows.Count == 1 && !ReferenceEquals(opener.Windows[0], old))) Thread.Sleep(50);
            var neu = ui.Invoke(() => opener.Windows.Count == 1 ? opener.Windows[0] : null);
            Assert.NotNull(neu);

            Assert.Equal(true, EnabledOf(ui, neu!, "Edt.Save"));
            Assert.Equal(Visibility.Collapsed, ui.Invoke(() => (Visibility?)(Find(neu!, "Edt.BgPrompt")?.Visibility)));
            var bg = ui.Invoke(() => C2Vm(neu!).Document.Model.Background);
            Assert.Equal(9, bg.Length);
            Assert.Equal("#FF202020", bg.ToUpperInvariant()); // Q2=B default background
        }
        finally
        {
            NewThemeDialog.DeviceW = oldW;
            NewThemeDialog.DeviceH = oldH;
            ui.Invoke(() => { opener.CloseAll(); return true; });
        }
    }

    [Fact]
    public void T1108_JaCanvasHeightLabel_FitsOnOneLine_AndValueFieldsAligned()
    {
        var previousTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) d = d.Parent;
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "ja" });
            using var ui = new UiSession();
            var (w, _) = OpenStudioWindow(ui);
            ui.Invoke(() =>
            {
                OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = k => loc.Get(k);
                ((EditorWindow)w).Loc = loc;
                typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
                w.UpdateLayout();
                var props = (Panel)w.FindName("PropsHost");
                var rows = props.Children.OfType<DockPanel>().ToList();
                Assert.True(rows.Count >= 2);
                var labels = rows.Select(r => r.Children.OfType<TextBlock>().First()).ToList();
                var widthLbl = labels.First(t => t.Text == loc.Get("edt.prop.canvas.width"));
                var heightLbl = labels.First(t => t.Text == loc.Get("edt.prop.canvas.height"));

                // Both canvas width and canvas height labels must fit on a single line (ActualHeight <= ~24 px vs ~36+ px when wrapped).
                Assert.True(widthLbl.ActualHeight <= 24, $"ja canvas.width wrapped: height={widthLbl.ActualHeight:F1}, width={widthLbl.ActualWidth:F1}");
                Assert.True(heightLbl.ActualHeight <= 24, $"ja canvas.height wrapped: height={heightLbl.ActualHeight:F1}, width={heightLbl.ActualWidth:F1}");

                // All value fields in PropsHost remain left-aligned at the same X coordinate.
                var editorXs = rows.Select(r => r.Children.OfType<FrameworkElement>().ElementAt(1).TranslatePoint(new Point(0, 0), props).X).Distinct().ToList();
                Assert.Single(editorXs);
                return true;
            });
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previousTranslate;
        }
    }

    [Fact]
    [Trait("Category", "Screenshots")]
    public void T1108_Shot_JaLight()
    {
        var previousTranslate = OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate;
        try
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) d = d.Parent;
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "ja" });
            using var ui = new UiSession();
            var (w, _) = OpenStudioWindow(ui);
            ui.Invoke(() =>
            {
                OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = k => loc.Get(k);
                ((EditorWindow)w).Loc = loc;
                typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
                ThemeManager.Apply(ThemeMode.Light, w.Resources);
                w.UpdateLayout();
                var root = (FrameworkElement)w.Content;
                var width = (int)Math.Ceiling(root.ActualWidth);
                var height = (int)Math.Ceiling(root.ActualHeight);
                var back = new DrawingVisual();
                using (var dc = back.RenderOpen()) dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(back);
                bmp.Render(root);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "openturzx-shots");
                Directory.CreateDirectory(dir);
                using var file = File.Create(Path.Combine(dir, "T1108-ja-light.png"));
                png.Save(file);
                return true;
            });
        }
        finally
        {
            OpenTurzx.App.Editor.Infrastructure.DialogHelper.Translate = previousTranslate;
        }
    }

    [Fact]
    public void T1132_RequestClose_RestoresMinimized_FlashesWhenModalOpen_AndStaysOnCancel()
    {
        using var ui = new UiSession();
        var (w, doc) = OpenStudioWindow(ui);
        ui.Invoke(() =>
        {
            var ew = (EditorWindow)w;
            doc.History.MarkUnsaved();
            ew.WindowState = WindowState.Minimized;
            ew.UnsavedChoiceOverride = () => 0; // Stay
            Assert.False(ew.RequestClose());
            Assert.Equal(WindowState.Normal, ew.WindowState);
            Assert.True(ew.IsVisible);

            int flashed = 0;
            ew.FlashWindowOverride = _ => { flashed++; return true; };
            ew.UnsavedChoiceOverride = () =>
            {
                Assert.False(ew.RequestClose());
                return 0;
            };
            Assert.False(ew.RequestClose());
            Assert.Equal(1, flashed);

            ew.UnsavedChoiceOverride = () => 2; // Discard
            Assert.True(ew.RequestClose());
            return true;
        });
    }

    [Fact]
    public void T1129_ClosedEditorWindow_ClearsOwnUndoProvider()
    {
        using var ui = new UiSession();
        var (w, _) = OpenStudioWindow(ui);
        ui.Invoke(() =>
        {
            Assert.NotNull(OpenTurzx.App.Editor.Infrastructure.LiveEditBehavior.UndoProvider);
            w.Close();
            Assert.Null(OpenTurzx.App.Editor.Infrastructure.LiveEditBehavior.UndoProvider);
            return true;
        });
    }
}
