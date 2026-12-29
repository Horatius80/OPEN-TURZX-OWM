// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// T50 RED: inspector multi-select panel (align reference combo + arrange buttons) above PropsHost.
// UIA / command invocation only, off-screen, no input emulation.
[Collection("Views")]
public class T50MultiAlignPanelTests
{
    private static readonly string[] ButtonKeys =
    {
        "Align.Left", "Align.Centre", "Align.Right", "Align.Top", "Align.Middle", "Align.Bottom",
        "Align.DistributeH", "Align.DistributeV", "Align.SameWidth", "Align.SameHeight", "Align.SameSize",
    };

    private static readonly string[] NewKeys =
    {
        "edt.multi.alignref", "edt.multi.alignref.sel", "edt.multi.alignref.key", "edt.multi.alignref.canvas",
        "edt.multi.grp.align", "edt.multi.grp.dist", "edt.multi.grp.same",
    };

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static EditorDocument NewDoc() =>
        new(new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private static EditorViewModel VmOf(Window w) =>
        (EditorViewModel)typeof(EditorWindow).GetField("_vm", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;

    private static (Window W, EditorDocument D, string[] Ids) Open(UiSession ui, int count)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDoc(), () => NewDoc(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var w = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var d = ui.Invoke(() => w.Document)!;
        ui.Invoke(() =>
        {
            var list = new List<OpenElement>();
            for (var i = 0; i < count; i++)
            {
                var el = ElementFactory.Create(d, "label")!;
                el.X = 10 + i * 70; el.Y = 20 + i * 50; ((OpenLabelElement)el).Width = 40 + i * 10;
                list.Add(el);
            }
            d.Model.Elements = list;
            return true;
        });
        GC.KeepAlive(editor);
        return (w, d, ui.Invoke(() => d.Elements.Select(e => e.Id).ToArray()));
    }

    private static void Select(UiSession ui, Window w, EditorDocument d, params string[] ids) => ui.Invoke(() =>
    {
        d.Selection.Clear();
        foreach (var id in ids) d.Selection.Toggle(id);
        w.GetType().GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
        Idle(w);
        return true;
    });

    private static void Idle(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } hit) return hit;
        return null;
    }

    private static FrameworkElement Need(Window w, string id)
    {
        var el = Find(w, id);
        Assert.True(el is not null, "missing AutomationId " + id);
        return el!;
    }

    private static void Invoke(UiSession ui, Window w, string id)
    {
        ui.Invoke(() =>
        {
            var el = Need(w, id);
            var p = UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.NotNull(p);
            p!.Invoke();
            Idle(w);
            return true;
        });
    }

    private static bool PanelVisible(UiSession ui, Window w) => ui.Invoke(() => Need(w, "Edt.Multi.Panel").IsVisible);

    private static void SetRef(UiSession ui, Window w, int index) => ui.Invoke(() =>
    {
        ((ComboBox)Need(w, "Edt.Multi.AlignRef")).SelectedIndex = index;
        Idle(w);
        return true;
    });

    private static double[] Xs(UiSession ui, EditorDocument d) => ui.Invoke(() => d.Elements.Select(e => (double)e.X).ToArray());

