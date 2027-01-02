// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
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

// T1590: every colour popup of the editor survives refresh, edits live, one undo step per selection.
// Off-screen window; pickers are driven through their own API and routed events, never OS input.
[Collection("Views")]
public class ColorPopupEditorTests
{
    private static readonly Color[] Steps =
    {
        Color.FromRgb(0x11, 0x22, 0x33), Color.FromRgb(0x44, 0x55, 0x66), Color.FromRgb(0x77, 0x88, 0x99),
    };

    private const string Red = "#FFFF0000";
    private const string Blue = "#FF0000FF";

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    // Ctrl reported as held, without any OS input.
    private sealed class CtrlKeyboard : KeyboardDevice
    {
        public CtrlKeyboard() : base(InputManager.Current) { }
        protected override KeyStates GetKeyStatesFromSystem(Key key) => key == Key.LeftCtrl ? KeyStates.Down : KeyStates.None;
    }

    private sealed class Rig
    {
        public required UiSession Ui;
        public required EditorWindow Window;
        public required EditorDocument Doc;
        public required string Id;

        public ColorPickerControl Picker(string field) => field == "multi"
            ? (ColorPickerControl)Window.FindName("MultiFontColour")
            : Assert.IsType<ColorPickerControl>(Find(Window, "Edt.Prop." + field));

        public void Open(ColorPickerControl p)
        {
            Window.UpdateLayout();
            p.OpenPopup();
            Flush();
            Assert.Same(p, ColorPickerControl.OpenPicker);
        }

        public void Flush() => Window.Dispatcher.Invoke(() => { Window.UpdateLayout(); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (Find(child, id) is { } hit) return hit;
        }
        return null;
    }

    private static bool InTree(DependencyObject root, object node) =>
        ReferenceEquals(root, node) || LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().Any(c => InTree(c, node));

    private static OpenElement Element(EditorDocument doc, string kind, Action<OpenElement> configure)
    {
        var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
        configure(el);
        return el;
    }

    private static void Configure(OpenElement el)
    {
        if (el is OpenBarElement b)
        {
            b.Gradient = new OpenGradient { To = Blue, Direction = "horizontal" };
            b.Thresholds = new OpenThresholds { WarnAt = 60, WarnColor = Red, CritAt = 80, CritColor = Blue };
        }
        if (el is OpenLabelElement l)
        {
            l.Font.Gradient = new OpenGradient { To = Blue, Direction = "vertical" };
        }
    }

    private static void With(string field, Action<Rig> act, string themeKey = "cp")
    {
        bool multi = field == "multi";
        string kind = field is "fillColor" or "gradient.to" || field.StartsWith("thresholds", StringComparison.Ordinal) ? "bar" : "label";
        using var ui = new UiSession();
        EditorDocument? doc = null;
        string id = string.Empty;
        var window = (EditorWindow)ui.ShowOffscreen(() =>
        {
            doc = new EditorDocument(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
            var first = (OpenElement)Element(doc, kind, Configure);
            doc.Model.Elements = new List<OpenElement> { first };
            id = first.Id;
            if (multi)
            {
                ((OpenLabelElement)first).Font.Color = Red;
                var second = Element(doc, "label", e => ((OpenLabelElement)e).Font.Color = Blue);
                doc.Model.Elements = new List<OpenElement> { first, second };
                doc.Selection.SetIds(new[] { first.Id, second.Id });
            }
            else doc.Selection.SelectOnly(id);
            var win = new EditorWindow(doc, themeKey);
            win.UpdateLayout();
            return win;
        });
        ui.Invoke(() =>
        {
            var rig = new Rig { Ui = ui, Window = window, Doc = doc!, Id = id };
            try { act(rig); }
            finally { ColorPickerControl.OpenPicker?.Cancel(); }
            return true;
        });
    }

    private static string Hex(Color c) => ColorPickerControl.Hex(c);

    private static string Model(Rig r, string field)
    {
        var el = r.Doc.Find(r.Id)!;
        string raw = field switch
        {
            "fillColor" => ((OpenBarElement)el).FillColor,
            "gradient.to" => ((OpenBarElement)el).Gradient!.To,
            "thresholds.warnColor" => ((OpenBarElement)el).Thresholds!.WarnColor,
            "thresholds.critColor" => ((OpenBarElement)el).Thresholds!.CritColor,
            "font.gradient.to" => ((OpenLabelElement)el).Font.Gradient!.To,
            _ => ((OpenLabelElement)el).Font.Color,
        };
        return ColorPickerControl.TryParse(raw, out var c) ? Hex(c) : raw;
    }

    private static string[] FontColours(Rig r) => r.Doc.Model.Elements!.Cast<OpenLabelElement>().Select(l => l.Font.Color).ToArray();

    public static IEnumerable<object[]> Fields() => new[]
    {
        "fillColor", "font.color", "font.gradient.to", "gradient.to", "thresholds.warnColor", "thresholds.critColor", "multi",
    }.Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(Fields))]
    public void LiveChanges_KeepPickerOpen_AndApplyIsOneUndoStep(string field) => With(field, r =>
    {
        var picker = r.Picker(field);
        string original = Model(r, field);
        int depth = r.Doc.History.UndoDepth;
        r.Open(picker);
        foreach (var c in Steps)
        {
            picker.Value = c;
            r.Flush();
            Assert.Same(picker, ColorPickerControl.OpenPicker);
            Assert.True(InTree(r.Window, picker), "picker removed from the tree");
            Assert.True(((System.Windows.Controls.Primitives.Popup)picker.FindName("Pop")).IsOpen);
            Assert.Equal(Hex(c), Model(r, field));
        }
        picker.Apply();
        r.Flush();
        Assert.Equal(depth + 1, r.Doc.History.UndoDepth);
        Assert.Equal(Hex(Steps[2]), Model(r, field));
        Assert.True(r.Doc.History.Undo());
        Assert.Equal(original, Model(r, field));
    });

