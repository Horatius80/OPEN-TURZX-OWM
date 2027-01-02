// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T1591: colour popup E2E - real routed mouse press/move/release on SV, HueBar and AlphaBar of the OPEN popup,
// for every picker kind of state/colour-popup-spec.md (property colours, font.gradient.to, gradient.to,
// thresholds warn/crit, MultiFontColour, BgColorDialog). Old tests set picker.Value directly; a routed
// MouseMove without a prior MouseLeftButtonDown is ignored by the slider hook (ColorPickerControl.Hook),
// so the pre-popup behaviour (f987a847 era: no drag/capture/popup) cannot pass these.
// Off-screen window, no OS input, no focus stealing. Product code is not changed by this test.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E33ColourPopupE2ETests
{
    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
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

        public Popup Pop(ColorPickerControl p) => (Popup)p.FindName("Pop");
        public FrameworkElement Part(ColorPickerControl p, string name) => (FrameworkElement)p.FindName(name);

        public void Open(ColorPickerControl p)
        {
            Window.UpdateLayout();
            p.OpenPopup();
            Flush();
            Assert.Same(p, ColorPickerControl.OpenPicker);
            Assert.True(Pop(p).IsOpen, $"popup not open: loaded={p.IsLoaded} visible={p.IsVisible} size={p.ActualWidth}x{p.ActualHeight} popLoaded={Pop(p).IsLoaded}");
        }

        public void Flush() => Window.Dispatcher.Invoke(() => { Window.UpdateLayout(); }, DispatcherPriority.ApplicationIdle);
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(child, id) is { } hit) return hit;
        return null;
    }

    private static OpenElement Element(EditorDocument doc, string kind, Action<OpenElement> configure)
    {
        var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
        configure(el);
        return el;
    }

    private const string Red = "#FFFF0000";
    private const string Blue = "#FF0000FF";

    private static void Configure(OpenElement el)
    {
        if (el is OpenBarElement b)
        {
            b.FillColor = Red;
            b.Gradient = new OpenGradient { To = Blue, Direction = "horizontal" };
            b.Thresholds = new OpenThresholds { WarnAt = 60, WarnColor = Red, CritAt = 80, CritColor = Blue };
        }
        if (el is OpenLabelElement l)
        {
            l.Font.Color = Red;
            l.Font.Gradient = new OpenGradient { To = Blue, Direction = "vertical" };
        }
    }

    private static void With(string field, Action<Rig> act)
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
            var win = new EditorWindow(doc, "cp");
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

    public static IEnumerable<object[]> Fields() => new[]
    {
        "fillColor", "font.color", "font.gradient.to", "gradient.to", "thresholds.warnColor", "thresholds.critColor", "multi",
    }.Select(f => new object[] { f });

    private static string ModelHex(Rig r, string field)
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
        return ColorPickerControl.TryParse(raw, out var c) ? ColorPickerControl.Hex(c) : raw;
    }

    private static string[] FontColours(Rig r) =>
        r.Doc.Model.Elements!.Cast<OpenLabelElement>().Select(l =>
            ColorPickerControl.TryParse(l.Font.Color, out var c) ? ColorPickerControl.Hex(c) : l.Font.Color).ToArray();

    // --- routed mouse: press, moves, release, exactly like the real input path (never OS input) ---
    private static MouseButtonEventArgs Down(UIElement target, Point pos)
    {
        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = UIElement.MouseLeftButtonDownEvent, Source = target };
        Aim(target, pos); // the product hook reads e.GetPosition(slider)
        target.RaiseEvent(e);
        Assert.True(e.Handled, "MouseLeftButtonDown was not handled by the slider");
        return e;
    }

    // Off-screen the MouseDevice has no active source, so GetPosition falls back to screen 0,0. Give it the popup's
    // own source and the point in that source's client device pixels (in-process reflection, no OS input).
    private static void Aim(UIElement target, Point pos)
    {
        var source = PresentationSource.FromVisual(target);
        Assert.NotNull(source);
        var root = (UIElement)source.RootVisual;
        var client = source.CompositionTarget.TransformToDevice.Transform(
            root.RenderTransform.Value.Transform(target.TranslatePoint(pos, root)));
        SetDeviceField("_inputSource", source);
        SetDeviceField("_lastPosition", client);
        var got = Mouse.GetPosition(target);
        Assert.True((got - pos).Length < 1.5, $"aim missed: want {pos}, got {got}, client {client}");
    }

    private static void SetDeviceField(string name, object? value)
    {
        var f = typeof(MouseDevice).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(f is not null, "MouseDevice field not found: " + name);
        f.SetValue(Mouse.PrimaryDevice, value);
    }

    private static object? GetDeviceField(string name) =>
        typeof(MouseDevice).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Mouse.PrimaryDevice);

    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    // MouseDevice reads the button from GetKeyState, which is per thread: this changes only the test STA thread's
    // own key table (no OS input). Returns the previous table for the caller's finally.
    private static byte[] HoldLeftButton()
    {
        var old = new byte[256];
        Assert.True(GetKeyboardState(old));
        var held = (byte[])old.Clone();
        held[GetSystemMetrics(23 /* SM_SWAPBUTTON */) != 0 ? 2 : 1] |= 0x80;
        Assert.True(SetKeyboardState(held));
        return old;
    }

    private static void Move(UIElement target, Point pos)
    {
        Aim(target, pos);
        var e = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        { RoutedEvent = UIElement.MouseMoveEvent, Source = target };
        target.RaiseEvent(e);
    }

    private static MouseButtonEventArgs Up(UIElement target, Point pos)
    {
        Aim(target, pos);
        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        { RoutedEvent = UIElement.MouseLeftButtonUpEvent, Source = target };
        target.RaiseEvent(e);
        return e;
    }

    /// <summary>Press, moves with the button held, release on a slider of the open popup. Press and every move
    /// must change the model; after the release a move must not. Mouse capture is not asserted (always refused
    /// off-screen).</summary>
    private static void Drag(Rig r, string field, ColorPickerControl p, string sliderName, double[] fractions)
    {
        var slider = (FrameworkElement)r.Part(p, sliderName);
        double w = slider.ActualWidth, h = slider.ActualHeight;
        Assert.True(w > 0 && h > 0, $"{sliderName} has zero size");
        var oldSource = GetDeviceField("_inputSource");
        var oldPosition = GetDeviceField("_lastPosition");
        var keys = HoldLeftButton();
        try
        {
            string before = ModelHex(r, field);
            Down(slider, new Point(fractions[0] * w, fractions[^1] * h));
            Assert.NotEqual(before, ModelHex(r, field)); // the press itself changed the model
            Assert.True(r.Pop(p).IsOpen);
            foreach (var f in fractions.Skip(1))
            {
                before = ModelHex(r, field);
                Move(slider, new Point(f * w, h / 2));
                r.Flush();
                Assert.NotEqual(before, ModelHex(r, field)); // every held move changes the model
                Assert.Same(p, ColorPickerControl.OpenPicker);
                Assert.True(r.Pop(p).IsOpen);
            }
            Up(slider, new Point(fractions[^1] * w, h / 2));
            SetKeyboardState(keys);
            before = ModelHex(r, field);
            Move(slider, new Point(fractions[0] * w, h / 2));
            Assert.Equal(before, ModelHex(r, field)); // released: a hover no longer drags
            Assert.True(r.Pop(p).IsOpen);
        }
        finally
        {
            SetKeyboardState(keys);
            SetDeviceField("_inputSource", oldSource);
            SetDeviceField("_lastPosition", oldPosition);
        }
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void Drag_SV_Hue_Alpha_KeepsPopupOpen_AndModelFollows(string field) => With(field, r =>
    {
        var p = r.Picker(field);
        // Ensure the model starts at a known non-black value so the press assertion is meaningful.
        p.Value = System.Windows.Media.Colors.Red;
        r.Flush();
        p = r.Picker(field); // a changed value rebuilds the property panel: take the live picker
        string original = ModelHex(r, field);
        int depth = r.Doc.History.UndoDepth;
        r.Open(p);
        Drag(r, field, p, "SV", new[] { 0.8, 0.55, 0.35, 0.65 });
        Drag(r, field, p, "HueBar", new[] { 0.15, 0.45, 0.75, 0.3 });
        Drag(r, field, p, "AlphaBar", new[] { 0.25, 0.55, 0.85, 0.45 });
        r.Flush();
        Assert.Same(p, ColorPickerControl.OpenPicker);
        Assert.True(r.Pop(p).IsOpen);
        // one selection = one undo step, applied at Apply
        p.Apply();
        r.Flush();
        Assert.Equal(depth + 1, r.Doc.History.UndoDepth);
        string after = field == "multi" ? FontColours(r)[0] : ModelHex(r, field);
        Assert.NotEqual(original, after);
        Assert.True(r.Doc.History.Undo());
        Assert.Equal(original, field == "multi" ? FontColours(r)[0] : ModelHex(r, field));
    });

    [Fact]
    public void Move_Without_Press_Is_Ignored_NoColourChange() => With("fillColor", r =>
    {
        var p = r.Picker("fillColor");
        r.Open(p);
        string before = ModelHex(r, "fillColor");
        var sv = (FrameworkElement)r.Part(p, "SV");
        Move(sv, new Point(sv.ActualWidth * 0.5, sv.ActualHeight * 0.5));
        r.Flush();
        Assert.Equal(before, ModelHex(r, "fillColor"));
        Assert.True(r.Pop(p).IsOpen);
    });

    // BgColorDialog: drag inside the dialog picker, then Ok keeps the colour, Cancel restores the old one.
    [Theory]
    [InlineData("Ok")]
    [InlineData("Cancel")]
    public void BgColorDialog_Drag_Then_Ok_Keeps_Cancel_Restores(string button) => With("fillColor", r =>
    {
        ColorPickerControl? dialogPicker = null;
        var hookShown = 0;
        string oldBackground = r.Window.Document!.Model.Background;
        var dragged = Colors.Black;
        void Hook(Window w)
        {
            hookShown++;
            try
            {
                dialogPicker = (ColorPickerControl)w.GetType().GetField("_picker", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
                w.UpdateLayout();
                dialogPicker.OpenPopup();
                Drain(w);
                ((FrameworkElement)dialogPicker.FindName("Pop") is Popup pop && pop.Child is FrameworkElement child ? child : dialogPicker).UpdateLayout();
                var slider = (FrameworkElement)dialogPicker.FindName("SV"); // the dialog starts black: a hue drag alone cannot change black
                Assert.True(slider.ActualWidth > 0 && slider.ActualHeight > 0, "dialog SV has zero size");
                var keys = HoldLeftButton();
                var oldSource = GetDeviceField("_inputSource");
                try
                {
                    var start = dialogPicker.Value;
                    Down(slider, new Point(slider.ActualWidth * 0.7, slider.ActualHeight * 0.3));
                    var pressed = dialogPicker.Value;
                    Assert.NotEqual(start, pressed);
                    Move(slider, new Point(slider.ActualWidth * 0.35, slider.ActualHeight * 0.2));
                    Assert.NotEqual(pressed, dialogPicker.Value);
                    dragged = dialogPicker.Value;
                    Up(slider, new Point(slider.ActualWidth * 0.35, slider.ActualHeight * 0.2));
                }
                finally
                {
                    SetKeyboardState(keys);
                    SetDeviceField("_inputSource", oldSource);
                }
                dialogPicker.Apply();
                Drain(r.Window);
                Assert.False(((Popup)dialogPicker.FindName("Pop")).IsOpen);
                var btn = (Button)(Find(w, "Edt.Dlg.BgColor." + button) ?? throw new InvalidOperationException(button));
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            finally { if (w.IsLoaded) w.Close(); }
        }

        // open the real dialog through the same seam E22 uses: class handler on Window.Loaded
        EnsureDialogHandler(Hook);
        try
        {
            var vm = EditorE2EKit.Vm(r.Window);
            vm.MenuCommands.TryGetValue("Background.Colour", out var cmd);
            cmd?.Execute(null);
            if (cmd is null) OpenBackgroundColour(r);
        }
        finally { ClearDialogHandler(); }
        Assert.Equal(1, hookShown);
        Assert.NotNull(dialogPicker);
        string bg = r.Window.Document!.Model.Background;
        if (button == "Ok")
        {
            Color c;
            Assert.True(ColorPickerControl.TryParse(bg, out c));
            Assert.NotEqual(Colors.Black, dragged);
            Assert.Equal(dragged, c); // Apply then Ok keeps exactly the chosen colour
        }
        else
            Assert.Equal(oldBackground, bg);
    });

    private static void OpenBackgroundColour(Rig r)
    {
        // Toolbar flyout route (E22): Toggle Background, invoke Colour.
        EditorE2EKit.Toggle(r.Ui, r.Window, "Edt.Tb.Background");
        Drain(r.Window);
        var el = (UIElement)(Find(r.Window, "Edt.Tb.Background.Colour") ?? throw new InvalidOperationException("Edt.Tb.Background.Colour"));
        ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(el)!.GetPattern(PatternInterface.Invoke)).Invoke();
        Drain(r.Window);
    }

    // Class-handler seams (same pattern as E22, kept local so both can coexist).
    private static volatile Action<Window>? _e33Hook;
    private static int _e33Registered;

    private static void EnsureDialogHandler(Action<Window> hook)
    {
        _e33Hook = hook;
        if (Interlocked.Exchange(ref _e33Registered, 1) == 0)
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
            {
                var h = _e33Hook;
                if (h is null || sender is not Window w || AutomationProperties.GetAutomationId(w) != "Edt.Dlg.BgColor") return;
                w.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => h(w)));
            }));
    }

    private static void ClearDialogHandler() => _e33Hook = null;

    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    // PNGs of the open popup, dark and light, 1:1 pixels (ticket acceptance).
    [Fact]
    [Trait("Category", "Screenshots")]
    public void Popup_Dark_And_Light_Png()
    {
        var env = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        var dir = string.IsNullOrWhiteSpace(env) ? Path.Combine(RepoRoot(), "work", "e2e", "color-popup-v0.2.0") : env;
        Directory.CreateDirectory(dir);
        foreach (var (mode, name) in new[] { (OpenTurzx.App.Shell.ThemeMode.Dark, "dark"), (OpenTurzx.App.Shell.ThemeMode.Light, "light") })
            With("fillColor", r =>
            {
                ThemeManager.Apply(mode, r.Window.Resources);
                r.Flush(); // pump Loaded and the theme refresh before taking the live picker
                var p = r.Picker("fillColor");
                r.Open(p);
                var child = (FrameworkElement)r.Pop(p).Child;
                child.UpdateLayout();
                var size = new Size(child.ActualWidth + 12, child.ActualHeight + 12);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(child) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(-6, -6, size.Width, size.Height) },
                        null, new Rect(size));
                var bmp = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(visual);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var fs = File.Create(Path.Combine(dir, $"color-popup-e33-{name}.png"));
                png.Save(fs);
                Assert.True(new FileInfo(Path.Combine(dir, $"color-popup-e33-{name}.png")).Length > 0);
            });
    }
}