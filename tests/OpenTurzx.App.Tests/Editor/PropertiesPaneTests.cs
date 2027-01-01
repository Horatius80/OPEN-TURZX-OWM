// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 P7 RED: properties pane per kind (spec S15 sec 1 "Properties", sec 2 mapping, task P7; S11 A06; S03 2.2/2.4).
// Off-screen, non-activating window; UIA ids and routed events only. No input emulation, no screen capture.
// Field ids: Edt.Prop.<field> on the input control of each S03 property.
[Collection("Views")]
public class PropertiesPaneTests
{
    // S03 2.2 common fields, shown for every kind.
    private static readonly string[] CommonFields = { "x", "y", "visible", "title", "rotation", "alpha" };

    // S03 2.4 kind-specific fields (binding is edited via Edt.Binding.Pick, not Edt.Props).
    // 6.1 kind-specific rows in display order (common x, y, W, H excluded). Our kinds only.
    public static IEnumerable<object[]> KindFieldOrder() => new[]
    {
        new object[] { "ring", "thickness|startAngle|sweep|segments.arc|segments.gap|roundCaps|segments|gradient|thresholds|reverse|trackVisible|border|binding.max" },
        new object[] { "bar", "direction|cornerRadius|borderWidth|knobSize|segments.length|segments.gap|segments|gradient|thresholds|trackVisible|trackFilled|binding.max" },
        new object[] { "chart", "borderWidth|newestSide|binding.max" },
        new object[] { "hand", "pivotX|pivotY|startAngle|sweep|part|anchorX|anchorY|smooth|binding.max" },
    };

