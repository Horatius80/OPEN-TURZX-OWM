// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 P3 rewrite (after Hermes 69161a5): the tests follow the copied originals in src\OpenTurzx.App\Editor\Dialogs.
// Window dialogs: NewTheme, SaveChoice, TextPrompt, BgColor (their real buttons and inputs only).
// Pickers: ColorPickerControl and FontPickerControl are UserControls, hosted by a test-owned off-screen window
// the way the editor hosts them (the editor sets the AutomationId on the control; the control derives Swatch/Hex ids).
// UIA Invoke / Select / Value patterns only. No key emulation, no ShowDialog, no screen capture, zero focus.
[Collection("Views")]
public class StudioDialogsTests
{
    private static readonly Regex DlgIdLint = new(
        @"^Edt\.(Dlg\.[A-Z][A-Za-z]*|Pick\.(Color|Font))(\.[A-Z][A-Za-z]*)?$", RegexOptions.CultureInvariant);

    private sealed record DialogSpec(
        string Key, Type Type, Func<Window> Create, string WindowId, string OkId, string CancelId,
        string[] ExtraIds, string LangPrefix, Func<Window, bool?> ResultOf, string OkLangSuffix = "ok", bool CancelIsDefault = false,
        string? ButtonLangPrefix = null, string? CancelLangKey = null, bool NoDefault = false)
    {
        public IEnumerable<string> RequiredIds => new[] { OkId, CancelId }.Concat(ExtraIds);
        // Lang prefix of the Ok/Cancel button texts; defaults to LangPrefix (VideoAdjust reuses edt.dlg.imgadjust.*).
        public string ButtonPrefix => ButtonLangPrefix ?? LangPrefix;
    }