    [Theory]
    [MemberData(nameof(Fields))]
    public void Cancel_LeavesNoUndoStep_AndKeepsRedo(string field) => With(field, r =>
    {
        r.Doc.Execute(new SetPropertyCommand(r.Id, "x", 11L));
        Assert.True(r.Doc.History.Undo());
        var colours = field == "multi" ? FontColours(r) : new[] { Model(r, field) };
        int depth = r.Doc.History.UndoDepth, redo = r.Doc.History.RedoDepth;
        int prompts = 0;
        r.Window.UnsavedChoiceOverride = () => { prompts++; return 2; };
        var picker = r.Picker(field);
        r.Open(picker);
        picker.Value = Steps[0];
        picker.Value = Steps[1];
        r.Flush();
        picker.Cancel();
        r.Flush();
        Assert.Equal(depth, r.Doc.History.UndoDepth);
        Assert.Equal(redo, r.Doc.History.RedoDepth);
        Assert.Equal(colours, field == "multi" ? FontColours(r) : new[] { Model(r, field) });
        Assert.True(r.Window.ConfirmUnsaved());
        Assert.Equal(0, prompts); // still clean after Cancel
    });

    [Fact]
    public void ApplyBackAtStartColour_LeavesNoUndoStep() => With("fillColor", r =>
    {
        var picker = r.Picker("fillColor");
        var start = picker.Value;
        int depth = r.Doc.History.UndoDepth;
        r.Open(picker);
        picker.Value = Steps[0];
        picker.Value = start;
        picker.Apply();
        Assert.Equal(depth, r.Doc.History.UndoDepth);
    });

    [Fact]
    public void Thresholds_TwoColoursOneAfterOther_BothStay() => With("thresholds.warnColor", r =>
    {
        var warn = r.Picker("thresholds.warnColor");
        r.Open(warn);
        warn.Value = Steps[0];
        warn.Apply();
        r.Flush();
        var crit = r.Picker("thresholds.critColor");
        r.Open(crit);
        crit.Value = Steps[1];
        crit.Apply();
        Assert.Equal(Hex(Steps[0]), Model(r, "thresholds.warnColor"));
        Assert.Equal(Hex(Steps[1]), Model(r, "thresholds.critColor"));
    });