    [Theory]
    [MemberData(nameof(KindFieldOrder))]
    public void Kind_FieldOrderMatchesPerKindSpec(string kind, string fields)
    {
        var expected = fields.Split('|').ToList();
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, kind);
        var actual = ui.Invoke(() => CollectPropIds(window)
            .Where(f => !CommonFields.Contains(f) && !GeometryFields.Contains(f) && !IsP5OrP6Row(f))
            .Distinct()
            .ToList());
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Text_EnterCommitsOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.text"));
            tb.Text = "Changed";
            KeyDown(tb, Key.Enter);
            return true;
        });
        ui.Invoke(() =>
        {
            Assert.Equal("Changed", ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.True(doc.History.CanUndo);
            doc.History.Undo();
            Assert.False(doc.History.CanUndo, "Enter must add exactly one undo step.");
            Assert.Equal(string.Empty, ((OpenLabelElement)doc.Find(id)!).Text);
            return true;
        });
    }

    [Fact]
    public void Text_EscRevertsToOriginal_NoDocChange()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.text"));
            tb.Text = "Changed";
            KeyDown(tb, Key.Escape);
            Assert.Equal(string.Empty, tb.Text);
            Assert.Equal(string.Empty, ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.False(doc.History.CanUndo, "Esc must not change the document.");
            return true;
        });
    }

    [Fact]
    public void Text_LostKeyboardFocus_Commits()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.text"));
            tb.Text = "Blurred";
            tb.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, tb, null)
            {
                RoutedEvent = UIElement.LostKeyboardFocusEvent,
            });
            Assert.Equal("Blurred", ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.True(doc.History.CanUndo);
            return true;
        });
    }

    // S15 P7b RED: an edit followed by Esc must not leave a ghost redo entry.
    [Fact]
    public void Text_EditThenEsc_LeavesNoGhostRedo()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.text"));
            tb.Text = "Committed";
            KeyDown(tb, Key.Enter);
            Assert.Equal(1, doc.History.UndoDepth);
            tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.text")); // Enter refreshes the pane; re-resolve the live field
            tb.Text = "Draft";
            KeyDown(tb, Key.Escape);
            Assert.Equal("Committed", ((OpenLabelElement)doc.Find(id)!).Text);
            Assert.False(doc.History.CanRedo, "Esc after an edit must not leave a ghost redo entry.");
            return true;
        });
    }

    // S15 P7b RED: swatch hex label visible and readable (WCAG 4.5:1) on dark and light swatches.
    [Theory]
    [InlineData("#202020")]
    [InlineData("#F0F0F0")]
    public void Colour_SwatchHexLabel_VisibleWithContrast(string hex)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var host = Assert.IsAssignableFrom<DependencyObject>(Find(window, "Edt.Prop.fillColor"));
            var picker = FindDescendant<ColorPickerControl>(host);
            Assert.NotNull(picker);
            Assert.True(ColorPickerControl.TryParse(hex, out var swatch));
            picker!.Value = swatch;
            picker.UpdateLayout();

            var label = Assert.IsType<TextBlock>(picker.FindName("SwatchText"));
            Assert.Equal(hex, label.Text);
            Assert.Equal(Visibility.Visible, label.Visibility);
            var fg = Assert.IsType<SolidColorBrush>(label.Foreground).Color;
            double ratio = ContrastRatio(fg, swatch);
            Assert.True(ratio >= 4.5, $"Swatch hex label contrast {ratio:F2}:1 < 4.5:1 for {hex}.");
            return true;
        });
    }

    private static double ContrastRatio(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    // S11 A06 (6.4): out-of-range X clamps to int16, redisplays the clamped value, commits one undo step, no error text.
    [Fact]
    public void S11_A06_OutOfRangeX_ClampsTo32767_OneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.x"));
            tb.Text = "70000";
            KeyDown(tb, Key.Enter);
            Assert.Equal(32767, doc.Find(id)!.X);
            Assert.Equal("32767", tb.Text);
            Assert.True(doc.History.CanUndo, "Clamped x must commit (S11 A06, 6.4).");
            doc.History.Undo();
            Assert.Equal(0, doc.Find(id)!.X);
            Assert.False(doc.History.CanUndo, "Clamp must be exactly one undo step.");
            return true;
        });
    }

    // S11 A06 (6.4): non-numeric X keeps the value and creates no command (inline error only).
    [Fact]
    public void S11_A06_NonNumericX_InlineError_NoCommand()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.x"));
            tb.Text = "12a";
            KeyDown(tb, Key.Enter);
            Assert.Equal(0, doc.Find(id)!.X);
            Assert.False(doc.History.CanUndo, "Non-numeric x must not commit.");
            return true;
        });
    }

    [Fact]
    public void Colour_FieldHostsColorPickerControl()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var host = Assert.IsAssignableFrom<DependencyObject>(Find(window, "Edt.Prop.fillColor"));
            Assert.False(host is TextBox, "Colour field must open ColorPickerControl, not a TextBox-only edit.");
            Assert.NotNull(FindDescendant<ColorPickerControl>(host));
            return true;
        });
    }

    [Fact]
    public void Font_FieldHostsFontPickerControl()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var host = Assert.IsAssignableFrom<DependencyObject>(Find(window, "Edt.Prop.font"));
            Assert.NotNull(FindDescendant<FontPickerControl>(host));
            return true;
        });
    }

    [Fact]
    public void Binding_UsesEdtBindingPick()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            // Two steps: the category first, then the value of that category.
            var category = Assert.IsType<ComboBox>(Find(window, "Edt.Binding.Category"));
            Assert.True(category.IsEnabled, "Category must be enabled for one selected element.");
            Assert.False(Assert.IsType<ComboBox>(Find(window, "Edt.Binding.Pick")).IsEnabled, "No category: nothing to pick.");
            category.SelectedIndex = 1;
            window.UpdateLayout();
            var pick = Assert.IsType<ComboBox>(Find(window, "Edt.Binding.Pick"));
            Assert.True(pick.IsEnabled, "Binding picker must be enabled once a category is chosen.");
            Assert.True(pick.Items.Count > 0);
            return true;
        });
    }

    [Fact]
    public void MultiSelect_DifferentKinds_ShowsOnlyCommonFields()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowMulti(ui, "label", "bar");
        ui.Invoke(() =>
        {
            foreach (var f in new[] { "x", "y", "visible" })
            {
                Assert.NotNull(Find(window, "Edt.Prop." + f));
            }
            Assert.Null(Find(window, "Edt.Prop.text"));
            Assert.Null(Find(window, "Edt.Prop.fillColor"));
            Assert.Null(Find(window, "Edt.Prop.thickness"));
            return true;
        });
    }

    // Geometry rows are excluded from the kind-specific field order (6.5 W/H).
    private static readonly string[] GeometryFields = { "width", "height" };

    // 6.1 scope: P5 font/colour rows are separate from the kind-specific rows. Explicit names from S03 2.4 / schema;
    // a row matches by exact id or as a sub-id (e.g. "fillColor.Swatch", "fillColor.Hex" from the colour picker).
    private static readonly string[] P5FontColourRows = { "font", "fillColor", "trackColor", "lineColor", "borderColor" };

    private static bool IsP5OrP6Row(string field) =>
        P5FontColourRows.Any(r => field == r || field.StartsWith(r + ".", StringComparison.Ordinal));

    // P2: control kinds.
    [Fact]
    public void Bar_DirectionIsComboWithFourEntries()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "bar");
        ui.Invoke(() =>
        {
            var combo = Assert.IsType<ComboBox>(Find(window, "Edt.Prop.direction"));
            Assert.Equal(4, combo.Items.Count);
            return true;
        });
    }

    [Fact]
    public void Chart_NewestSideIsComboWithTwoEntries()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "chart");
        ui.Invoke(() =>
        {
            var combo = Assert.IsType<ComboBox>(Find(window, "Edt.Prop.newestSide"));
            Assert.Equal(2, combo.Items.Count);
            return true;
        });
    }

    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.HighContrast)]
    public void Ring_TrackVisibleTick_HasNonTextContrastInStudioPalettes(OpenTurzx.App.Shell.ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        var ratio = ui.Invoke(() =>
        {
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, window.Resources);
            var cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.trackVisible"));
            cb.IsChecked = true;
            window.UpdateLayout();
            cb.ApplyTemplate();
            cb.UpdateLayout();
            Border? box = null;
            foreach (var d in Descend(cb)) if (d is Border b && b.Name == "checkBoxBorder") { box = b; break; }
            box ??= Descend(cb).OfType<Border>().FirstOrDefault(b => b.ActualWidth >= 8);
            Assert.NotNull(box);
            var origin = box!.TransformToAncestor(cb).Transform(new Point(0, 0));
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(cb.ActualWidth), (int)Math.Ceiling(cb.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(cb);
            int x0 = (int)origin.X + 3, y0 = (int)origin.Y + 3;
            int w = (int)box.ActualWidth - 6, h = (int)box.ActualHeight - 6;
            Assert.True(w > 2 && h > 2, "check box too small to sample");
            var px = new byte[w * h * 4];
            rtb.CopyPixels(new Int32Rect(x0, y0, w, h), px, w * 4, 0);
            Color At(int i) => Color.FromRgb(px[i * 4 + 2], px[i * 4 + 1], px[i * 4]);
            var bg = At(0);
            double best = 1;
            for (int i = 0; i < w * h; i++) best = Math.Max(best, Contrast(bg, At(i)));
            return best;
        });
        Assert.True(ratio >= 3.0, $"{mode}: tick/box-background contrast {ratio:F2}:1 < 3:1");
    }

    private static IEnumerable<DependencyObject> Descend(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            yield return c;
            foreach (var g in Descend(c)) yield return g;
        }
    }

    private static double Contrast(Color a, Color b)
    {
        static double L(Color c)
        {
            static double F(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
        }
        double l1 = L(a), l2 = L(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    [Theory]
    [InlineData("ring")]
    [InlineData("bar")]
    [InlineData("chart")]
    [InlineData("hand")]
    [InlineData("label")]
    public void Visible_IsCheckBox_AndToggleIsOneUndoStep(string kind)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, kind);
        ui.Invoke(() =>
        {
            var cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.visible"));
            int depth = doc.History.UndoDepth;
            cb.IsChecked = !(cb.IsChecked ?? false);
            Assert.Equal(depth + 1, doc.History.UndoDepth);
            return true;
        });
    }

    [Theory]
    [InlineData("roundCaps")]
    [InlineData("segments")]
    [InlineData("reverse")]
    [InlineData("trackVisible")]
    [InlineData("border")]
    public void Ring_FlagsAreCheckBoxes(string field)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            Assert.IsType<CheckBox>(Find(window, "Edt.Prop." + field));
            return true;
        });
    }

    [Fact]
    public void Ring_ThicknessBox_RejectsNonDigits()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.thickness"));
            int before = IntProp(doc.Find(id)!, "Thickness");
            tb.Text = "12a";
            KeyDown(tb, Key.Enter);
            Assert.Equal(before, IntProp(doc.Find(id)!, "Thickness"));
            Assert.False(doc.History.CanUndo, "Non-digit entry must not commit.");
            return true;
        });
    }

    // P3: ranges clamp, never reject; the box redisplays the clamped value.
    [Fact]
    public void Ring_StartAngle400_ClampsTo356Point4()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.startAngle"));
            tb.Text = "400";
            KeyDown(tb, Key.Enter);
            Assert.Equal(356.4, DoubleProp(doc.Find(id)!, "StartAngle"), 6);
            Assert.Equal("356.4", Assert.IsType<TextBox>(Find(window, "Edt.Prop.startAngle")).Text);
            return true;
        });
    }

    [Fact]
    public void Ring_Sweep400_ClampsTo360()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep"));
            tb.Text = "400";
            KeyDown(tb, Key.Enter);
            Assert.Equal(360, DoubleProp(doc.Find(id)!, "Sweep"), 6);
            Assert.Equal("360", Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep")).Text);
            return true;
        });
    }

    // T56a RED: ring sweep min 0 (audit editor-parity-b P1). "0" stays 0; below 0 clamps to 0; above 360 clamps to 360.
    // The Kind_FieldOrderMatchesPerKindSpec table is unchanged: T56 adds no rows to ring/bar/chart/hand, only a min.
    [Theory]
    [InlineData("0", 0)]
    [InlineData("-1", 0)]
    [InlineData("-5", 0)]
    [InlineData("360", 360)]
    [InlineData("360.5", 360)]
    public void Ring_SweepClamp_MinZero_RoundTripsAndUndoes(string typed, double expected)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "ring", e => ((OpenRingElement)e).Sweep = 270);
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep"));
            tb.Text = typed;
            KeyDown(tb, Key.Enter);
            Assert.Equal(expected, DoubleProp(doc.Find(id)!, "Sweep"), 6);
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep")).Text);

            using var ms = new MemoryStream();
            OpenThemeWriter.Save(doc.Model, ms);
            OpenThemeDocument back = OpenThemeLoader.Load(new MemoryStream(ms.ToArray()));
            Assert.Equal(expected, DoubleProp(back.Elements.Single(), "Sweep"), 6);

            Assert.True(doc.History.CanUndo);
            Assert.True(doc.History.Undo());
            Assert.Equal(270, DoubleProp(doc.Find(id)!, "Sweep"), 6);
            return true;
        });
    }

    [Fact]
    public void Ring_SweepGarbage_AddsNoCommandAndKeepsValue()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "ring", e => ((OpenRingElement)e).Sweep = 270);
        ui.Invoke(() =>
        {
            bool undoBefore = doc.History.CanUndo;
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep"));
            tb.Text = "abc";
            KeyDown(tb, Key.Enter);
            Assert.Equal(270, DoubleProp(doc.Find(id)!, "Sweep"), 6);
            Assert.Equal(undoBefore, doc.History.CanUndo);
            return true;
        });
    }

    [Fact]
    public void Ring_Sweep_MultiSelectMixed_MinZeroClamp()
    {
        using var ui = new UiSession();
        EditorDocument? doc = null;
        string[] ids = Array.Empty<string>();
        var window = ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            var a = (OpenRingElement)ElementFactory.Create(doc, "ring")!;
            var b = (OpenRingElement)ElementFactory.Create(doc, "ring")!;
            a.Sweep = 100; b.Sweep = 200;
            doc.Model.Elements = new List<OpenElement> { a, b };
            ids = new[] { a.Id, b.Id };
            doc.Selection.SetIds(ids);
            var win = new EditorWindow(doc, "pp");
            win.UpdateLayout();
            return win;
        });
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep"));
            tb.Text = "-7";
            KeyDown(tb, Key.Enter);
            foreach (var i in ids) Assert.Equal(0, DoubleProp(doc!.Find(i)!, "Sweep"), 6);
            return true;
        });
    }

    [Fact]
    public void Ring_ThicknessAboveDiameter_ClampsToDiameter()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.thickness"));
            tb.Text = "99999";
            KeyDown(tb, Key.Enter);
            int diameter = IntProp(doc.Find(id)!, "Diameter");
            Assert.Equal(diameter, IntProp(doc.Find(id)!, "Thickness"));
            Assert.Equal(diameter.ToString(), Assert.IsType<TextBox>(Find(window, "Edt.Prop.thickness")).Text);
            return true;
        });
    }

    [Fact]
    public void Bar_CornerRadius500_ClampsToHalfThickness()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "bar");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.cornerRadius"));
            tb.Text = "500";
            KeyDown(tb, Key.Enter);
            Assert.Equal(IntProp(doc.Find(id)!, "Thickness") / 2, IntProp(doc.Find(id)!, "CornerRadius"));
            return true;
        });
    }

    [Fact]
    public void Chart_BindingMaxZero_ClampsToOne()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "chart");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.binding.max"));
            tb.Text = "0";
            KeyDown(tb, Key.Enter);
            Assert.NotNull(doc.Find(id)!.Binding);
            Assert.Equal(1, doc.Find(id)!.Binding!.Max, 6);
            return true;
        });
    }

    [Fact]
    public void Hand_PivotXMinus20000_ClampsToMinus9999()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "hand");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.pivotX"));
            tb.Text = "-20000";
            KeyDown(tb, Key.Enter);
            Assert.Equal(-9999, IntProp(doc.Find(id)!, "PivotX"));
            return true;
        });
    }

    [Fact]
    public void Hand_StartAngle400_ClampsTo360()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "hand");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.startAngle"));
            tb.Text = "400";
            KeyDown(tb, Key.Enter);
            Assert.Equal(360, DoubleProp(doc.Find(id)!, "StartAngle"), 6);
            return true;
        });
    }

    [Fact]
    public void Hand_Sweep800_ClampsTo720()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "hand");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.sweep"));
            tb.Text = "800";
            KeyDown(tb, Key.Enter);
            Assert.Equal(720, DoubleProp(doc.Find(id)!, "Sweep"), 6);
            return true;
        });
    }

    [Fact]
    public void Ring_StartAngleClamp_IsOneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            double before = DoubleProp(doc.Find(id)!, "StartAngle");
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.startAngle"));
            tb.Text = "400";
            KeyDown(tb, Key.Enter);
            Assert.True(doc.History.CanUndo, "Clamped entry must commit.");
            doc.History.Undo();
            Assert.Equal(before, DoubleProp(doc.Find(id)!, "StartAngle"), 6);
            Assert.False(doc.History.CanUndo, "Clamp must be exactly one undo step.");
            return true;
        });
    }

    private static double DoubleProp(object element, string name) =>
        Convert.ToDouble(element.GetType().GetProperty(name)?.GetValue(element) ?? throw new InvalidOperationException("No property " + name));

    // P4: X/Y clamp to the int16 range; W/H editability.
    [Theory]
    [InlineData("x", "70000", 32767)]
    [InlineData("y", "-70000", -32768)]
    public void XY_ClampToInt16Range(string field, string entry, int expected)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop." + field));
            tb.Text = entry;
            KeyDown(tb, Key.Enter);
            var el = doc.Find(id)!;
            Assert.Equal(expected, field == "x" ? el.X : el.Y);
            return true;
        });
    }

    // T57 RED: H row drives the font size for text kinds (field-order table unchanged: height is a geometry row).
    [Theory]
    [InlineData("label")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void T57_TextKinds_HeightIsEditable(string kind)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, kind);
        ui.Invoke(() =>
        {
            Assert.False(Assert.IsType<TextBox>(Find(window, "Edt.Prop.height")).IsReadOnly, kind + " H must be editable (T57).");
            return true;
        });
    }

    // T57 iter2 RED: H row shows the measured (window ctx) height; typing H fits the font; range 1..8192 (font clamps 4..512).
    private static double MeasuredHeight(Window window, EditorDocument doc, string id) =>
        ((Func<double>)(() =>
        {
            var text = (OpenTurzx.Core.Render.ITextRasterizer)typeof(EditorWindow)
                .GetField("_text", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .GetValue(window)!;
            var ctx = new OpenTurzx.Core.Render.RenderGeometryContext(text, null, DateTime.Now) { NetMode = ((EditorWindow)window).NetUnitSource() };
            var b = OpenTurzx.Editor.ElementGeometry.Bounds(doc.Find(id)!, ctx);
            return b.Bottom - b.Top;
        }))();

    private static OpenTurzx.Core.OpenTheme.OpenFont FontOf(OpenTurzx.Core.OpenTheme.OpenElement el) => el switch
    {
        OpenTurzx.Core.OpenTheme.OpenLabelElement l => l.Font,
        OpenTurzx.Core.OpenTheme.OpenDateTimeElement d => d.Font,
        OpenTurzx.Core.OpenTheme.OpenWeatherElement w => w.Font,
        _ => throw new InvalidOperationException(),
    };

    [Theory]
    [InlineData("label")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void T57b_TextKinds_HeightRowShowsRoundedMeasuredHeight(string kind)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, kind, e => { if (e is OpenTurzx.Core.OpenTheme.OpenLabelElement l) l.Text = "Hello World"; });
        ui.Invoke(() =>
        {
            int expected = (int)Math.Round(MeasuredHeight(window, doc, id));
            Assert.True(expected > 0);
            Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Assert.IsType<TextBox>(Find(window, "Edt.Prop.height")).Text);
            return true;
        });
    }

    [Theory]
    [InlineData("label")]
    [InlineData("datetime")]
    [InlineData("weather")]
    public void T57b_TypedHeight_FitsFont_WidthUntouched_OneUndoRestores(string kind)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, kind, e => { if (e is OpenTurzx.Core.OpenTheme.OpenLabelElement l) l.Text = "Hello World"; });
        ui.Invoke(() =>
        {
            var el = doc.Find(id)!;
            int size0 = FontOf(el).Size;
            int w0 = el switch
            {
                OpenTurzx.Core.OpenTheme.OpenLabelElement l => l.Width,
                OpenTurzx.Core.OpenTheme.OpenDateTimeElement d => d.Width,
                OpenTurzx.Core.OpenTheme.OpenWeatherElement w => w.Width,
                _ => -1,
            };
            double h0 = MeasuredHeight(window, doc, id);
            int typed = (int)Math.Round(h0) + 30;
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.height"));
            tb.Text = typed.ToString(System.Globalization.CultureInfo.InvariantCulture);
            KeyDown(tb, Key.Enter);

            Assert.True(FontOf(el).Size > size0, $"font did not grow: {FontOf(el).Size}");
            Assert.True(Math.Abs(MeasuredHeight(window, doc, id) - typed) <= 2.0, $"measured {MeasuredHeight(window, doc, id)} not near {typed}");
            int w1 = el switch
            {
                OpenTurzx.Core.OpenTheme.OpenLabelElement l => l.Width,
                OpenTurzx.Core.OpenTheme.OpenDateTimeElement d => d.Width,
                OpenTurzx.Core.OpenTheme.OpenWeatherElement w => w.Width,
                _ => -1,
            };
            Assert.Equal(w0, w1);
            Assert.True(doc.History.Undo());
            Assert.Equal(size0, FontOf(el).Size);
            return true;
        });
    }

    [Fact]
    public void T57b_TypedHeight600_IsNotClampedTo512AsPixels()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "label", e => ((OpenTurzx.Core.OpenTheme.OpenLabelElement)e).Text = "Hello World");
        ui.Invoke(() =>
        {
            var el = doc.Find(id)!;
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.height"));
            tb.Text = "600";
            KeyDown(tb, Key.Enter);
            // Range 1..8192: 600 is a valid pixel height; a 512 px clamp would give a measured height of 512.
            double m = MeasuredHeight(window, doc, id);
            Assert.True(Math.Abs(m - 600) <= 3.0, $"measured {m} (font {FontOf(el).Size}): 600 was clamped as pixels");
            return true;
        });
    }

    [Fact]
    public void Label_WidthIsReadOnly_TextualNotResizable()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "label");
        ui.Invoke(() =>
        {
            Assert.True(Assert.IsType<TextBox>(Find(window, "Edt.Prop.width")).IsReadOnly);
            return true;
        });
    }

    [Fact]
    public void Chart_WidthAndHeightAreEditable()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "chart");
        ui.Invoke(() =>
        {
            Assert.False(Assert.IsType<TextBox>(Find(window, "Edt.Prop.width")).IsReadOnly);
            Assert.False(Assert.IsType<TextBox>(Find(window, "Edt.Prop.height")).IsReadOnly);
            return true;
        });
    }

    [Fact]
    public void Ring_WidthEdit_SetsHeightEqualToWidth()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.width"));
            Assert.False(tb.IsReadOnly, "Ring W must be editable.");
            tb.Text = "200";
            KeyDown(tb, Key.Enter);
            // Ring H = W: S03 ring stores the extent as Diameter.
            Assert.Equal(200, IntProp(doc.Find(id)!, "Diameter"));
            return true;
        });
    }

    // ---- T57 iter3 RED: Video element crop fields read-only (spec S03 6.5) -----------------------

    private static string AddVideo(UiSession ui, EditorDocument doc, string id, int x, int y, int cropW, int cropH)
    {
        return ui.Invoke(() =>
        {
            var el = (OpenVideoElement)ElementFactory.Create(doc, "video")!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            el.CropW = cropW;
            el.CropH = cropH;
            el.Source = "bg.png";
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    [Fact]
    public void Video_CropFields_AreReadOnly()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "video", e =>
        {
            var v = (OpenVideoElement)e;
            v.Source = "bg.png";
            v.CropW = 320;
            v.CropH = 240;
        });
        ui.Invoke(() =>
        {
            Assert.True(Assert.IsType<TextBox>(Find(window, "Edt.Prop.cropW")).IsReadOnly, "Video cropW must be read-only");
            Assert.True(Assert.IsType<TextBox>(Find(window, "Edt.Prop.cropH")).IsReadOnly, "Video cropH must be read-only");
            return true;
        });
    }

    [Fact]
    public void Video_WithNullSource_CropFields_AreReadOnly()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "video", e =>
        {
            var v = (OpenVideoElement)e;
            v.Source = null;
            v.CropW = 320;
            v.CropH = 240;
        });
        ui.Invoke(() =>
        {
            Assert.True(Assert.IsType<TextBox>(Find(window, "Edt.Prop.cropW")).IsReadOnly, "Video cropW must be read-only even with null source");
            Assert.True(Assert.IsType<TextBox>(Find(window, "Edt.Prop.cropH")).IsReadOnly, "Video cropH must be read-only even with null source");
            return true;
        });
    }

    [Fact]
    public void Image_WidthHeight_AreEditable()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "image", e =>
        {
            var img = (OpenImageElement)e;
            img.Source = "bg.png";
            img.Width = 320;
            img.Height = 240;
        });
        ui.Invoke(() =>
        {
            Assert.False(Assert.IsType<TextBox>(Find(window, "Edt.Prop.width")).IsReadOnly, "Image width must be editable");
            Assert.False(Assert.IsType<TextBox>(Find(window, "Edt.Prop.height")).IsReadOnly, "Image height must be editable");
            return true;
        });
    }

    [Fact]
    public void Image_Resize_KeepsAspectRatio()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "image", e =>
        {
            var img = (OpenImageElement)e;
            img.Source = "bg.png";
            img.Width = 200;
            img.Height = 100;
        });
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.width"));
            tb.Text = "300";
            KeyDown(tb, Key.Enter);
            Assert.Equal(150.0, DoubleProp(doc.Find(id)!, "Height"), 6);
            return true;
        });
    }

    private static int IntProp(object element, string name) =>
        (int)(element.GetType().GetProperty(name)?.GetValue(element) ?? throw new InvalidOperationException("No property " + name));

    // T1085: property names and element kinds are translated in every shipped language; ids stay raw.
    [Theory]
    [InlineData(null)]
    [InlineData("image")] [InlineData("video")] [InlineData("label")] [InlineData("ring")] [InlineData("bar")]
    [InlineData("chart")] [InlineData("hand")] [InlineData("datetime")] [InlineData("weather")]
    public void Labels_AreTranslatedInAllLanguages_IdsUnchanged(string? kind)
    {
        using var ui = new UiSession();
        EditorDocument? doc = null;
        var window = (EditorWindow)ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            if (kind is not null)
            {
                var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
                doc.Model.Elements = new List<OpenElement> { el };
                doc.Selection.SelectOnly(el.Id);
            }
            return new EditorWindow(doc, "pp");
        });
        ui.Invoke(() =>
        {
            var apply = typeof(EditorWindow).GetMethod("ApplyLanguage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            List<string>? firstIds = null;
            var tags = ShippedTags();
            Assert.Equal(13, tags.Length);
            foreach (var lang in tags)
            {
                var loc = LoadLang(lang);
                apply.Invoke(window, new object[] { loc }); // live language change
                window.UpdateLayout();
                var host = (Panel)window.FindName("PropsHost");
                var ids = CollectPropIds(host).ToList();
                Assert.NotEmpty(ids);
                firstIds ??= ids;
                Assert.Equal(firstIds, ids);
                foreach (var row in host.Children.OfType<DockPanel>())
                {
                    var label = row.Children.OfType<TextBlock>().First();
                    var id = CollectPropIds(row).First();
                    var expected = Translated(loc, "edt.prop." + id);
                    Assert.True(expected == label.Text, $"{lang} {kind}: {id} shows '{label.Text}', want '{expected}'");
                    Assert.Equal(100, label.Width);
                    Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
                    var oneLine = new TextBlock { Text = "X", FontFamily = label.FontFamily, FontSize = label.FontSize };
                    oneLine.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    label.Measure(new Size(100, double.PositiveInfinity));
                    Assert.True(label.DesiredSize.Height <= 2 * oneLine.DesiredSize.Height + 0.5, $"{lang}: '{label.Text}' needs more than two lines");
                    var editor = Find(row, "Edt.Prop." + id)!;
                    Assert.True(expected == AutomationProperties.GetName(editor), $"{lang} {kind}: {id} name '{AutomationProperties.GetName(editor)}'");
                }
                if (kind is not null)
                {
                    var kindText = (TextBlock)Find(window, "Edt.Layers.0.Kind")!;
                    Assert.Equal(Translated(loc, "edt.kind." + kind), kindText.Text);
                    foreach (var p in ((Canvas)window.FindName("PlaceholderCanvas")).Children.OfType<TextBlock>())
                        Assert.Equal(Translated(loc, "edt.kind." + kind), p.Text);
                }
            }
            return true;
        });
    }

    [Fact]
    public void MultiPanel_ShowsNoRawIds()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowMulti(ui, "label", "bar");
        ui.Invoke(() =>
        {
            var panel = (Panel)window.FindName("MultiPanel");
            var raw = OpenThemeSchema.Theme.Select(s => s.Name).Concat(new[] { "font", "fillColor", "trackColor" }).ToHashSet();
            Assert.DoesNotContain(Descend(panel).OfType<TextBlock>(), t => raw.Contains(t.Text) || t.Text.StartsWith("edt.", StringComparison.Ordinal));
            return true;
        });
    }

    private static string Translated(OpenTurzx.Core.Localization.LocalizationService loc, string key)
    {
        var text = loc.Get(key);
        Assert.NotEqual("[!" + key + "]", text);
        return text;
    }

    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(System.IO.Path.Combine(d.FullName, "lang", "en.json"))) d = d.Parent;
        return System.IO.Path.Combine(d!.FullName, "lang");
    }

    private static string[] ShippedTags() =>
        Directory.GetFiles(LangDir(), "*.json").Select(f => System.IO.Path.GetFileNameWithoutExtension(f)!).ToArray();

    private static OpenTurzx.Core.Localization.LocalizationService LoadLang(string lang) =>
        new(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = LangDir(), Setting = lang });

    private static IEnumerable<string> CollectPropIds(DependencyObject root)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) is { } id && id.StartsWith("Edt.Prop.", StringComparison.Ordinal))
        {
            yield return id["Edt.Prop.".Length..];
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            foreach (var hit in CollectPropIds(child)) yield return hit;
        }
    }

    // T1092: yes/no properties are check boxes, never the raw text true/false.
    [Theory]
    [InlineData("image")] [InlineData("video")] [InlineData("label")] [InlineData("datetime")] [InlineData("weather")]
    [InlineData("ring")] [InlineData("bar")] [InlineData("chart")] [InlineData("hand")]
    public void T1092_Single_NoRowShowsTrueOrFalseText(string kind)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, kind);
        ui.Invoke(() => { AssertNoBoolText(window); return true; });
    }

    [Theory]
    [InlineData("label", "weather")] [InlineData("weather", "weather")] [InlineData("video", "video")]
    [InlineData("datetime", "label")] [InlineData("ring", "bar")]
    public void T1092_Multi_NoRowShowsTrueOrFalseText(string kindA, string kindB)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowMulti(ui, kindA, kindB);
        ui.Invoke(() => { AssertNoBoolText(window); return true; });
    }

    [Theory]
    [InlineData("label", "font.bold")]
    [InlineData("datetime", "font.bold")]
    [InlineData("weather", "font.bold")]
    [InlineData("weather", "fahrenheit")]
    [InlineData("video", "portraitMode")]
    public void T1092_BoolCheckBox_WritesModel_OneUndoStep(string kind, string prop)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, kind);
        ui.Invoke(() =>
        {
            var cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop." + prop));
            bool before = BoolValue(doc, id, prop);
            Assert.Equal(before, cb.IsChecked);
            int depth = doc.History.UndoDepth;
            cb.IsChecked = !before;
            Assert.Equal(!before, BoolValue(doc, id, prop));
            Assert.Equal(depth + 1, doc.History.UndoDepth);
            Assert.Equal(!before, Assert.IsType<CheckBox>(Find(window, "Edt.Prop." + prop)).IsChecked);
            doc.History.Undo();
            Assert.Equal(before, BoolValue(doc, id, prop));
            return true;
        });
    }

    [Theory]
    [InlineData("label")] [InlineData("datetime")] [InlineData("weather")]
    public void T1092_FontBoldRow_AndBoldButton_Agree(string kind)
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, kind);
        ui.Invoke(() =>
        {
            CheckBox Row() => Assert.IsType<CheckBox>(Find(window, "Edt.Prop.font.bold"));
            System.Windows.Controls.Primitives.ToggleButton B() =>
                Assert.IsType<FontPickerControl>(Assert.IsType<Border>(Find(window, "Edt.Prop.font")).Child).BoldToggle;
            bool start = BoolValue(doc, id, "font.bold");
            Assert.Equal(start, B().IsChecked);
            Row().IsChecked = !start;
            Assert.Equal(!start, B().IsChecked);
            B().IsChecked = start;
            Assert.Equal(start, BoolValue(doc, id, "font.bold"));
            Assert.Equal(start, Row().IsChecked);
            // Quick writes of one property merge in UndoStack, so the B step is counted on an empty history.
            while (doc.History.CanUndo) doc.History.Undo();
            doc.Selection.SetIds(Array.Empty<string>());
            doc.Selection.SelectOnly(id);
            window.UpdateLayout();
            B().IsChecked = !start;
            Assert.Equal(!start, BoolValue(doc, id, "font.bold"));
            Assert.Equal(!start, Row().IsChecked);
            Assert.Equal(1, doc.History.UndoDepth);
            // The toolbar Undo rebuilds the rows, as in the running app.
            Assert.IsType<Button>(Find(window, "Edt.Undo")).Command.Execute(null);
            window.UpdateLayout();
            Assert.Equal(start, BoolValue(doc, id, "font.bold"));
            Assert.Equal(start, B().IsChecked);
            Assert.Equal(start, Row().IsChecked);
            return true;
        });
    }

    [Fact]
    public void T1092_Multi_MixedBool_IsUnchecked_AndCheckWritesAll()
    {
        using var ui = new UiSession();
        var (window, doc, ids) = ShowMulti(ui, "weather", "weather");
        ui.Invoke(() =>
        {
            var first = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.fahrenheit"));
            ((OpenWeatherElement)doc.Find(ids[0])!).Fahrenheit = true;
            doc.Selection.SetIds(new[] { ids[0] });
            doc.Selection.SetIds(ids);
            window.UpdateLayout();
            var cb = Assert.IsType<CheckBox>(Find(window, "Edt.Prop.fahrenheit"));
            Assert.False(cb.IsChecked);
            int depth = doc.History.UndoDepth;
            cb.IsChecked = true;
            Assert.All(ids, i => Assert.True(((OpenWeatherElement)doc.Find(i)!).Fahrenheit));
            Assert.Equal(depth + 1, doc.History.UndoDepth);
            return true;
        });
    }

    private static bool BoolValue(EditorDocument doc, string id, string prop) => (doc.Find(id), prop) switch
    {
        (OpenLabelElement l, "font.bold") => l.Font.Bold,
        (OpenDateTimeElement d, "font.bold") => d.Font.Bold,
        (OpenWeatherElement w, "font.bold") => w.Font.Bold,
        (OpenWeatherElement w, "fahrenheit") => w.Fahrenheit,
        (OpenVideoElement v, "portraitMode") => v.PortraitMode,
        _ => throw new InvalidOperationException(prop),
    };

    private static void AssertNoBoolText(Window window)
    {
        var host = Assert.IsAssignableFrom<Panel>(window.FindName("PropsHost"));
        Assert.NotEmpty(host.Children);
        var texts = new List<string>();
        void Walk(DependencyObject o)
        {
            if (o is TextBox box) texts.Add(box.Text);
            if (o is TextBlock block) texts.Add(block.Text);
            foreach (var child in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) Walk(child);
        }
        Walk(host);
        Assert.NotEmpty(texts);
        Assert.DoesNotContain(texts, x => bool.TryParse(x, out _));
    }

    // ---- helpers ----

    private static (Window Window, EditorDocument Doc, string Id) ShowSelected(UiSession ui, string kind)
    {
        EditorDocument? doc = null;
        string id = string.Empty;
        var w = ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException("No element for kind " + kind);
            doc.Model.Elements = new List<OpenElement> { el };
            id = el.Id;
            doc.Selection.SelectOnly(id);
            var win = new EditorWindow(doc, "pp");
            win.UpdateLayout();
            return win;
        });
        return (w, doc!, id);
    }

    private static (Window Window, EditorDocument Doc, string[] Ids) ShowMulti(UiSession ui, string kindA, string kindB)
    {
        EditorDocument? doc = null;
        string[] ids = Array.Empty<string>();
        var w = ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            var a = ElementFactory.Create(doc, kindA) ?? throw new InvalidOperationException(kindA);
            var b = ElementFactory.Create(doc, kindB) ?? throw new InvalidOperationException(kindB);
            doc.Model.Elements = new List<OpenElement> { a, b };
            ids = new[] { a.Id, b.Id };
            doc.Selection.SetIds(ids);
            var win = new EditorWindow(doc, "pp");
            win.UpdateLayout();
            return win;
        });
        return (w, doc!, ids);
    }

    // S15 P5 RED: text alignment combo order Right, Center, Left (font.align; S03 2.3 index 0..2 = left, center, right).
    public static IEnumerable<object[]> TextKinds() => new[]
    {
        new object[] { "label" },
        new object[] { "datetime" },
    };

    [Theory]
    [MemberData(nameof(TextKinds))]
    public void Text_AlignmentComboOrderIsRightCenterLeft(string kind)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, kind);
        ui.Invoke(() =>
        {
            var combo = Assert.IsType<ComboBox>(Find(window, "Edt.Prop.font.align"));
            var entries = combo.Items.Cast<object>().Select(o => o.ToString() ?? string.Empty).ToList();
            Assert.Equal(new[] { "Right", "Center", "Left" }, entries, StringComparer.OrdinalIgnoreCase);
            return true;
        });
    }

    // S15 P5 RED: colour order is text colour, then gradient colour (textual only).
    [Fact]
    public void Label_ColourRows_TextColourBeforeGradientColour()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelectedWith(ui, "label", el =>
            ((OpenLabelElement)el).Font.Gradient = new OpenGradient { To = "#FF0000FF", Direction = "vertical" });
        ui.Invoke(() =>
        {
            var colourIds = CollectPropIds(window).Where(f => f is "font.color" or "font.gradient.to").Distinct().ToList();
            Assert.Equal(new[] { "font.color", "font.gradient.to" }, colourIds);
            return true;
        });
    }

    // S15 P5 / spec 6.5 RED: bar thickness (H for ltr) 40 -> 10 re-clamps cornerRadius 20 -> 5 in the same undo step.
    [Fact]
    public void Bar_ThicknessChange_ReclampsCornerRadiusInSameUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedWith(ui, "bar", el =>
        {
            var bar = (OpenBarElement)el;
            bar.Direction = "ltr";
            bar.Thickness = 40;
            bar.CornerRadius = 20;
        });
        ui.Invoke(() =>
        {
            var tb = Assert.IsType<TextBox>(Find(window, "Edt.Prop.height"));
            tb.Text = "10";
            KeyDown(tb, Key.Enter);
            var bar = (OpenBarElement)doc.Find(id)!;
            Assert.Equal(10, bar.Thickness);
            Assert.Equal(5, bar.CornerRadius);
            Assert.True(doc.History.CanUndo);
            doc.History.Undo();
            Assert.False(doc.History.CanUndo, "Thickness and cornerRadius re-clamp must share one undo step.");
            bar = (OpenBarElement)doc.Find(id)!;
            Assert.Equal(40, bar.Thickness);
            Assert.Equal(20, bar.CornerRadius);
            return true;
        });
    }

    // S15 P7 RED: multi-select font row shows "mixed" for differing sizes, applies to every selected label, one undo per session.
    [Fact]
    public void S15_P7_MultiFontSize_DifferentValues_ShowsMixed()
    {
        using var ui = new UiSession();
        var (window, doc, ids) = ShowLabelsClocked(ui, 12, 24, "Segoe UI", "Segoe UI");
        ui.Invoke(() =>
        {
            Assert.NotNull(Find(window, "Edt.Prop.font"));
            var size = new PropertyPanelModel(doc, ids).Fields.Single(f => f.Name == "font.size");
            Assert.True(size.Mixed, "Different font sizes must show the font size as mixed (S15 P7).");
            return true;
        });
    }

    [Fact]
    public void S15_P7_MultiFontSize_SessionAppliesToBoth_OneUndoStep()
    {
        using var ui = new UiSession();
        var (_, doc, ids) = ShowLabelsClocked(ui, 12, 24, "Segoe UI", "Segoe UI");
        ui.Invoke(() =>
        {
            var panel = new PropertyPanelModel(doc, ids);
            // Three size edits in one picker session; the clock advances between them, so only a session key can merge them.
            Assert.True(panel.SetValue("font.size", "20"));
            Assert.True(panel.SetValue("font.size", "30"));
            Assert.True(panel.SetValue("font.size", "36"));
            Assert.Equal(36, ((OpenLabelElement)doc.Find(ids[0])!).Font.Size);
            Assert.Equal(36, ((OpenLabelElement)doc.Find(ids[1])!).Font.Size);
            doc.History.Undo();
            Assert.False(doc.History.CanUndo, "A size session must be exactly one undo step (S15 P7).");
            Assert.Equal(12, ((OpenLabelElement)doc.Find(ids[0])!).Font.Size);
            Assert.Equal(24, ((OpenLabelElement)doc.Find(ids[1])!).Font.Size);
            return true;
        });
    }

    [Fact]
    public void S15_P7_MultiFontFamily_SameValue_ShowsCommon()
    {
        using var ui = new UiSession();
        var (_, doc, ids) = ShowLabelsClocked(ui, 12, 12, "Segoe UI", "Segoe UI");
        ui.Invoke(() =>
        {
            var fam = new PropertyPanelModel(doc, ids).Fields.Single(f => f.Name == "font.family");
            Assert.False(fam.Mixed, "Identical families must show the common value (S15 P7).");
            Assert.Equal("Segoe UI", fam.Value);
            return true;
        });
    }

    [Fact]
    public void S15_P7_MultiFontFamily_SessionTwoEdits_OneUndoStep()
    {
        using var ui = new UiSession();
        var (_, doc, ids) = ShowLabelsClocked(ui, 12, 12, "Segoe UI", "Segoe UI");
        ui.Invoke(() =>
        {
            var panel = new PropertyPanelModel(doc, ids);
            Assert.True(panel.SetValue("font.family", "Arial"));
            Assert.True(panel.SetValue("font.family", "Consolas"));
            Assert.Equal("Consolas", ((OpenLabelElement)doc.Find(ids[0])!).Font.Family);
            doc.History.Undo();
            Assert.False(doc.History.CanUndo, "A family session must be exactly one undo step (S15 P7).");
            Assert.Equal("Segoe UI", ((OpenLabelElement)doc.Find(ids[0])!).Font.Family);
            Assert.Equal("Segoe UI", ((OpenLabelElement)doc.Find(ids[1])!).Font.Family);
            return true;
        });
    }

    // S15 P8 RED: one colour picker session (five colours, then close) = one undo step; unchanged colour = no entry.
    [Fact]
    public void S15_P8_ColourSession_FiveColours_OneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedClocked(ui, "ring");
        ui.Invoke(() =>
        {
            var picker = FindDescendant<ColorPickerControl>(Assert.IsAssignableFrom<DependencyObject>(Find(window, "Edt.Prop.fillColor")));
            Assert.NotNull(picker);
            var model = new PropertyPanelModel(doc, new[] { id });
            string original = model.Fields.Single(f => f.Name == "fillColor").Value;
            var colours = new[]
            {
                Color.FromRgb(255, 0, 0), Color.FromRgb(0, 255, 0), Color.FromRgb(0, 0, 255),
                Color.FromRgb(255, 255, 0), Color.FromRgb(0, 255, 255),
            };
            foreach (var c in colours) picker!.Value = c;
            Assert.Equal(ColorPickerControl.Hex(colours[^1]), model.Fields.Single(f => f.Name == "fillColor").Value);
            doc.History.Undo();
            Assert.False(doc.History.CanUndo, "One picker session must be exactly one undo step (S15 P8).");
            Assert.Equal(original, model.Fields.Single(f => f.Name == "fillColor").Value);
            return true;
        });
    }

    [Fact]
    public void S15_P8_ColourSession_SameColour_NoUndoEntry()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelectedClocked(ui, "ring");
        ui.Invoke(() =>
        {
            var picker = FindDescendant<ColorPickerControl>(Assert.IsAssignableFrom<DependencyObject>(Find(window, "Edt.Prop.fillColor")));
            Assert.NotNull(picker);
            string original = new PropertyPanelModel(doc, new[] { id }).Fields.Single(f => f.Name == "fillColor").Value;
            Assert.True(ColorPickerControl.TryParse(original, out var same));
            int depth = doc.History.UndoDepth;
            picker!.Value = same;
            Assert.Equal(depth, doc.History.UndoDepth);
            Assert.False(doc.History.CanUndo, "Picking the unchanged colour must not add an undo entry (S15 P8).");
            return true;
        });
    }

    // S15 P10 RED: ring/bar segments remember count and gap when toggled off/on.
    [Fact]
    public void S15_P10_RingSegments_ToggleOffOn_RestoresValues()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            // Get ring element and verify initial state
            var ring = (OpenRingElement)doc.Find(id)!;
            Assert.Null(ring.Segments);

            // Turn segments on using PropertyFieldSpec.Command()
            IReadOnlyList<FieldRow>? ringRows = PropertyFieldSpec.Rows("ring");
            Assert.NotNull(ringRows);
            FieldRow? segmentsRow = ringRows.FirstOrDefault(r => r.Id == "segments");
            Assert.NotNull(segmentsRow);
            doc.Execute(PropertyFieldSpec.Command(ring, segmentsRow!, "true"));

            // Re-fetch element after command execution
            ring = (OpenRingElement)doc.Find(id)!;

            // Set arc and gap values
            FieldRow? arcRow = ringRows.FirstOrDefault(r => r.Id == "segments.arc");
            Assert.NotNull(arcRow);
            doc.Execute(PropertyFieldSpec.Command(ring, arcRow!, "30"));

            // Re-fetch element after command execution
            ring = (OpenRingElement)doc.Find(id)!;

            FieldRow? gapRow = ringRows.FirstOrDefault(r => r.Id == "segments.gap");
            Assert.NotNull(gapRow);
            doc.Execute(PropertyFieldSpec.Command(ring, gapRow!, "8"));

            // Re-fetch element after command execution
            ring = (OpenRingElement)doc.Find(id)!;

            // Verify values are set
            Assert.NotNull(ring.Segments);
            Assert.Equal(30.0, ring.Segments.Arc);
            Assert.Equal(8.0, ring.Segments.Gap);

            // Turn segments off
            doc.Execute(PropertyFieldSpec.Command(ring, segmentsRow!, "false"));

            // Re-fetch element after command execution
            ring = (OpenRingElement)doc.Find(id)!;

            // Verify segments is null
            Assert.Null(ring.Segments);

            // Turn segments on again
            doc.Execute(PropertyFieldSpec.Command(ring, segmentsRow!, "true"));

            // Re-fetch element after command execution
            ring = (OpenRingElement)doc.Find(id)!;

            // Verify previous values are restored
            Assert.NotNull(ring.Segments);
            Assert.Equal(30.0, ring.Segments.Arc);
            Assert.Equal(8.0, ring.Segments.Gap);
            return true;
        });
    }

    [Fact]
    public void S15_P10_BarSegments_ToggleOffOn_RestoresValues()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "bar");
        ui.Invoke(() =>
        {
            // Get bar element and verify initial state
            var bar = (OpenBarElement)doc.Find(id)!;
            Assert.Null(bar.Segments);

            // Turn segments on using PropertyFieldSpec.Command()
            IReadOnlyList<FieldRow>? barRows = PropertyFieldSpec.Rows("bar");
            Assert.NotNull(barRows);
            FieldRow? segmentsRow = barRows.FirstOrDefault(r => r.Id == "segments");
            Assert.NotNull(segmentsRow);
            doc.Execute(PropertyFieldSpec.Command(bar, segmentsRow!, "true"));

            // Set length and gap values
            FieldRow? lengthRow = barRows.FirstOrDefault(r => r.Id == "segments.length");
            Assert.NotNull(lengthRow);
            doc.Execute(PropertyFieldSpec.Command(bar, lengthRow!, "20"));

            FieldRow? gapRow = barRows.FirstOrDefault(r => r.Id == "segments.gap");
            Assert.NotNull(gapRow);
            doc.Execute(PropertyFieldSpec.Command(bar, gapRow!, "5"));

            // Verify values are set
            Assert.NotNull(bar.Segments);
            Assert.Equal(20, bar.Segments.Length);
            Assert.Equal(5, bar.Segments.Gap);

            // Turn segments off
            doc.Execute(PropertyFieldSpec.Command(bar, segmentsRow!, "false"));

            // Verify segments is null
            Assert.Null(bar.Segments);

            // Turn segments on again
            doc.Execute(PropertyFieldSpec.Command(bar, segmentsRow!, "true"));

            // Verify previous values are restored
            Assert.NotNull(bar.Segments);
            Assert.Equal(20, bar.Segments.Length);
            Assert.Equal(5, bar.Segments.Gap);
            return true;
        });
    }

    [Fact]
    public void S15_P10_RingSegments_ToggleTwice_RestoresValues()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            // Get ring element and verify initial state
            var ring = (OpenRingElement)doc.Find(id)!;
            Assert.Null(ring.Segments);

            // First toggle on
            IReadOnlyList<FieldRow>? ringRows = PropertyFieldSpec.Rows("ring");
            Assert.NotNull(ringRows);
            FieldRow? segmentsRow = ringRows.FirstOrDefault(r => r.Id == "segments");
            Assert.NotNull(segmentsRow);
            doc.Execute(PropertyFieldSpec.Command(ring, segmentsRow!, "true"));

            FieldRow? arcRow = ringRows.FirstOrDefault(r => r.Id == "segments.arc");
            Assert.NotNull(arcRow);
            doc.Execute(PropertyFieldSpec.Command(ring, arcRow!, "45"));

            FieldRow? gapRow = ringRows.FirstOrDefault(r => r.Id == "segments.gap");
            Assert.NotNull(gapRow);
            doc.Execute(PropertyFieldSpec.Command(ring, gapRow!, "12"));

            Assert.NotNull(ring.Segments);
            Assert.Equal(45.0, ring.Segments.Arc);
            Assert.Equal(12.0, ring.Segments.Gap);

            // Toggle off
            doc.Execute(PropertyFieldSpec.Command(ring, segmentsRow!, "false"));

            // Toggle on again (second time)
            doc.Execute(PropertyFieldSpec.Command(ring, segmentsRow!, "true"));

            // Verify values are restored after second toggle
            Assert.NotNull(ring.Segments);
            Assert.Equal(45.0, ring.Segments.Arc);
            Assert.Equal(12.0, ring.Segments.Gap);
            return true;
        });
    }

    [Fact]
    public void S15_P10_BarSegments_ToggleTwice_RestoresValues()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "bar");
        ui.Invoke(() =>
        {
            // Get bar element and verify initial state
            var bar = (OpenBarElement)doc.Find(id)!;
            Assert.Null(bar.Segments);

            // First toggle on
            IReadOnlyList<FieldRow>? barRows = PropertyFieldSpec.Rows("bar");
            Assert.NotNull(barRows);
            FieldRow? segmentsRow = barRows.FirstOrDefault(r => r.Id == "segments");
            Assert.NotNull(segmentsRow);
            doc.Execute(PropertyFieldSpec.Command(bar, segmentsRow!, "true"));

            FieldRow? lengthRow = barRows.FirstOrDefault(r => r.Id == "segments.length");
            Assert.NotNull(lengthRow);
            doc.Execute(PropertyFieldSpec.Command(bar, lengthRow!, "35"));

            FieldRow? gapRow = barRows.FirstOrDefault(r => r.Id == "segments.gap");
            Assert.NotNull(gapRow);
            doc.Execute(PropertyFieldSpec.Command(bar, gapRow!, "10"));

            Assert.NotNull(bar.Segments);
            Assert.Equal(35, bar.Segments.Length);
            Assert.Equal(10, bar.Segments.Gap);

            // Toggle off
            doc.Execute(PropertyFieldSpec.Command(bar, segmentsRow!, "false"));

            // Toggle on again (second time)
            doc.Execute(PropertyFieldSpec.Command(bar, segmentsRow!, "true"));

            // Verify values are restored after second toggle
            Assert.NotNull(bar.Segments);
            Assert.Equal(35, bar.Segments.Length);
            Assert.Equal(10, bar.Segments.Gap);
            return true;
        });
    }

    // S15 P9 RED: font size clamps to the S03 bounds 4..512 (schema font.size).
    [Theory]
    [InlineData(600, 512)]
    [InlineData(2, 4)]
    public void S15_P9_FontSize_ClampsToS03Bounds(int entry, int expected)
    {
        using var ui = new UiSession();
        var (_, doc, id) = ShowSelectedClocked(ui, "label");
        ui.Invoke(() =>
        {
            var panel = new PropertyPanelModel(doc, new[] { id });
            Assert.True(panel.SetValue("font.size", entry.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                "An out-of-range font size must be clamped and committed, not rejected (S15 P9).");
            Assert.Equal(expected, ((OpenLabelElement)doc.Find(id)!).Font.Size);
            return true;
        });
    }

    private static (Window Window, EditorDocument Doc, string[] Ids) ShowLabelsClocked(UiSession ui, int sizeA, int sizeB, string familyA, string familyB)
    {
        EditorDocument? doc = null;
        string[] ids = Array.Empty<string>();
        var w = ui.ShowOffscreen(() =>
        {
            doc = NewDocumentWith(new SteppingClock());
            // Create and add each label in turn (as the add command does) so NewUniqueId sees the previous id.
            var list = new List<OpenElement>();
            var a = (OpenLabelElement)(ElementFactory.Create(doc, "label") ?? throw new InvalidOperationException("label"));
            list.Add(a);
            doc.Model.Elements = list;
            var b = (OpenLabelElement)(ElementFactory.Create(doc, "label") ?? throw new InvalidOperationException("label"));
            list.Add(b);
            doc.Model.Elements = list;
            Assert.NotEqual(a.Id, b.Id);
            a.Font.Size = sizeA; a.Font.Family = familyA;
            b.Font.Size = sizeB; b.Font.Family = familyB;
            ids = new[] { a.Id, b.Id };
            doc.Selection.SetIds(ids);
            var win = new EditorWindow(doc, "pp");
            win.UpdateLayout();
            return win;
        });
        return (w, doc!, ids);
    }

    private static (Window Window, EditorDocument Doc, string Id) ShowSelectedClocked(UiSession ui, string kind)
    {
        EditorDocument? doc = null;
        string id = string.Empty;
        var w = ui.ShowOffscreen(() =>
        {
            doc = NewDocumentWith(new SteppingClock());
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException("No element for kind " + kind);
            doc.Model.Elements = new List<OpenElement> { el };
            id = el.Id;
            doc.Selection.SelectOnly(id);
            var win = new EditorWindow(doc, "pp");
            win.UpdateLayout();
            return win;
        });
        return (w, doc!, id);
    }

    private static EditorDocument NewDocumentWith(IEditorClock clock) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, clock);

    private static (Window Window, EditorDocument Doc, string Id) ShowSelectedWith(UiSession ui, string kind, Action<OpenElement> configure)
    {
        EditorDocument? doc = null;
        string id = string.Empty;
        var w = ui.ShowOffscreen(() =>
        {
            doc = NewDocument();
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException("No element for kind " + kind);
            configure(el);
            doc.Model.Elements = new List<OpenElement> { el };
            id = el.Id;
            doc.Selection.SelectOnly(id);
            var win = new EditorWindow(doc, "pp");
            win.UpdateLayout();
            return win;
        });
        return (w, doc!, id);
    }

    // T929: datetime "pattern" is an editable choice list (pattern + sample of the present time).
    private static readonly string[] PatternChoices =
    {
        "ddd", "dddd", "dd.MM.yyyy", "d. M. yyyy", "dd.MM.", "yyyy-MM-dd", "dd/MM/yyyy", "d. MMMM yyyy", "HH:mm:ss", "HH:mm", "hh:mm tt",
    };

    private static ComboBox PatternCombo(Window window)
    {
        var combo = Assert.IsType<ComboBox>(Find(window, "Edt.Prop.pattern"));
        combo.ApplyTemplate();
        window.UpdateLayout();
        return combo;
    }

    private static TextBox PatternPart(ComboBox combo) =>
        Assert.IsType<TextBox>(combo.Template.FindName("PART_EditableTextBox", combo));

    private static string Pattern(EditorDocument doc, string id) => ((OpenDateTimeElement)doc.Find(id)!).Pattern;

    [Fact]
    public void T929_Pattern_IsEditableChoiceList_WithSamples()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "datetime");
        ui.Invoke(() =>
        {
            var combo = PatternCombo(window);
            Assert.True(combo.IsEditable);
            var items = combo.Items.Cast<object>().ToList();
            Assert.Equal(PatternChoices, items.Select(i => i.ToString()!).ToArray());
            var culture = ((EditorWindow)window).UiCulture() ?? System.Globalization.CultureInfo.CurrentCulture;
            var expected = PatternChoices.Select(p => OpenTurzx.Core.Render.DateFormatter.Format(p, DateTime.Now, culture)).Take(8).ToArray();
            var samples = items.Select(i => (string)i.GetType().GetProperty("Sample")!.GetValue(i)!).Take(8).ToArray();
            Assert.Equal(expected, samples);
            Assert.Equal(Pattern(doc, id), PatternPart(combo).Text);
            Assert.Equal(64, PatternPart(combo).MaxLength);
            return true;
        });
    }

    [Fact]
    public void T929_Pattern_PickStoresPattern_OneUndoStep()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "datetime");
        ui.Invoke(() =>
        {
            var before = Pattern(doc, id);
            var combo = PatternCombo(window);
            combo.SelectedIndex = 0;
            Assert.Equal("ddd", Pattern(doc, id));
            Assert.Equal("ddd", PatternPart(PatternCombo(window)).Text);
            doc.History.Undo();
            Assert.Equal(before, Pattern(doc, id));
            Assert.False(doc.History.CanUndo, "A pick must add exactly one undo step.");
            return true;
        });
    }

    [Fact]
    public void T929_Pattern_OwnTextCommitsOnEnter_AndSurvivesReselect()
    {
        using var ui = new UiSession();
        var (window, doc, id) = ShowSelected(ui, "datetime");
        ui.Invoke(() =>
        {
            var combo = PatternCombo(window);
            combo.Text = "dd MMM 'at' HH";
            Assert.False(doc.History.CanUndo, "Typing alone must not commit.");
            KeyDown(combo, Key.Enter);
            Assert.Equal("dd MMM 'at' HH", Pattern(doc, id));
            doc.Selection.Clear();
            window.UpdateLayout();
            doc.Selection.SelectOnly(id);
            window.UpdateLayout();
            return true;
        });
        ui.Invoke(() =>
        {
            Assert.Equal("dd MMM 'at' HH", PatternPart(PatternCombo(window)).Text);
            Assert.Equal("dd MMM 'at' HH", Pattern(doc, id));
            doc.History.Undo();
            Assert.False(doc.History.CanUndo, "Enter must add exactly one undo step.");
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    public void T929_Shot_PatternListOpen(OpenTurzx.App.Shell.ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "datetime");
        ui.Invoke(() =>
        {
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, window.Resources);
            window.UpdateLayout();
            var combo = PatternCombo(window);
            combo.IsDropDownOpen = true;
            window.UpdateLayout();
            var popup = FindVisual<System.Windows.Controls.Primitives.Popup>(combo);
            var list = (FrameworkElement)popup.Child;
            list.UpdateLayout();
            var back = (Brush)combo.FindResource("Studio.Surface");
            var visual = new DrawingVisual();
            double w = Math.Max(combo.ActualWidth, list.ActualWidth) + 16, h = combo.ActualHeight + list.ActualHeight + 16;
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(back, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(combo), null, new Rect(8, 8, combo.ActualWidth, combo.ActualHeight));
                dc.DrawRectangle(new VisualBrush(list), null, new Rect(8, 8 + combo.ActualHeight, list.ActualWidth, list.ActualHeight));
            }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w * 1.5), (int)Math.Ceiling(h * 1.5), 144, 144, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "03-work", "ACTIVE_PROJECT"))) d = d.Parent;
            var dir = d is null ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
                : Path.Combine(d.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"T929-pattern-list-{mode.ToString().ToLowerInvariant()}.png");
            using (var s = File.Create(file)) png.Save(s);
            combo.IsDropDownOpen = false;
            Assert.True(list.ActualHeight > 100, "list not laid out");
            return true;
        });
    }

    // T1105: check box rows use the same row pitch as text input rows (user 2026-12-27).
    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    public void T1105_CheckRows_HaveInputRowPitch(OpenTurzx.App.Shell.ThemeMode mode) => T1105_CheckRows(mode, shot: false);

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    public void T1105_Shot_CheckRows(OpenTurzx.App.Shell.ThemeMode mode) => T1105_CheckRows(mode, shot: true);

    private static void T1105_CheckRows(OpenTurzx.App.Shell.ThemeMode mode, bool shot)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            var apply = typeof(EditorWindow).GetMethod("ApplyLanguage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            apply.Invoke(window, new object[] { LoadLang("cs") }); // live language change rebuilds the panel labels
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, window.Resources);
            window.Height = 1500;
            window.UpdateLayout();
            var host = (StackPanel)window.FindName("PropsHost");
            DockPanel Row(string field)
            {
                var node = (FrameworkElement)Find(window, "Edt.Prop." + field)!;
                while (node is not DockPanel) node = (FrameworkElement)node.Parent;
                return (DockPanel)node;
            }
            double Centre(FrameworkElement e) => e.TransformToAncestor(host).Transform(new Point(0, e.ActualHeight / 2)).Y;
            double Mid(string field) => Centre((TextBlock)Row(field).Children[0]);
            void Centred(string field)
            {
                double off = Math.Abs(Centre((FrameworkElement)Find(window, "Edt.Prop." + field)!) - Mid(field));
                Assert.True(off <= 1.0, $"{field}: box and label centres differ by {off}");
            }

            if (shot)
            {
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                var visual = new DrawingVisual();
                double w = host.ActualWidth, h = host.ActualHeight;
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle((Brush)window.FindResource("Studio.Surface"), null, new Rect(0, 0, w, h));
                    dc.DrawRectangle(new VisualBrush(host) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null, new Rect(0, 0, w, h));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(visual);
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                var d = new DirectoryInfo(AppContext.BaseDirectory);
                while (d is not null && !File.Exists(Path.Combine(d.FullName, "03-work", "ACTIVE_PROJECT"))) d = d.Parent;
                var dir = d is null ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
                    : Path.Combine(d.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots");
                Directory.CreateDirectory(dir);
                using (var s = File.Create(Path.Combine(dir, $"T1105-cs-{mode.ToString().ToLowerInvariant()}.png"))) png.Save(s);
            }

            double input = Mid("y") - Mid("x");
            // Pairs of adjacent rows with one-line labels; every check box row of this element is in at least one.
            foreach (var (above, below) in new[] { ("y", "visible"), ("visible", "rotation"), ("segments.gap", "roundCaps"),
                ("roundCaps", "segments"), ("segments", "gradient"), ("gradient", "thresholds"), ("thresholds", "reverse"), ("reverse", "trackVisible"), ("trackVisible", "border") })
            {
                double pitch = Mid(below) - Mid(above);
                Assert.True(Math.Abs(pitch - input) <= 1.0, $"{above} -> {below}: pitch {pitch}, input rows {input}");
            }
            var checks = new[] { "visible", "roundCaps", "reverse", "trackVisible", "border" };
            foreach (var field in checks) Centred(field);

            // T1125: the box starts 2 px right of the input fields (user 2026-12-27).
            double Left(string field) => ((FrameworkElement)Find(window, "Edt.Prop." + field)!).TransformToAncestor(host).Transform(new Point(0, 0)).X;
            foreach (var field in checks) Assert.Equal(Left("width") + 16, Left(field), 1);

            // A wrapped label makes the row taller; box and label stay centred.
            ((TextBlock)Row("visible").Children[0]).Text = "Dlouhy popisek zaskrtavaciho pole na vice radku";
            window.UpdateLayout();
            Assert.True(Row("visible").ActualHeight > 30, "label did not wrap");
            Centred("visible");
            return true;
        });
    }

    // T1109: asset buttons and colour field use the rounded thin border of the other fields (user 2026-12-27).
    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    public void T1109_AssetButtonsAndSwatch_RoundedThinBorder(OpenTurzx.App.Shell.ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            typeof(EditorWindow).GetMethod("ApplyLanguage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, new object[] { LoadLang("cs") }); // one-line labels, as in the reference shot
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, window.Resources);
            window.Height = 1500;
            window.UpdateLayout();
            var picker = FindDescendant<ColorPickerControl>((DependencyObject)Find(window, "Edt.Prop.fillColor")!)!;
            var swatch = (Button)picker.FindName("Swatch");
            var border = ((SolidColorBrush)window.FindResource("Studio.Border")).Color;
            var buttons = new[] { (Button)Find(window, "Edt.Assets.Import")!, (Button)Find(window, "Edt.Assets.RemoveUnused")!, swatch };
            foreach (var b in buttons)
            {
                b.ApplyTemplate(); // the asset buttons sit in a collapsed panel and get no layout pass
                var bd = b.Template.FindName("bd", b) as Border;
                Assert.True(bd is not null, b.Name + ": no rounded border");
                Assert.Equal(new CornerRadius(4), bd!.CornerRadius);
                Assert.Equal(new Thickness(1), bd.BorderThickness);
                Assert.Equal(border, Assert.IsType<SolidColorBrush>(bd.BorderBrush).Color);
                Assert.True(b.Focusable && b.IsTabStop, "button must stay reachable by Tab");
                Assert.NotNull(b.FocusVisualStyle?.Setters.OfType<Setter>().FirstOrDefault(x => x.Property == Control.TemplateProperty));
            }

            // The fill keeps its area: 1 px border + 3 px margin, stretched over the whole button.
            var fill = (FrameworkElement)picker.FindName("SwatchFill");
            Assert.Equal(32, swatch.ActualHeight);
            Assert.Equal(new Point(4, 4), fill.TransformToAncestor(swatch).Transform(new Point(0, 0)));
            Assert.Equal(swatch.ActualWidth - 8, fill.ActualWidth, 1);
            Assert.Equal(24, fill.ActualHeight, 1);

            var popup = (System.Windows.Controls.Primitives.Popup)picker.FindName("Pop");
            picker.OpenPopup();
            Assert.True(popup.IsOpen);
            KeyDown(swatch, Key.Escape);
            Assert.False(popup.IsOpen, "Esc on the swatch must close the popup");

            var host = (StackPanel)window.FindName("PropsHost");
            double Mid(string field)
            {
                var node = (FrameworkElement)Find(window, "Edt.Prop." + field)!;
                while (node is not DockPanel) node = (FrameworkElement)node.Parent;
                var label = (FrameworkElement)((DockPanel)node).Children[0];
                return label.TransformToAncestor(host).Transform(new Point(0, label.ActualHeight / 2)).Y;
            }
            // The colour field ends where the input fields end.
            var width = (FrameworkElement)Find(window, "Edt.Prop.width")!;
            double Edge(FrameworkElement e, double x) => e.TransformToAncestor(host).Transform(new Point(x, 0)).X;
            Assert.True(Math.Abs(Edge(width, width.ActualWidth) - Edge(swatch, swatch.ActualWidth)) <= 0.5,
                $"right edge: input {Edge(width, 0)}+{width.ActualWidth}, swatch {Edge(swatch, 0)}+{swatch.ActualWidth}, picker {picker.ActualWidth}, host {host.ActualWidth}");

            double input = Mid("y") - Mid("x");
            double colour = Math.Abs(Mid("trackColor") - Mid("fillColor"));
            Assert.True(Math.Abs(colour - input) <= 1.0, $"colour rows pitch {colour}, input rows {input}");
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    public void T1109_Shot_Editor(OpenTurzx.App.Shell.ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowSelected(ui, "ring");
        ui.Invoke(() =>
        {
            typeof(EditorWindow).GetMethod("ApplyLanguage", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(window, new object[] { LoadLang("cs") });
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, window.Resources);
            window.Width = 1400;
            window.Height = 1100;
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            double w = root.ActualWidth, h = root.ActualHeight;
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(window.Background, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, w, h) }, null, new Rect(0, 0, w, h));
            }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !File.Exists(Path.Combine(d.FullName, "03-work", "ACTIVE_PROJECT"))) d = d.Parent;
            var dir = d is null ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
                : Path.Combine(d.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots", "T1109");
            Directory.CreateDirectory(dir);
            using (var s = File.Create(Path.Combine(dir, $"T1109-cs-{mode.ToString().ToLowerInvariant()}.png"))) png.Save(s);
            return true;
        });
    }

    private static T FindVisual<T>(DependencyObject root) where T : DependencyObject =>
        Descend(root).OfType<T>().First();

    private static void KeyDown(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target)
            ?? throw new InvalidOperationException("Target is not in a presentation source.");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    private static EditorDocument NewDocument(int width = 320, int height = 240) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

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

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T self) return self;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var hit = FindDescendant<T>(child);
            if (hit is not null) return hit;
        }
        return null;
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }

    // Each read is 5 s later, so consecutive commands fall outside the 1000 ms merge window (ED3).
    private sealed class SteppingClock : IEditorClock
    {
        private DateTimeOffset _now = new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow { get { _now = _now.AddSeconds(5); return _now; } }
    }
}