    [Fact]
    public void Panel_VisibleOnlyWithTwoOrMoreSelected()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d);
        Assert.False(PanelVisible(ui, w));
        Select(ui, w, d, ids[0]);
        Assert.False(PanelVisible(ui, w));
        Select(ui, w, d, ids[0], ids[1]);
        Assert.True(PanelVisible(ui, w));
        Select(ui, w, d, ids[0], ids[1], ids[2]);
        Assert.True(PanelVisible(ui, w));
        Select(ui, w, d, ids[2]);
        Assert.False(PanelVisible(ui, w));
    }

    [Fact]
    public void Panel_SitsAbovePropsHost_AndPropsHostIsKept()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 2);
        Select(ui, w, d, ids[0], ids[1]);
        var (panelTop, propsTop) = ui.Invoke(() =>
        {
            var panel = Need(w, "Edt.Multi.Panel");
            var props = Need(w, "Edt.Props");
            return (panel.TranslatePoint(new Point(0, 0), w).Y, props.TranslatePoint(new Point(0, 0), w).Y);
        });
        Assert.True(panelTop < propsTop, $"panel {panelTop} must be above props {propsTop}");
    }

    [Fact]
    public void Panel_HasHeader_ElevenButtons_AndThreeEntryCombo()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids);
        var missing = ui.Invoke(() => ButtonKeys.Where(k => Find(w, "Edt.Multi." + k) is not Button).ToList());
        Assert.Empty(missing);
        Assert.NotNull(ui.Invoke(() => Find(w, "Edt.Multi.Header")));
        Assert.Equal(3, ui.Invoke(() => ((ComboBox)Need(w, "Edt.Multi.AlignRef")).Items.Count));
    }

    [Fact]
    public void Combo_OrderAndBinding_SelectionKeyCanvas_TwoWay()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids);
        var vm = ui.Invoke(() => VmOf(w));
        Assert.Equal(0, ui.Invoke(() => ((ComboBox)Need(w, "Edt.Multi.AlignRef")).SelectedIndex));
        SetRef(ui, w, 1);
        Assert.Equal(AlignRef.Key, ui.Invoke(() => vm.AlignReference));
        SetRef(ui, w, 2);
        Assert.Equal(AlignRef.Canvas, ui.Invoke(() => vm.AlignReference));
        ui.Invoke(() => { vm.AlignReference = AlignRef.Key; Idle(w); return true; });
        Assert.Equal(1, ui.Invoke(() => ((ComboBox)Need(w, "Edt.Multi.AlignRef")).SelectedIndex));
        Assert.Equal(AlignRef.Key, ui.Invoke(() => vm.AlignReference));
    }

    [Fact]
    public void Combo_StatePersistsAcrossSelectionChanges()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids);
        SetRef(ui, w, 2);
        Select(ui, w, d, ids[0]);
        Select(ui, w, d, ids[0], ids[1]);
        Assert.Equal(2, ui.Invoke(() => ((ComboBox)Need(w, "Edt.Multi.AlignRef")).SelectedIndex));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AlignLeftButton_RespectsReference_AsOneUndoStep(int refIndex)
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids); // key = last selected = ids[2] at X=150
        SetRef(ui, w, refIndex);
        var depth = ui.Invoke(() => d.History.UndoDepth);
        Invoke(ui, w, "Edt.Multi.Align.Left");
        var expected = refIndex switch { 0 => 10.0, 1 => 150.0, _ => 0.0 };
        Assert.All(Xs(ui, d), x => Assert.Equal(expected, x));
        Assert.Equal(depth + 1, ui.Invoke(() => d.History.UndoDepth));
        ui.Invoke(() => { d.History.Undo(); return true; });
        Assert.Equal(new[] { 10.0, 80.0, 150.0 }, Xs(ui, d));
    }

    [Theory]
    [InlineData("Align.Left")]
    [InlineData("Align.Centre")]
    [InlineData("Align.Right")]
    [InlineData("Align.Top")]
    [InlineData("Align.Middle")]
    [InlineData("Align.Bottom")]
    public void AlignButton_InvokesItsCommand_ChangingDocument(string key)
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids);
        var before = ui.Invoke(() => string.Join(";", d.Elements.Select(e => $"{e.X},{e.Y}")));
        Invoke(ui, w, "Edt.Multi." + key);
        var after = ui.Invoke(() => string.Join(";", d.Elements.Select(e => $"{e.X},{e.Y}")));
        Assert.NotEqual(before, after);
    }

    [Fact]
    public void Distribute_NeedsThree_SameSizeNeedsTwo()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids[0], ids[1]);
        Assert.False(ui.Invoke(() => Need(w, "Edt.Multi.Align.DistributeH").IsEnabled));
        Assert.False(ui.Invoke(() => Need(w, "Edt.Multi.Align.DistributeV").IsEnabled));
        Assert.True(ui.Invoke(() => Need(w, "Edt.Multi.Align.SameWidth").IsEnabled));
        Select(ui, w, d, ids);
        Assert.True(ui.Invoke(() => Need(w, "Edt.Multi.Align.DistributeH").IsEnabled));
        Assert.True(ui.Invoke(() => Need(w, "Edt.Multi.Align.DistributeV").IsEnabled));
    }

    [Fact]
    public void DistributeH_Button_SpacesEvenly_OneUndoStep()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3); // X 10/80/150, widths 40/50/60
        ui.Invoke(() => { d.Elements[1].X = 60; return true; });
        Select(ui, w, d, ids);
        var depth = ui.Invoke(() => d.History.UndoDepth);
        Invoke(ui, w, "Edt.Multi.Align.DistributeH");
        Assert.Equal(depth + 1, ui.Invoke(() => d.History.UndoDepth));
        Assert.NotEqual(60.0, Xs(ui, d)[1]);
    }


    [Fact]
    public void SameWidthButton_UsesKeyAsSource_OneUndoStep()
    {
        // T50 manifest "CEO decisions (GREEN block)": old rule skips textual items for same width, so use a resizable kind (image) and check the label is skipped.
        using var ui = new UiSession();
        var (w, d, _) = Open(ui, 0);
        var ids = ui.Invoke(() =>
        {
            var a = (OpenImageElement)ElementFactory.Create(d, "image")!; a.X = 0; a.Y = 0; a.Width = 40;
            var b = (OpenImageElement)ElementFactory.Create(d, "image")!; b.X = 100; b.Y = 0; b.Width = 50;
            var c = (OpenLabelElement)ElementFactory.Create(d, "label")!; c.X = 200; c.Y = 0; c.Width = 30;
            d.Model.Elements = new List<OpenElement> { a, b, c };
            return new[] { a.Id, b.Id, c.Id };
        });
        Select(ui, w, d, ids[0], ids[2], ids[1]); // key = ids[1], width 50
        var depth = ui.Invoke(() => d.History.UndoDepth);
        Invoke(ui, w, "Edt.Multi.Align.SameWidth");
        Assert.Equal(50, ui.Invoke(() => ((OpenImageElement)d.Elements[0]).Width));
        Assert.Equal(50, ui.Invoke(() => ((OpenImageElement)d.Elements[1]).Width));
        Assert.Equal(30, ui.Invoke(() => ((OpenLabelElement)d.Elements[2]).Width));
        Assert.Equal(depth + 1, ui.Invoke(() => d.History.UndoDepth));
    }

    [Fact]
    public void SameSize_RingPairsOfDifferentSize_AreSkipped_ViaButton()
    {
        using var ui = new UiSession();
        var (w, d, _) = Open(ui, 0);
        var ids = ui.Invoke(() =>
        {
            var a = (OpenRingElement)ElementFactory.Create(d, "ring")!; a.X = 0; a.Y = 0; a.Diameter = 200;
            var b = (OpenRingElement)ElementFactory.Create(d, "ring")!; b.X = 100; b.Y = 0; b.Diameter = 160;
            d.Model.Elements = new List<OpenElement> { a, b };
            return new[] { a.Id, b.Id };
        });
        Select(ui, w, d, ids[0], ids[1]);
        Assert.True(ui.Invoke(() => Need(w, "Edt.Multi.Align.SameSize").IsVisible));
        Invoke(ui, w, "Edt.Multi.Align.SameSize");
        Assert.Equal(200, ui.Invoke(() => ((OpenRingElement)d.Elements[0]).Diameter));
        Assert.Equal(160, ui.Invoke(() => ((OpenRingElement)d.Elements[1]).Diameter));
    }

    [Fact]
    public void AlignButton_NeverMovesVideoAnimation()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 2);
        var vid = ui.Invoke(() =>
        {
            var v = ElementFactory.Create(d, "video")!; v.X = 200; v.Y = 100;
            d.Model.Elements = d.Elements.Append(v).ToList();
            return v.Id;
        });
        Select(ui, w, d, ids[0], ids[1], vid);
        Invoke(ui, w, "Edt.Multi.Align.Left");
        Assert.Equal(200.0, ui.Invoke(() => (double)d.Elements.First(e => e.Id == vid).X));
        Assert.Equal(100.0, ui.Invoke(() => (double)d.Elements.First(e => e.Id == vid).Y));
    }

    [Fact]
    public void ToolbarAlignLeft_UsesSameReferenceAsPanelCombo()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids);
        SetRef(ui, w, 2);
        ui.Invoke(() => { VmOf(w).MenuCommands["Align.Left"]!.Execute(null); Idle(w); return true; });
        Assert.All(Xs(ui, d), x => Assert.Equal(0.0, x));
    }

    [Fact]
    public void Buttons_HaveAutomationNames()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 3);
        Select(ui, w, d, ids);
        var unnamed = ui.Invoke(() => ButtonKeys.Where(k => string.IsNullOrWhiteSpace(AutomationProperties.GetName(Need(w, "Edt.Multi." + k)))).ToList());
        Assert.Empty(unnamed);
    }

    [Fact]
    public void NewLangKeys_PresentInAllPacks()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "lang"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        var packs = Directory.GetFiles(Path.Combine(root!, "lang"), "*.json");
        Assert.True(packs.Length >= 10);
        foreach (var pack in packs)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pack));
            foreach (var key in NewKeys)
                Assert.True(doc.RootElement.TryGetProperty(key, out var v) && !string.IsNullOrWhiteSpace(v.GetString()), $"{Path.GetFileName(pack)} lacks {key}");
        }
    }

    // ---- T50b2 RED: font + colour section (Edt.Multi.Font*, old group A look) ----
    private static OpenFont Fnt(string family, int size, bool bold, string color) =>
        new() { Family = family, Fallback = new List<string>(), Size = size, Bold = bold, Align = "left", Color = color };

    private static void SetFonts(UiSession ui, EditorDocument d, params OpenFont[] fonts) => ui.Invoke(() =>
    {
        for (var i = 0; i < fonts.Length; i++) ((OpenLabelElement)d.Elements[i]).Font = fonts[i];
        return true;
    });

    private static OpenFont FontOf(UiSession ui, EditorDocument d, int i) => ui.Invoke(() => ((OpenLabelElement)d.Elements[i]).Font);

    private static T? Visual<T>(DependencyObject root, Func<T, bool>? pick = null) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t && (pick?.Invoke(t) ?? true)) return t;
            if (Visual(c, pick) is { } hit) return hit;
        }
        return default;
    }

    private static bool SectionVisible(UiSession ui, Window w) => ui.Invoke(() => Find(w, "Edt.Multi.Font") is { IsVisible: true });

    private static TextBox SizeBox(Window w) => (TextBox)Need(w, "Edt.Multi.Font").FindName("SizeBox")!;

    private static string SizeText(UiSession ui, Window w) => ui.Invoke(() => SizeBox(w).Text);

    private static string FamilyText(UiSession ui, Window w) => ui.Invoke(() => ((ComboBox)Need(w, "Edt.Multi.Font").FindName("Combo")!).Text);

    private static bool? BoldState(UiSession ui, Window w) =>
        ui.Invoke(() => ((System.Windows.Controls.Primitives.ToggleButton)Need(w, "Edt.Multi.Font").FindName("BoldToggle")!).IsChecked);

    private static System.Windows.Media.Color? Swatch(UiSession ui, Window w) => ui.Invoke(() =>
        ((FrameworkElement)((Border)Need(w, "Edt.Multi.Font.Colour")).Child).FindName("SwatchFill") is Border { Background: System.Windows.Media.SolidColorBrush b } ? b.Color : (System.Windows.Media.Color?)null);

    private static void TypeSize(UiSession ui, Window w, string text) => ui.Invoke(() =>
    {
        var box = SizeBox(w);
        box.Text = text;
        var src = PresentationSource.FromVisual(box);
        var e = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, src!, 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.KeyDownEvent };
        box.RaiseEvent(e);
        Idle(w);
        return true;
    });

    private static (Window W, EditorDocument D, string[] Ids) OpenFonts(UiSession ui)
    {
        var r = Open(ui, 3);
        SetFonts(ui, r.D, Fnt("Arial", 20, true, "#FFFFFF"), Fnt("Arial", 20, true, "#FFFFFF"), Fnt("Arial", 20, true, "#FFFFFF"));
        Select(ui, r.W, r.D, r.Ids);
        return r;
    }

    private static bool AnyText(DependencyObject root, Func<string, bool> pick) =>
        (root is TextBlock t && pick(t.Text)) || LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Any(c => AnyText(c, pick));

    [Fact]
    public void FontSection_VisibleOnlyWhenAllEditableHaveFont()
    {
        using var ui = new UiSession();
        var (w, d, ids) = OpenFonts(ui);
        Assert.True(SectionVisible(ui, w));
        ui.Invoke(() => { d.Model.Elements = d.Model.Elements.Append(ElementFactory.Create(d, "image")!).ToList(); return true; });
        var img = ui.Invoke(() => d.Elements.Last().Id);
        Select(ui, w, d, ids[0], img);
        Assert.True(PanelVisible(ui, w));
        Assert.False(SectionVisible(ui, w));
        Select(ui, w, d, ids[0]);
        Assert.False(SectionVisible(ui, w));
    }

    [Fact]
    public void FontSection_CommonValuesShown()
    {
        using var ui = new UiSession();
        var (w, _, _) = OpenFonts(ui);
        Assert.Equal("Arial", FamilyText(ui, w));
        Assert.Equal("20", SizeText(ui, w));
        Assert.True(BoldState(ui, w));
        Assert.Equal(System.Windows.Media.Color.FromRgb(255, 255, 255), Swatch(ui, w));
    }

    [Fact]
    public void FontSection_MixedValues_EmptyFieldsNullBoldTransparentSwatch()
    {
        using var ui = new UiSession();
        var (w, d, ids) = OpenFonts(ui);
        SetFonts(ui, d, Fnt("Arial", 20, true, "#FFFFFF"), Fnt("Verdana", 30, false, "#FF0000"), Fnt("Arial", 20, true, "#FFFFFF"));
        Select(ui, w, d, ids);
        Assert.Equal("", FamilyText(ui, w));
        Assert.Equal("", SizeText(ui, w));
        Assert.Null(BoldState(ui, w));
        Assert.Equal(0, Swatch(ui, w)!.Value.A);
    }

    [Fact]
    public void FontSize_TypedWithEnter_AppliesToAllInOneUndoStep()
    {
        using var ui = new UiSession();
        var (w, d, _) = OpenFonts(ui);
        var before = ui.Invoke(() => d.History.UndoDepth);
        TypeSize(ui, w, "42");
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(42, FontOf(ui, d, i).Size));
        Assert.Equal(before + 1, ui.Invoke(() => d.History.UndoDepth));
        ui.Invoke(() => d.History.Undo());
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(20, FontOf(ui, d, i).Size));
        ui.Invoke(() => d.History.Redo());
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(42, FontOf(ui, d, i).Size));
    }

    [Fact]
    public void FontSize_NewSessionAfterEnter_SecondEditIsSecondStep()
    {
        using var ui = new UiSession();
        var (w, d, _) = OpenFonts(ui);
        var before = ui.Invoke(() => d.History.UndoDepth);
        TypeSize(ui, w, "30");
        TypeSize(ui, w, "31");
        Assert.Equal(before + 2, ui.Invoke(() => d.History.UndoDepth));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("501")]
    public void FontSize_Invalid_ShowsValidationErrorAndChangesNothing(string text)
    {
        using var ui = new UiSession();
        var (w, d, _) = OpenFonts(ui);
        var before = ui.Invoke(() => d.History.UndoDepth);
        TypeSize(ui, w, text);
        Assert.True(ui.Invoke(() => Validation.GetHasError(SizeBox(w))), "no validation state for " + text);
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(20, FontOf(ui, d, i).Size));
        Assert.Equal(before, ui.Invoke(() => d.History.UndoDepth));
    }

    [Fact]
    public void FontSize_Empty_IgnoredNoStep()
    {
        using var ui = new UiSession();
        var (w, d, _) = OpenFonts(ui);
        var before = ui.Invoke(() => d.History.UndoDepth);
        TypeSize(ui, w, "");
        Assert.All(new[] { 0, 1, 2 }, i => Assert.Equal(20, FontOf(ui, d, i).Size));
        Assert.Equal(before, ui.Invoke(() => d.History.UndoDepth));
    }


    [Fact]
    public void FontApplied_ShowsFontsetStatusMessage()
    {
        using var ui = new UiSession();
        var (w, _, _) = OpenFonts(ui);
        TypeSize(ui, w, "44");
        var shown = ui.Invoke(() => AnyText(w, t => t.StartsWith("Font: ", StringComparison.Ordinal) && t.Contains("44"))
            || Visual<TextBlock>(w, t => t.Text.StartsWith("Font: ", StringComparison.Ordinal) && t.Text.Contains("44")) is not null);
        Assert.True(shown, "status bar lacks edt.msg.fontset text");
    }

    [Fact]
    public void FontLangKeys_PresentInAllPacks()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !Directory.Exists(Path.Combine(root, "lang"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        foreach (var pack in Directory.GetFiles(Path.Combine(root!, "lang"), "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pack));
            foreach (var key in new[] { "edt.multi.grp.font", "edt.multi.grp.colour" })
                Assert.True(doc.RootElement.TryGetProperty(key, out var v) && !string.IsNullOrWhiteSpace(v.GetString()), $"{Path.GetFileName(pack)} lacks {key}");
        }
    }

    // ---- T1127: translated multi-select panel labels fit in every language ----
    private static string LangDir()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "lang", "en.json"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        return Path.Combine(root!, "lang");
    }

    private static LocalizationService ApplyLang(Window w, string lang)
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = lang });
        Assert.Equal(lang, loc.ResolvedTag);
        typeof(EditorWindow).GetMethod("ApplyLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, new object[] { loc });
        w.UpdateLayout();
        return loc;
    }

    private static double TextWidth(TextBlock like, string text) => new FormattedText(text, CultureInfo.GetCultureInfo("en-US"), like.FlowDirection,
        new Typeface(like.FontFamily, like.FontStyle, like.FontWeight, like.FontStretch), like.FontSize, Brushes.Black,
        VisualTreeHelper.GetDpi(like).PixelsPerDip).WidthIncludingTrailingWhitespace;

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void PanelLabels_FitInEveryLanguage(string lang)
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 2);
        var problems = ui.Invoke(() =>
        {
            var loc = ApplyLang(w, lang);
            d.Selection.Toggle(ids[0]);
            d.Selection.Toggle(ids[1]);
            w.GetType().GetMethod("RefreshAll", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, null);
            Idle(w);
            w.UpdateLayout();
            var panel = (StackPanel)w.FindName("MultiPanel");
            Assert.True(panel.IsVisible);
            var bad = new List<string>();
            // Worst case: the inspector scroll bar is shown and takes part of the panel width.
            var scroll = (ScrollViewer)((FrameworkElement)panel.Parent).Parent;
            var width = Math.Min(panel.ActualWidth, scroll.ActualWidth - panel.Margin.Left - panel.Margin.Right
                - ((FrameworkElement)panel.Parent).Margin.Left - ((FrameworkElement)panel.Parent).Margin.Right - SystemParameters.VerticalScrollBarWidth);
            Assert.True(width > 200, "panel width " + width);

            foreach (var (name, key) in new[] { ("AlignRefLabel", "edt.multi.alignref"), ("MultiGrpAlign", "edt.multi.grp.align"),
                ("MultiGrpDist", "edt.multi.grp.dist"), ("MultiGrpSame", "edt.multi.grp.same") })
            {
                var t = (TextBlock)w.FindName(name);
                Assert.Equal(loc.Get(key), t.Text);
                var need = TextWidth(t, t.Text);
                if (need > width) bad.Add($"{name} '{t.Text}' needs {need:F1} of {width:F1}");
                if (t.TextTrimming != TextTrimming.None || LayoutInformation.GetLayoutClip(t) is not null) bad.Add(name + " is trimmed or clipped");
            }

            var box = (ComboBox)w.FindName("AlignRefBox");
            var index = 0;
            foreach (var (name, key) in new[] { ("AlignRefSel", "edt.multi.alignref.sel"), ("AlignRefKey", "edt.multi.alignref.key"),
                ("AlignRefCanvas", "edt.multi.alignref.canvas") })
            {
                var text = loc.Get(key);
                Assert.Equal(text, ((ComboBoxItem)w.FindName(name)).Content);
                box.SelectedIndex = index++;
                w.UpdateLayout();
                var shown = Visual<TextBlock>(box, t => t.Text == text);
                Assert.True(shown is not null, name + " is not shown in the closed combo box");
                var site = Visual<ContentPresenter>(box, c => !c.IsHitTestVisible);
                Assert.NotNull(site);
                // The editor combo template keeps the drop-down arrow inside the right margin of the selection presenter.
                var room = width - site!.Margin.Left - site.Margin.Right;
                var need = TextWidth(shown!, text);
                if (need > room) bad.Add($"{name} '{text}' needs {need:F1} of {room:F1}");
                if (shown!.TextTrimming != TextTrimming.None) bad.Add(name + " is trimmed");
            }

            // No label or control overlaps its neighbour.
            var parts = panel.Children.OfType<FrameworkElement>().Where(c => c.IsVisible).ToList();
            for (var i = 1; i < parts.Count; i++)
            {
                var above = parts[i - 1].TranslatePoint(new Point(0, parts[i - 1].ActualHeight), panel).Y;
                var top = parts[i].TranslatePoint(new Point(0, 0), panel).Y;
                if (top < above - 0.5) bad.Add($"child {i} at {top} overlaps the one ending at {above}");
            }
            return bad;
        });
        Assert.True(problems.Count == 0, lang + ": " + string.Join("; ", problems));
    }

    [Fact]
    public void T1128_MultiFontColour_MatchesMultiFontWidth_AndHexTextNotClipped()
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 2);
        Select(ui, w, d, ids[0], ids[1]);
        ui.Invoke(() =>
        {
            ApplyLang(w, "cs");
            Idle(w);
            w.UpdateLayout();

            var multiFont = (FrameworkElement)w.FindName("MultiFont");
            var host = (FrameworkElement)w.FindName("MultiFontColourHost");
            var picker = (FrameworkElement)w.FindName("MultiFontColour");
            var swatch = (Button)picker.FindName("Swatch");
            var swatchText = (TextBlock)picker.FindName("SwatchText");

            Assert.True(multiFont.ActualWidth > 100, $"MultiFont width {multiFont.ActualWidth}");
            Assert.True(Math.Abs(swatch.ActualWidth - multiFont.ActualWidth) <= 1.0,
                $"MultiFontColour Swatch width {swatch.ActualWidth:F1} != MultiFont width {multiFont.ActualWidth:F1} (host={host.ActualWidth:F1}, picker={picker.ActualWidth:F1})");

            var atFont = multiFont.TranslatePoint(new Point(0, 0), w);
            var atSwatch = swatch.TranslatePoint(new Point(0, 0), w);
            Assert.True(Math.Abs(atSwatch.X - atFont.X) <= 1.0,
                $"Swatch left {atSwatch.X:F1} != MultiFont left {atFont.X:F1}");

            var need = TextWidth(swatchText, swatchText.Text);
            Assert.True(swatchText.ActualWidth >= need - 0.5,
                $"SwatchText '{swatchText.Text}' clipped: ActualWidth {swatchText.ActualWidth:F1} < need {need:F1}");
            Assert.Null(LayoutInformation.GetLayoutClip(swatchText));
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData("cs", ThemeMode.Light)]
    [InlineData("cs", ThemeMode.Dark)]
    [InlineData("de", ThemeMode.Light)]
    [InlineData("de", ThemeMode.Dark)]
    public void T1127_Shot_MultiPanel(string lang, ThemeMode mode)
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, 2);
        Select(ui, w, d, ids[0], ids[1]);
        ui.Invoke(() =>
        {
            ApplyLang(w, lang);
            ThemeManager.Apply(mode, w.Resources);
            Idle(w);
            w.UpdateLayout();
            DependencyObject node = (FrameworkElement)w.FindName("MultiPanel");
            while (node is not Border { Parent: Grid }) node = ((FrameworkElement)node).Parent;
            var inspector = (Border)node;
            double width = inspector.ActualWidth, height = inspector.ActualHeight;
            // Render the whole window content at 96 dpi and cut the inspector out of it, 1:1.
            var content = (FrameworkElement)w.Content;
            var full = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            full.Render(content);
            var at = inspector.TranslatePoint(new Point(0, 0), content);
            var rtb = new CroppedBitmap(full, new Int32Rect((int)at.X, (int)at.Y, (int)width, (int)height));
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rtb));
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "03-work", "ACTIVE_PROJECT"))) root = root.Parent;
            var dir = root is null ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
                : Path.Combine(root.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots", "T1127");
            Directory.CreateDirectory(dir);
            using (var s = File.Create(Path.Combine(dir, $"T1127-{lang}-{mode.ToString().ToLowerInvariant()}.png"))) png.Save(s);
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(2, ThemeMode.Light, false, "T1128-multi-light.png")]
    [InlineData(2, ThemeMode.Dark, false, "T1128-multi-dark.png")]
    [InlineData(2, ThemeMode.Light, true, "T1128-multi-focus-light.png")]
    [InlineData(1, ThemeMode.Light, false, "T1128-single-light.png")]
    public void T1128_Shot_Inspector(int count, ThemeMode mode, bool focusSwatch, string fileName)
    {
        using var ui = new UiSession();
        var (w, d, ids) = Open(ui, count);
        Select(ui, w, d, count == 2 ? new[] { ids[0], ids[1] } : new[] { ids[0] });
        ui.Invoke(() =>
        {
            ApplyLang(w, "cs");
            ThemeManager.Apply(mode, w.Resources);
            if (focusSwatch)
            {
                var picker = (FrameworkElement)w.FindName("MultiFontColour");
                var swatch = (Button)picker.FindName("Swatch");
                swatch.Focus();
            }
            Idle(w);
            w.UpdateLayout();
            DependencyObject node = (FrameworkElement)w.FindName(count == 2 ? "MultiPanel" : "PropsHost");
            while (node is not Border { Parent: Grid }) node = ((FrameworkElement)node).Parent;
            var inspector = (Border)node;
            double width = inspector.ActualWidth, height = inspector.ActualHeight;
            var content = (FrameworkElement)w.Content;
            var full = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            full.Render(content);
            var at = inspector.TranslatePoint(new Point(0, 0), content);
            var rtb = new CroppedBitmap(full, new Int32Rect((int)at.X, (int)at.Y, (int)width, (int)height));
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rtb));
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "03-work", "ACTIVE_PROJECT"))) root = root.Parent;
            var dir = root is null ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
                : Path.Combine(root.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots", "T1128");
            Directory.CreateDirectory(dir);
            using (var s = File.Create(Path.Combine(dir, fileName))) png.Save(s);
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(ThemeMode.Light, "T1128-bgcolor-light.png")]
    [InlineData(ThemeMode.Dark, "T1128-bgcolor-dark.png")]
    public void T1128_Shot_BgColorDialog(ThemeMode mode, string fileName)
    {
        using var ui = new UiSession();
        var dlg = ui.ShowOffscreen(() =>
        {
            var d = new OpenTurzx.App.Editor.Dialogs.BgColorDialog();
            ThemeManager.Apply(mode, d.Resources);
            return d;
        });
        ui.Invoke(() =>
        {
            dlg.UpdateLayout();
            var content = (FrameworkElement)dlg.Content;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rtb));
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "03-work", "ACTIVE_PROJECT"))) root = root.Parent;
            var dir = root is null ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
                : Path.Combine(root.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots", "T1128");
            Directory.CreateDirectory(dir);
            using (var s = File.Create(Path.Combine(dir, fileName))) png.Save(s);
            return true;
        });
    }
}