    [Fact]
    public void UndoRedoSaveDuplicate_WhileOpen_ChangeNothing() => With("fillColor", r =>
    {
        r.Doc.Execute(new SetPropertyCommand(r.Id, "x", 11L));
        r.Doc.Execute(new SetPropertyCommand(r.Id, "y", 12L));
        Assert.True(r.Doc.History.Undo());
        int saveAsked = 0;
        r.Window.SaveChoiceOverride = () => { saveAsked++; return 0; };
        r.Window.SavePathOverride = () => { saveAsked++; return null; };
        var vm = (EditorViewModel)r.Window.DataContext;
        var picker = r.Picker("fillColor");
        r.Open(picker);
        picker.Value = Steps[0];
        r.Flush();
        int depth = r.Doc.History.UndoDepth, redo = r.Doc.History.RedoDepth, count = r.Doc.Model.Elements!.Count;
        foreach (var name in new[] { "History.Undo", "History.Redo", "File.Save", "File.SaveAs", "File.Apply" })
        {
            var cmd = vm.MenuCommands[name]!;
            if (cmd.CanExecute(null)) cmd.Execute(null);
        }
        var keyboard = new CtrlKeyboard();
        foreach (var key in new[] { Key.D, Key.X, Key.V })
        {
            var e = new KeyEventArgs(keyboard, PresentationSource.FromVisual(r.Window), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            r.Window.RaiseEvent(e);
        }
        Assert.Equal(0, saveAsked);
        Assert.Equal(depth, r.Doc.History.UndoDepth);
        Assert.Equal(redo, r.Doc.History.RedoDepth);
        Assert.Equal(count, r.Doc.Model.Elements!.Count);
        Assert.Equal(Hex(Steps[0]), Model(r, "fillColor"));
        Assert.Same(picker, ColorPickerControl.OpenPicker);
    });

    [Fact]
    public void Close_WhileOpen_RestoresColourBeforeUnsavedCheck() => With("fillColor", r =>
    {
        string original = Model(r, "fillColor");
        int asked = 0;
        r.Window.UnsavedChoiceOverride = () => { asked++; return 2; };
        var picker = r.Picker("fillColor");
        r.Open(picker);
        picker.Value = Steps[0];
        r.Flush();
        r.Window.Close();
        Assert.Null(ColorPickerControl.OpenPicker);
        Assert.Equal(original, Model(r, "fillColor"));
        Assert.Equal(0, asked);
    });

    // T1597: runs with its own recovery folder; the editor reads it when the window is built.
    private static void WithRecovery(Action<Rig, Func<string[]>> act, string themeKey = "cp")
    {
        var folder = Path.Combine(Path.GetTempPath(), "t1597-" + Guid.NewGuid().ToString("N"));
        var previous = EditorWindow.DefaultRecoveryFolder;
        EditorWindow.DefaultRecoveryFolder = folder;
        try
        {
            With("fillColor", r => act(r, () => Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.otheme").Select(CopiedFill).ToArray()
                : Array.Empty<string>()), themeKey);
        }
        finally
        {
            EditorWindow.DefaultRecoveryFolder = previous;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }

    private static string CopiedFill(string path)
    {
        using var stream = File.OpenRead(path);
        var bar = (OpenBarElement)OpenThemeLoader.Load(stream).Elements!.Single();
        Assert.True(ColorPickerControl.TryParse(bar.FillColor, out var c), bar.FillColor);
        return Hex(c);
    }

    // Opens the fill colour of a dirty document with an unapplied colour; hidden = the app lost activation.
    private static ColorPickerControl Preview(Rig r, bool hidden)
    {
        r.Doc.Execute(new SetPropertyCommand(r.Id, "x", 11L));
        var picker = r.Picker("fillColor");
        r.Open(picker);
        picker.Value = Steps[0];
        if (hidden)
        {
            typeof(ColorPickerControl).GetMethod("OnAppDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(picker, new object?[] { null, EventArgs.Empty });
        }
        r.Flush();
        Assert.Equal(!hidden, ((System.Windows.Controls.Primitives.Popup)picker.FindName("Pop")).IsOpen);
        var seenByWindow = typeof(EditorWindow).GetProperty("OpenColourPicker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(r.Window);
        Assert.Same(picker, seenByWindow); // the window guards also hold for a hidden popup
        return picker;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ForceClose_WhileOpen_SafetyCopyHoldsTheStartColour(bool hidden) => WithRecovery((r, copies) =>
    {
        string original = Model(r, "fillColor");
        Preview(r, hidden);
        r.Window.ForceClose();
        Assert.Equal(new[] { original }, copies());
    });

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void AutosaveTick_WhileOpen_WritesNothing_NextTickSaves(bool hidden, bool apply) => WithRecovery((r, copies) =>
    {
        string original = Model(r, "fillColor");
        var picker = Preview(r, hidden);
        r.Window.AutosaveTick(force: true); // a due timer tick
        Assert.Empty(copies());
        if (apply) picker.Apply();
        else picker.Cancel();
        r.Window.AutosaveTick(force: true);
        Assert.Equal(new[] { apply ? Hex(Steps[0]) : original }, copies());
    });

    // T1598: no file action starts while the colour is only a preview.
    [Theory]
    [InlineData("File.New")]
    [InlineData("File.Open")]
    [InlineData("File.Export")]
    public void FileAction_WhileOpen_DoesNothing(string name) => With("fillColor", r =>
    {
        var vm = (EditorViewModel)r.Window.DataContext;
        vm.SetBackgroundColour(Blue); // File.Export needs a background
        int asked = 0;
        r.Window.NewDialogFactory = () =>
        {
            asked++;
            var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
            d.Loaded += (_, _) => d.Close();
            return d;
        };
        r.Window.OpenPathOverride = () => { asked++; return null; };
        r.Window.ExportLossConfirmOverride = _ => { asked++; return false; };
        r.Window.ExportPathOverride = () => { asked++; return null; };
        var picker = Preview(r, hidden: false);
        var cmd = vm.MenuCommands[name]!;
        Assert.True(cmd.CanExecute(null));
        cmd.Execute(null);
        r.Flush();
        Assert.Equal(0, asked);
        Assert.Same(picker, ColorPickerControl.OpenPicker);
        Assert.True(((System.Windows.Controls.Primitives.Popup)picker.FindName("Pop")).IsOpen);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConfirmUnsaved_WhileOpen_SavesTheStartColour(bool hidden)
    {
        var folder = Directory.CreateTempSubdirectory("t1598-").FullName;
        var saved = Path.Combine(folder, "theme.openturzx"); // the theme file of the window
        try
        {
            WithRecovery((r, _) =>
            {
                string original = Model(r, "fillColor");
                ((EditorViewModel)r.Window.DataContext).SetBackgroundColour(Blue);
                r.Window.UnsavedChoiceOverride = () => 1; // save
                Preview(r, hidden);
                Assert.True(r.Window.ConfirmUnsaved());
                Assert.Equal(original, CopiedFill(saved));
                Assert.Null(ColorPickerControl.OpenPicker);
            }, saved);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