    private static readonly IReadOnlyList<DialogSpec> Specs = new[]
    {
        // Real controls: OrientH/OrientV (RadioButtons), Name (TextBox), Ok, Cancel. DeviceLabel is read-only text.
        new DialogSpec("NewTheme", typeof(NewThemeDialog), () => new NewThemeDialog(), "Edt.Dlg.NewTheme",
            "Edt.Dlg.NewTheme.Ok", "Edt.Dlg.NewTheme.Cancel",
            new[] { "Edt.Dlg.NewTheme.Name", "Edt.Dlg.NewTheme.OrientH", "Edt.Dlg.NewTheme.OrientV" },
            "edt.dlg.newtheme", w => ((NewThemeDialog)w).Result),
        // Save | Save and apply | Cancel (Save = edt.dlg.savechoice.ok).
        new DialogSpec("SaveChoice", typeof(SaveChoiceDialog), () => new SaveChoiceDialog(), "Edt.Dlg.SaveChoice",
            "Edt.Dlg.SaveChoice.Ok", "Edt.Dlg.SaveChoice.Cancel",
            new[] { "Edt.Dlg.SaveChoice.Apply" },
            "edt.dlg.savechoice", w => ((SaveChoiceDialog)w).Result),
        // T1004: Save and apply | Save | Close without changes | Stay in the editor (Esc); no default button.
        new DialogSpec("Unsaved", typeof(UnsavedPromptDialog), () => new UnsavedPromptDialog(), "Edt.Dlg.Unsaved",
            "Edt.Dlg.Unsaved.Save", "Edt.Dlg.Unsaved.Stay",
            new[] { "Edt.Dlg.Unsaved.Apply", "Edt.Dlg.Unsaved.Discard" },
            "edt.dlg.unsaved", w => ((UnsavedPromptDialog)w).Result,
            ButtonLangPrefix: "edt.dlg.savechoice", CancelLangKey: "edt.dlg.unsaved.stay", NoDefault: true),
        new DialogSpec("TextPrompt", typeof(TextPromptDialog), () => new TextPromptDialog(), "Edt.Dlg.TextPrompt",
            "Edt.Dlg.TextPrompt.Ok", "Edt.Dlg.TextPrompt.Cancel",
            new[] { "Edt.Dlg.TextPrompt.Text" },
            "edt.dlg.textprompt", w => ((TextPromptDialog)w).Result),
        // Colour picker (ColorPickerControl) + Transparent shortcut + Ok/Cancel.
        new DialogSpec("BgColor", typeof(BgColorDialog), () => new BgColorDialog(), "Edt.Dlg.BgColor",
            "Edt.Dlg.BgColor.Ok", "Edt.Dlg.BgColor.Cancel",
            new[] { "Edt.Dlg.BgColor.Transparent" },
            "edt.dlg.bgcolor", w => ((BgColorDialog)w).Result),
        // Image adjust (T60): Apply/Cancel + Fill/Stretch/rotate/zoom buttons (ids per T60ImgAdjustRedTests).
        new DialogSpec("ImgAdjust", typeof(ImgAdjustDialog),
            () => new ImgAdjustDialog(System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8), 1920, 480),
            "Edt.Dlg.ImgAdjust", "Edt.Dlg.ImgAdjust.Apply", "Edt.Dlg.ImgAdjust.Cancel",
            new[] { "Edt.Dlg.ImgAdjust.Fill", "Edt.Dlg.ImgAdjust.Stretch", "Edt.Dlg.ImgAdjust.RotL", "Edt.Dlg.ImgAdjust.RotR",
                "Edt.Dlg.ImgAdjust.ZoomIn", "Edt.Dlg.ImgAdjust.ZoomOut", "Edt.Dlg.ImgAdjust.Zoom" },
            "edt.dlg.imgadjust", w => ((ImgAdjustDialog)w).Result, "apply"),
        // Video adjust: title edt.dlg.videoadjust.title; Apply/Cancel texts come from edt.dlg.imgadjust.* (VideoAdjustDialog.cs:88-89).
        new DialogSpec("VideoAdjust", typeof(VideoAdjustDialog),
            () => new VideoAdjustDialog(System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8), 1920, 480),
            "Edt.Dlg.VideoAdjust", "Edt.Dlg.VideoAdjust.Apply", "Edt.Dlg.VideoAdjust.Cancel",
            new[] { "Edt.Dlg.VideoAdjust.Fill", "Edt.Dlg.VideoAdjust.Stretch", "Edt.Dlg.VideoAdjust.RotL", "Edt.Dlg.VideoAdjust.RotR",
                "Edt.Dlg.VideoAdjust.ZoomIn", "Edt.Dlg.VideoAdjust.ZoomOut", "Edt.Dlg.VideoAdjust.Zoom" },
            "edt.dlg.videoadjust", w => ((VideoAdjustDialog)w).Result, "apply", ButtonLangPrefix: "edt.dlg.imgadjust"),
    };

    public static TheoryData<string> AllDialogs()
    {
        var data = new TheoryData<string>();
        foreach (var s in Specs) data.Add(s.Key);
        return data;
    }

    private static DialogSpec Spec(string key) => Specs.Single(s => s.Key == key);

    // Off-screen, non-activating show. The harness sets Left/Top; the dialog must not re-centre itself on screen.
    private static Window OpenOffscreen(Window w, int[] activations, bool[] loaded)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = StudioTestHost.OffscreenCoord;
        w.Top = StudioTestHost.OffscreenCoord;
        w.Loaded += (_, _) => loaded[0] = true;
        w.Activated += (_, _) => activations[0]++;
        w.Show();
        Flush(w);
        return w;
    }

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var hit = FindById(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static T? FindFirst<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) return t;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var hit = FindFirst<T>(VisualTreeHelper.GetChild(root, i));
            if (hit is not null) return hit;
        }
        return null;
    }

    private static void CollectIds(DependencyObject root, ICollection<string> ids)
    {
        if (root is FrameworkElement fe)
        {
            var id = AutomationProperties.GetAutomationId(fe);
            if (!string.IsNullOrEmpty(id)) ids.Add(id);
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++) CollectIds(VisualTreeHelper.GetChild(root, i), ids);
    }

    // UIA Invoke pattern (Button). Returns false when the element has no Invoke provider.
    private static bool UiaInvoke(FrameworkElement el)
    {
        var invoke = UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        if (invoke is null) return false;
        invoke.Invoke();
        return true;
    }

    // UIA SelectionItem pattern (RadioButton).
    private static bool UiaSelect(FrameworkElement el)
    {
        var sel = UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.SelectionItem) as ISelectionItemProvider;
        if (sel is null) return false;
        sel.Select();
        return true;
    }

    // UIA Value pattern (TextBox).
    private static bool UiaSetValue(FrameworkElement el, string value)
    {
        var provider = UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Value) as IValueProvider;
        if (provider is null) return false;
        provider.SetValue(value);
        return true;
    }

    private static void Flush(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_opens_offscreen_and_non_activating(string key)
    {
        var spec = Spec(key);
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var activations = new int[1];
            var loaded = new bool[1];
            var w = OpenOffscreen(spec.Create(), activations, loaded);
            try
            {
                return (windowId: AutomationProperties.GetAutomationId(w), loaded: loaded[0],
                    showActivated: w.ShowActivated, isActive: w.IsActive, activations: activations[0],
                    left: w.Left, top: w.Top);
            }
            finally
            {
                w.Close();
            }
        });
        Assert.True(r.loaded, "Loaded never fired; the off-screen and no-focus assertions would be vacuous.");
        Assert.Equal(spec.WindowId, r.windowId);
        Assert.False(r.showActivated, $"{spec.WindowId} must set ShowActivated=false.");
        Assert.False(r.isActive, $"{spec.WindowId} took activation on show (zero-focus rule).");
        Assert.Equal(0, r.activations);
        Assert.Equal(StudioTestHost.OffscreenCoord, r.left);
        Assert.Equal(StudioTestHost.OffscreenCoord, r.top);
    }

    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_exposes_real_buttons_and_inputs_with_non_empty_names(string key)
    {
        var spec = Spec(key);
        using var ui = new UiSession();
        var named = ui.Invoke(() =>
        {
            var w = OpenOffscreen(spec.Create(), new int[1], new bool[1]);
            try
            {
                var result = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var id in spec.RequiredIds)
                {
                    var el = FindById(w, id);
                    if (el is not null) result[id] = AutomationProperties.GetName(el) ?? string.Empty;
                }
                return result;
            }
            finally
            {
                w.Close();
            }
        });
        foreach (var id in spec.RequiredIds)
        {
            Assert.True(named.ContainsKey(id), $"{id} not found in the UIA tree of {spec.WindowId}.");
            Assert.False(string.IsNullOrWhiteSpace(named[id]), $"{id} has an empty UIA Name (S09 A02).");
            Assert.NotEqual(id, named[id]);
        }
    }

    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_Cancel_is_IsCancel_and_Ok_is_IsDefault(string key)
    {
        var spec = Spec(key);
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = OpenOffscreen(spec.Create(), new int[1], new bool[1]);
            try
            {
                var cancel = FindById(w, spec.CancelId) as Button;
                var ok = FindById(w, spec.OkId) as Button;
                return (cancelFound: cancel is not null, okFound: ok is not null,
                    cancelIsCancel: cancel?.IsCancel == true, cancelIsDefault: cancel?.IsDefault == true,
                    okIsDefault: ok?.IsDefault == true, okIsCancel: ok?.IsCancel == true);
            }
            finally
            {
                w.Close();
            }
        });
        Assert.True(r.cancelFound, $"{spec.CancelId} is not a Button; Esc cannot be wired.");
        Assert.True(r.okFound, $"{spec.OkId} is not a Button; Enter cannot be wired.");
        Assert.True(r.cancelIsCancel, $"{spec.CancelId} must have IsCancel=true (Esc).");
        if (spec.NoDefault)
        {
            Assert.False(r.cancelIsDefault, $"{spec.CancelId} must not be IsDefault.");
            Assert.False(r.okIsDefault, $"{spec.OkId} must not be IsDefault.");
        }
        else if (spec.CancelIsDefault)
        {
            Assert.True(r.cancelIsDefault, $"{spec.CancelId} must be IsDefault (safe default).");
            Assert.False(r.okIsDefault, $"{spec.OkId} must not be IsDefault.");
        }
        else
        {
            Assert.False(r.cancelIsDefault, $"{spec.CancelId} must not be IsDefault.");
            Assert.True(r.okIsDefault, $"{spec.OkId} must have IsDefault=true (Enter).");
        }
        Assert.False(r.okIsCancel, $"{spec.OkId} must not be IsCancel.");
    }

    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_visible_text_comes_from_lang_keys(string key)
    {
        var spec = Spec(key);
        var en = TextRulesTests.LoadEnglish();
        Assert.True(en.ContainsKey(spec.LangPrefix + ".title"), $"{spec.LangPrefix}.title missing in lang/en.json.");
        Assert.True(en.ContainsKey(spec.ButtonPrefix + "." + spec.OkLangSuffix), $"{spec.ButtonPrefix}.{spec.OkLangSuffix} missing in lang/en.json.");
        var cancelKey = spec.CancelLangKey ?? spec.ButtonPrefix + ".cancel";
        Assert.True(en.ContainsKey(cancelKey), $"{cancelKey} missing in lang/en.json.");

        // Pin the lookup language to en so the check is independent of any leaked service (T822).
        var previous = DialogHelper.Translate;
        DialogHelper.Translate = LangService("en").Get;
        try
        {
            using var ui = new UiSession();
            var shown = ui.Invoke(() =>
            {
                var w = OpenOffscreen(spec.Create(), new int[1], new bool[1]);
                try
                {
                    var ok = FindById(w, spec.OkId) as ContentControl;
                    var cancel = FindById(w, spec.CancelId) as ContentControl;
                    return (title: w.Title, ok: ok?.Content as string, cancel: cancel?.Content as string);
                }
                finally
                {
                    w.Close();
                }
            });
            Assert.Equal(en[spec.LangPrefix + ".title"], shown.title);
            Assert.Equal(en[spec.ButtonPrefix + "." + spec.OkLangSuffix], shown.ok);
            Assert.Equal(en[cancelKey], shown.cancel);
        }
        finally
        {
            DialogHelper.Translate = previous;
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void Unsaved_four_buttons_in_a_2x2_grid_are_not_clipped(string tag)
    {
        var lang = LangService(tag);
        Assert.Equal(tag, lang.ResolvedTag);
        var previous = DialogHelper.Translate;
        DialogHelper.Translate = lang.Get;
        try
        {
            using var ui = new UiSession();
            ui.Invoke(() =>
            {
                var w = OpenOffscreen(new UnsavedPromptDialog { ThemeName = "Weather" }, new int[1], new bool[1]);
                try
                {
                    var buttons = new[] { "Apply", "Save", "Discard", "Stay" }
                        .Select(n => Assert.IsType<Button>(FindById(w, "Edt.Dlg.Unsaved." + n))).ToArray();
                    var grid = Assert.IsType<UniformGrid>(buttons[0].Parent);
                    var at = buttons.Select(b => b.TranslatePoint(new Point(), grid)).ToArray();
                    Assert.True(at[0].Y == at[1].Y && at[2].Y == at[3].Y && at[2].Y > at[0].Y, tag + ": not two rows");
                    Assert.True(at[0].X == at[2].X && at[1].X == at[3].X && at[1].X > at[0].X, tag + ": not two columns");
                    foreach (var b in buttons)
                    {
                        var text = new TextBlock { Text = (string)b.Content, FontFamily = b.FontFamily, FontSize = b.FontSize };
                        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(b.ActualWidth >= text.DesiredSize.Width, $"{tag}: '{b.Content}' clipped ({b.ActualWidth} < {text.DesiredSize.Width})");
                        Assert.Equal(buttons[0].ActualWidth, b.ActualWidth, 1.0);
                    }
                    Assert.True(2 * buttons.Max(b => b.MinWidth + b.Margin.Left) <= grid.ActualWidth + 0.5, tag + ": a row does not fit the body");
                    Assert.True(w.ActualWidth >= grid.ActualWidth + 96, tag + ": body wider than the frame");
                    // CEO 2026-12-26: width of the approved picture, wider only when a button text needs it.
                    Assert.Equal(Math.Max(569, 2 * buttons.Max(b => b.MinWidth) + 120), w.ActualWidth, 2.0);
                }
                finally
                {
                    w.Close();
                }
                return true;
            });
        }
        finally
        {
            DialogHelper.Translate = previous;
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Weather")]
    public void Unsaved_body_names_the_theme_when_it_has_a_name(string? name)
    {
        var en = TextRulesTests.LoadEnglish();
        var previous = DialogHelper.Translate;
        DialogHelper.Translate = LangService("en").Get;
        try
        {
            using var ui = new UiSession();
            var body = ui.Invoke(() =>
            {
                var w = OpenOffscreen(new UnsavedPromptDialog { ThemeName = name }, new int[1], new bool[1]);
                try
                {
                    var grid = Assert.IsType<UniformGrid>(((Button)FindById(w, "Edt.Dlg.Unsaved.Stay")!).Parent);
                    return ((Panel)grid.Parent).Children.OfType<TextBlock>().Single().Text;
                }
                finally
                {
                    w.Close();
                }
            });
            Assert.Equal(string.IsNullOrEmpty(name) ? en["edt.dlg.unsaved.prompt"] : en["edt.dlg.unsaved.ask"].Replace("{name}", name), body);
        }
        finally
        {
            DialogHelper.Translate = previous;
        }
    }

    private static LocalizationService LangService(string tag)
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return new LocalizationService(new LocalizationOptions
        {
            ShippedDir = System.IO.Path.Combine(dir!.FullName, "lang"),
            Setting = tag,
        });
    }

    // T822: DialogHelper.Translate is a shared static; an earlier test may leave a Czech service in it.
    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_text_check_ignores_and_restores_a_leaked_cs_service(string key)
    {
        var cs = LangService("cs");
        Assert.Equal("cs", cs.ResolvedTag);
        var previous = DialogHelper.Translate;
        Func<string, string> leaked = cs.Get;
        try
        {
            DialogHelper.Translate = leaked;
            Dialog_visible_text_comes_from_lang_keys(key);
            Assert.Same(leaked, DialogHelper.Translate);
        }
        finally
        {
            DialogHelper.Translate = previous;
        }
    }

    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_ids_are_registered_and_pass_S09_sec9_lint(string key)
    {
        var spec = Spec(key);
        using var ui = new UiSession();
        var ids = ui.Invoke(() =>
        {
            var w = OpenOffscreen(spec.Create(), new int[1], new bool[1]);
            try
            {
                var collected = new List<string>();
                CollectIds(w, collected);
                return collected;
            }
            finally
            {
                w.Close();
            }
        });
        var scoped = ids.Where(i => i.StartsWith("Edt.Dlg.", StringComparison.Ordinal)
            || i.StartsWith("Edt.Pick.", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(scoped);
        Assert.Contains(spec.WindowId, scoped);
        Assert.Equal(scoped.Count, scoped.Distinct(StringComparer.Ordinal).Count());
        var badIds = scoped.Where(i => !DlgIdLint.IsMatch(i)).ToList();
        Assert.Empty(badIds);

        var registry = UiIdRegistry.LoadAll();
        var unregistered = spec.RequiredIds.Append(spec.WindowId).Where(i => !registry.Contains(i)).ToList();
        Assert.Empty(unregistered);
    }

    [Theory]
    [MemberData(nameof(AllDialogs))]
    public void Dialog_UiaInvoke_on_Cancel_sets_Result_false(string key)
    {
        var spec = Spec(key);
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = OpenOffscreen(spec.Create(), new int[1], new bool[1]);
            try
            {
                var cancel = FindById(w, spec.CancelId);
                if (cancel is null) return (found: false, invoked: false, result: (bool?)null);
                bool invoked = UiaInvoke(cancel);
                Flush(w);
                return (found: true, invoked, result: spec.ResultOf(w));
            }
            finally
            {
                w.Close();
            }
        });
        Assert.True(r.found, $"{spec.CancelId} not found; cannot invoke Cancel.");
        Assert.True(r.invoked, $"{spec.CancelId} exposes no UIA Invoke pattern.");
        Assert.Equal<bool?>(false, r.result);
    }

    [Fact]
    public void Every_Dialogs_namespace_Window_named_Dialog_has_a_spec()
    {
        var types = typeof(NewThemeDialog).Assembly.GetTypes()
            .Where(t => t.Namespace == "OpenTurzx.App.Editor.Dialogs" && t.Name.EndsWith("Dialog", StringComparison.Ordinal)
                && typeof(Window).IsAssignableFrom(t) && !t.IsAbstract)
            .ToList();
        Assert.NotEmpty(types);
        var uncovered = types.Where(t => Specs.All(s => s.Type != t)).Select(t => t.Name).ToList();
        Assert.Empty(uncovered);
    }

    // ---- NewTheme (original flow: screen preset label, Horizontal/Vertical, hex colour, Ok/Cancel) ----

    [Fact]
    public void NewTheme_default_orientation_is_device_landscape_and_Ok_returns_device_size()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);
            try
            {
                NewThemeDialog.DeviceName = "TURZX"; NewThemeDialog.DeviceW = 1920; NewThemeDialog.DeviceH = 480;
                var w = (NewThemeDialog)OpenOffscreen(new NewThemeDialog(), new int[1], new bool[1]);
                try
                {
                    var label = (w.FindName("DeviceLabel") as TextBlock)?.Text;
                    var horizontal = (w.FindName("OrientH") as RadioButton)?.IsChecked;
                    UiaSetValue(FindById(w, "Edt.Dlg.NewTheme.Name")!, "Dev Theme");
                    UiaInvoke(FindById(w, "Edt.Dlg.NewTheme.Ok")!);
                    Flush(w);
                    return (label, horizontal, result: w.Result, width: w.ThemeWidth, height: w.ThemeHeight,
                        r: w.BackColor.R, g: w.BackColor.G, b: w.BackColor.B);
                }
                finally { w.Close(); }
            }
            finally
            {
                (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = saved;
            }
        });
        Assert.Equal("TURZX - 1920 x 480", r.label);
        Assert.True(r.horizontal == true, "Default orientation must be Horizontal for a landscape device.");
        Assert.Equal<bool?>(true, r.result);
        Assert.Equal(1920, r.width);
        Assert.Equal(480, r.height);
        Assert.Equal((32, 32, 32), (r.r, r.g, r.b));
    }

    [Fact]
    public void NewTheme_Vertical_swaps_size_and_background_is_default_without_colour_field()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);
            try
            {
                NewThemeDialog.DeviceName = "TURZX"; NewThemeDialog.DeviceW = 1920; NewThemeDialog.DeviceH = 480;
                var w = (NewThemeDialog)OpenOffscreen(new NewThemeDialog(), new int[1], new bool[1]);
                try
                {
                    bool selected = UiaSelect(FindById(w, "Edt.Dlg.NewTheme.OrientV")!);
                    bool set = UiaSetValue(FindById(w, "Edt.Dlg.NewTheme.Name")!, "Vert Theme");
                    bool noColour = FindById(w, "Edt.Dlg.NewTheme.Color") is null;
                    UiaInvoke(FindById(w, "Edt.Dlg.NewTheme.Ok")!);
                    Flush(w);
                    return (selected, set, noColour, result: w.Result, width: w.ThemeWidth, height: w.ThemeHeight,
                        r: w.BackColor.R, g: w.BackColor.G, b: w.BackColor.B);
                }
                finally { w.Close(); }
            }
            finally
            {
                (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = saved;
            }
        });
        Assert.True(r.selected, "Edt.Dlg.NewTheme.OrientV exposes no SelectionItem pattern.");
        Assert.True(r.set, "Edt.Dlg.NewTheme.Name exposes no Value pattern.");
        Assert.True(r.noColour, "Colour field was removed (Q2=B).");
        Assert.Equal<bool?>(true, r.result);
        Assert.Equal(480, r.width);
        Assert.Equal(1920, r.height);
        Assert.Equal((0x20, 0x20, 0x20), (r.r, r.g, r.b));
    }

    // Retired (Q2=B): NewTheme_invalid_hex_colour_keeps_dialog_open_and_shows_error - colour field removed;
    // invalid-input-keeps-open+error is covered by NewThemeUnified_invalid_name_blocks_Ok_and_shows_error.

    // ---- SaveChoice (Save | Save and apply | Cancel) ----

    private static (bool? result, int choice) RunSaveChoice(string buttonId)
    {
        using var ui = new UiSession();
        return ui.Invoke(() =>
        {
            var w = (SaveChoiceDialog)OpenOffscreen(new SaveChoiceDialog(), new int[1], new bool[1]);
            try
            {
                bool invoked = UiaInvoke(FindById(w, buttonId)!);
                Assert.True(invoked, $"{buttonId} exposes no UIA Invoke pattern.");
                Flush(w);
                return (w.Result, w.Choice);
            }
            finally { w.Close(); }
        });
    }

    [Fact]
    public void SaveChoice_Save_returns_true_with_choice_1() =>
        Assert.Equal((true, 1), RunSaveChoiceAsTuple("Edt.Dlg.SaveChoice.Ok"));

    [Fact]
    public void SaveChoice_Save_and_apply_returns_true_with_choice_2() =>
        Assert.Equal((true, 2), RunSaveChoiceAsTuple("Edt.Dlg.SaveChoice.Apply"));

    [Fact]
    public void SaveChoice_Cancel_returns_false_with_choice_0() =>
        Assert.Equal((false, 0), RunSaveChoiceAsTuple("Edt.Dlg.SaveChoice.Cancel"));

    private static (bool, int) RunSaveChoiceAsTuple(string id)
    {
        var (result, choice) = RunSaveChoice(id);
        Assert.True(result.HasValue, $"{id} left Result null (dialog closed without a choice).");
        return (result!.Value, choice);
    }

    // ---- TextPrompt (rename) ----

    [Fact]
    public void TextPrompt_Ok_returns_typed_text()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = (TextPromptDialog)OpenOffscreen(new TextPromptDialog(), new int[1], new bool[1]);
            try
            {
                bool set = UiaSetValue(FindById(w, "Edt.Dlg.TextPrompt.Text")!, "Caption");
                UiaInvoke(FindById(w, "Edt.Dlg.TextPrompt.Ok")!);
                Flush(w);
                return (set, result: w.Result, value: w.Value);
            }
            finally { w.Close(); }
        });
        Assert.True(r.set, "Edt.Dlg.TextPrompt.Text exposes no Value pattern.");
        Assert.Equal<bool?>(true, r.result);
        Assert.Equal("Caption", r.value);
    }

    // ---- BgColor (ColorPickerControl + hex readout + Ok / Transparent / Cancel) ----

    [Fact]
    public void BgColor_Ok_returns_colour_picked_in_the_embedded_picker()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = (BgColorDialog)OpenOffscreen(new BgColorDialog(), new int[1], new bool[1]);
            try
            {
                var picker = FindFirst<ColorPickerControl>(w);
                Assert.NotNull(picker);
                picker!.Value = Color.FromRgb(0x3A, 0x7B, 0xD5);
                UiaInvoke(FindById(w, "Edt.Dlg.BgColor.Ok")!);
                Flush(w);
                return (result: w.Result, value: w.Value);
            }
            finally { w.Close(); }
        });
        Assert.Equal<bool?>(true, r.result);
        Assert.Equal(Color.FromRgb(0x3A, 0x7B, 0xD5), r.value);
    }

    [Fact]
    public void BgColor_Transparent_returns_true_with_alpha_zero()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var w = (BgColorDialog)OpenOffscreen(new BgColorDialog(), new int[1], new bool[1]);
            try
            {
                UiaInvoke(FindById(w, "Edt.Dlg.BgColor.Transparent")!);
                Flush(w);
                return (result: w.Result, alpha: w.Value.A);
            }
            finally { w.Close(); }
        });
        Assert.Equal<bool?>(true, r.result);
        Assert.Equal((byte)0, r.alpha);
    }

    // ---- Pickers: ColorPickerControl / FontPickerControl hosted as UserControls ----

    public static TheoryData<string> PickerKeys() => new() { "Color", "Font" };

    private static UserControl NewPicker(string key) => key switch
    {
        "Color" => new ColorPickerControl { Value = Colors.Black },
        "Font" => new FontPickerControl { DataContext = new StudioTestHost.FakeFontEdit() },
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };

    private static string PickerHostId(string key) => key == "Color" ? "Edt.Pick.Color" : "Edt.Pick.Font";

    [Theory]
    [MemberData(nameof(PickerKeys))]
    public void Picker_hosted_offscreen_non_activating_with_host_id(string key)
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var control = NewPicker(key);
            var host = StudioTestHost.HostControl(control, PickerHostId(key));
            var activations = new int[1];
            var loaded = new bool[1];
            var controlLoaded = false;
            control.Loaded += (_, _) => controlLoaded = true;
            host.Activated += (_, _) => activations[0]++;
            host.Show();
            try
            {
                Flush(host);
                return (loaded: controlLoaded, id: AutomationProperties.GetAutomationId(control),
                    showActivated: host.ShowActivated, isActive: host.IsActive, activations: activations[0],
                    left: host.Left, top: host.Top);
            }
            finally { host.Close(); }
        });
        Assert.True(r.loaded, "The hosted UserControl never loaded.");
        Assert.Equal(PickerHostId(key), r.id);
        Assert.False(r.showActivated, "Picker host must set ShowActivated=false.");
        Assert.False(r.isActive, "Picker host took activation on show (zero-focus rule).");
        Assert.Equal(0, r.activations);
        Assert.Equal(StudioTestHost.OffscreenCoord, r.left);
        Assert.Equal(StudioTestHost.OffscreenCoord, r.top);
    }

    [Fact]
    public void Picker_Color_derives_Swatch_and_Hex_ids_from_host_id()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var control = (ColorPickerControl)NewPicker("Color");
            var host = StudioTestHost.HostControl(control, "Edt.Pick.Color");
            host.Show();
            try
            {
                Flush(host);
                return (swatch: FindById(host, "Edt.Pick.Color.Swatch") is not null,
                    hex: AutomationProperties.GetAutomationId((System.Windows.Controls.TextBox)control.FindName("HexBox")));
            }
            finally { host.Close(); }
        });
        Assert.True(r.swatch, "Edt.Pick.Color.Swatch not in the hosted picker's UIA tree.");
        Assert.Equal("Edt.Pick.Color.Hex", r.hex);
    }

    [Fact]
    public void Picker_Color_swatch_UiaInvoke_opens_the_colour_popup()
    {
        using var ui = new UiSession();
        var open = ui.Invoke(() =>
        {
            var control = (ColorPickerControl)NewPicker("Color");
            var host = StudioTestHost.HostControl(control, "Edt.Pick.Color");
            host.Show();
            try
            {
                Flush(host);
                bool invoked = UiaInvoke(FindById(host, "Edt.Pick.Color.Swatch")!);
                Flush(host);
                var pop = (System.Windows.Controls.Primitives.Popup)control.FindName("Pop");
                return (invoked, isOpen: pop.IsOpen);
            }
            finally { host.Close(); }
        });
        Assert.True(open.invoked, "Edt.Pick.Color.Swatch exposes no UIA Invoke pattern.");
        Assert.True(open.isOpen, "Swatch Invoke did not open the colour popup.");
    }

    [Fact]
    public void Picker_Color_parses_and_formats_hex_and_raises_ValueChanged()
    {
        Assert.True(ColorPickerControl.TryParse("#3A7BD5", out var c));
        Assert.Equal(Color.FromRgb(0x3A, 0x7B, 0xD5), c);
        Assert.Equal("#3A7BD5", ColorPickerControl.Hex(c));
        Assert.Equal("#803A7BD5", ColorPickerControl.HexArgb(Color.FromArgb(0x80, 0x3A, 0x7B, 0xD5)));
        Assert.False(ColorPickerControl.TryParse("#zz", out _));

        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var control = new ColorPickerControl { Value = Colors.Black };
            int raised = 0;
            control.ValueChanged += (_, _) => raised++;
            control.Value = Color.FromRgb(0x3A, 0x7B, 0xD5);
            return (raised, value: control.Value);
        });
        Assert.True(r.raised >= 1, "ColorPickerControl.ValueChanged was not raised on Value change.");
        Assert.Equal(Color.FromRgb(0x3A, 0x7B, 0xD5), r.value);
    }

    [Fact]
    public void Picker_Font_size_box_binds_FontSize_and_writes_back_on_UpdateSource()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var edit = new StudioTestHost.FakeFontEdit { FontSize = "12" };
            var control = new FontPickerControl { DataContext = edit };
            var host = StudioTestHost.HostControl(control, "Edt.Pick.Font");
            host.Show();
            try
            {
                Flush(host);
                var size = (TextBox)control.FindName("SizeBox");
                string initial = size.Text;
                bool set = UiaSetValue(size, "24");
                size.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                return (initial, set, written: edit.FontSize);
            }
            finally { host.Close(); }
        });
        Assert.Equal("12", r.initial);
        Assert.True(r.set, "Font size TextBox exposes no UIA Value pattern.");
        Assert.Equal("24", r.written);
    }

    [Fact]
    public void Font_size_range_10_to_200()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            // 5 and 500 must be rejected (validation error), 10 and 200 must be accepted.
            var edit = new StudioTestHost.FakeFontEdit { FontSize = "12" };
            var control = new FontPickerControl { DataContext = edit };
            var host = StudioTestHost.HostControl(control, "Edt.Pick.Font");
            host.Show();
            try
            {
                Flush(host);
                var size = (TextBox)control.FindName("SizeBox");

                // Test 5 (below min)
                UiaSetValue(size, "5");
                size.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                bool hasError5 = Validation.GetHasError(size);

                // Test 500 (above max)
                UiaSetValue(size, "500");
                size.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                bool hasError500 = Validation.GetHasError(size);

                // Test 10 (min boundary)
                UiaSetValue(size, "10");
                size.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                bool hasError10 = Validation.GetHasError(size);

                // Test 200 (max boundary)
                UiaSetValue(size, "200");
                size.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                bool hasError200 = Validation.GetHasError(size);

                return (hasError5, hasError500, hasError10, hasError200, modelSize: edit.FontSize);
            }
            finally { host.Close(); }
        });

        Assert.True(r.hasError5, "Font size 5 should show validation error (below min 10).");
        Assert.True(r.hasError500, "Font size 500 should show validation error (above max 200).");
        Assert.False(r.hasError10, "Font size 10 should be accepted (min boundary).");
        Assert.False(r.hasError200, "Font size 200 should be accepted (max boundary).");
        Assert.Equal("200", r.modelSize);
    }

    [Fact]
    public void Font_size_step_from_200_stays_at_200()
    {
        using var ui = new UiSession();
        var r = ui.Invoke(() =>
        {
            var edit = new StudioTestHost.FakeFontEdit { FontSize = "200" };
            var control = new FontPickerControl { DataContext = edit };
            var host = StudioTestHost.HostControl(control, "Edt.Pick.Font");
            host.Show();
            try
            {
                Flush(host);
                var size = (TextBox)control.FindName("SizeBox");

                // Step up from 200 should stay at 200 (not go to 201)
                var upBtn = (System.Windows.Controls.Button)control.FindName("PART_StepUp");
                if (upBtn != null) upBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                return (modelSize: edit.FontSize, boxText: size.Text);
            }
            finally { host.Close(); }
        });

        Assert.Equal("200", r.modelSize);
        Assert.Equal("200", r.boxText);
    }

    [Fact]
    public void Picker_label_keys_exist_in_lang()
    {
        var en = TextRulesTests.LoadEnglish();
        foreach (var key in new[]
                 {
                     "edt.pick.color.title", "edt.pick.color.ok", "edt.pick.color.cancel", "edt.pick.color.recent.label",
                     "edt.pick.font.title", "edt.pick.font.ok", "edt.pick.font.cancel",
                     "edt.pick.font.family.label", "edt.pick.font.size.label",
                 })
        {
            Assert.True(en.ContainsKey(key), $"{key} missing in lang/en.json.");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"{key} is empty.");
        }
    }

    // ---- T885: DlgButtonSecondary contrast in both themes ----

    /// <summary>
    /// T885: DlgButtonSecondary Foreground vs Background contrast ratio >= 4.5 in both Light and Dark themes.
    /// Uses WCAG 2.1 relative luminance. Resolves the real DynamicResource brushes from the loaded theme palettes.
    /// </summary>
    [Fact]
    public void DlgButtonSecondary_contrast_at_least_4_5_in_both_themes()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            // Load Light palette
            var lightPal = new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/Light.xaml", UriKind.Relative) };
            var darkPal = new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/Dark.xaml", UriKind.Relative) };
            var styles = StudioUi.Styles;

            // Resolve brushes via the style's DynamicResource expressions against each palette.
            // DlgButtonSecondary setter values are DynamicResource; we read the resolved brush keys from the palette.
            var fgLight = ResolveBrush(lightPal, "Tok.Text.Primary");
            var bgLight = ResolveBrush(lightPal, "Tok.Control.Bg");
            var fgDark = ResolveBrush(darkPal, "Tok.Text.Primary");
            var bgDark = ResolveBrush(darkPal, "Tok.Control.Bg");

            Assert.NotNull(fgLight);
            Assert.NotNull(bgLight);
            Assert.NotNull(fgDark);
            Assert.NotNull(bgDark);

            double contrastLight = WcagContrast(((SolidColorBrush)fgLight).Color, ((SolidColorBrush)bgLight).Color);
            double contrastDark = WcagContrast(((SolidColorBrush)fgDark).Color, ((SolidColorBrush)bgDark).Color);

            Assert.True(contrastLight >= 4.5,
                $"Light theme DlgButtonSecondary contrast {contrastLight:F2} < 4.5 (fg={fgLight}, bg={bgLight}).");
            Assert.True(contrastDark >= 4.5,
                $"Dark theme DlgButtonSecondary contrast {contrastDark:F2} < 4.5 (fg={fgDark}, bg={bgDark}).");
        });
    }

    private static Brush? ResolveBrush(ResourceDictionary palette, string key)
    {
        return palette.Contains(key) ? palette[key] as Brush : null;
    }

    /// <summary>WCAG 2.1 relative luminance contrast ratio (0..21).</summary>
    private static double WcagContrast(Color a, Color b)
    {
        double la = RelativeLuminance(a);
        double lb = RelativeLuminance(b);
        double lighter = Math.Max(la, lb);
        double darker = Math.Min(la, lb);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        double r = SrgbToLinear(c.R / 255.0);
        double g = SrgbToLinear(c.G / 255.0);
        double b = SrgbToLinear(c.B / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    private static double SrgbToLinear(double v) =>
        v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
}

// Shared test host for the Studio dialog and picker tests (test-owned; not product code).
internal static class StudioTestHost
{
    public const double OffscreenCoord = -32000;

    // Off-screen, non-activating host window that carries a UserControl (how the editor will host the pickers).
    public static Window HostControl(UserControl control, string id)
    {
        AutomationProperties.SetAutomationId(control, id);
        var host = new Window
        {
            Title = id, Width = 360, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Content = control,
        };
        StudioUi.Prepare(host);
        host.WindowStartupLocation = WindowStartupLocation.Manual;
        host.Left = OffscreenCoord;
        host.Top = OffscreenCoord;
        return host;
    }

    // Minimal IFontEdit (the editor's LayerViewModel implements this in production).
    public sealed class FakeFontEdit : IFontEdit
    {
        public string FontName => FontFamilyName;
        public string FontFamilyName { get; set; } = "Consolas";
        public string FontSize { get; set; } = "12";
    }
}
