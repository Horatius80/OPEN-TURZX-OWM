// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T1589: colour popup with Cancel/Apply. Off-screen only; input is raised as WPF routed events, never OS input.
[Collection("Views")]
public class ColorPickerPopupTests
{
    private static readonly Color Start = Color.FromRgb(0xE8, 0x56, 0x56);
    private static readonly Color Other = Color.FromRgb(0x3A, 0x7B, 0xD5);

    private sealed class Rig
    {
        public required Window Window;
        public required ColorPickerControl Picker;
        public required Button Outside;
        public readonly List<bool> Ended = new();
        public int Started;
        public Popup Pop => (Popup)Picker.FindName("Pop");
        public TextBox Hex => (TextBox)Picker.FindName("HexBox");
        public T Part<T>(string name) where T : class => (T)Picker.FindName(name);
    }

    private static void Flush(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void WithRig(Action<Rig> act, bool open = true)
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var picker = new ColorPickerControl { Value = Start };
            AutomationProperties.SetAutomationId(picker, "Edt.Pick.Color");
            var outside = new Button { Content = "outside" };
            var panel = new StackPanel();
            panel.Children.Add(picker);
            panel.Children.Add(outside);
            var w = new Window { Width = 360, Height = 200, Content = panel };
            StudioUi.Prepare(w);
            ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Dark, w.Resources);
            UiSession.PlaceOffscreen(w);
            var rig = new Rig { Window = w, Picker = picker, Outside = outside };
            picker.SelectionStarted += (_, _) => rig.Started++;
            picker.SelectionEnded += (_, applied) =>
            {
                Assert.Null(ColorPickerControl.OpenPicker);
                rig.Ended.Add(applied);
            };
            w.Show();
            try
            {
                Flush(w);
                if (open) { picker.OpenPopup(); Flush(w); }
                act(rig);
            }
            finally { picker.Cancel(); w.Close(); }
            return true;
        });
    }

    private static MouseButtonEventArgs Down(UIElement target)
    {
        var e = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
        target.RaiseEvent(e);
        return e;
    }

    private static KeyEventArgs Press(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target);
        Assert.NotNull(source);
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        target.RaiseEvent(e);
        return e;
    }

    private static void Click(ButtonBase b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    // A full key stroke as routed events: KeyDown and KeyUp only follow an unhandled preview.
    private static void Stroke(UIElement target, Key key)
    {
        var preview = Press(target, key);
        if (preview.Handled) return;
        foreach (var routed in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(target)!, 0, key) { RoutedEvent = routed });
    }

    private static Button OpenWithRecent(Rig r)
    {
        ColorSettings.Recent.Clear();
        ColorSettings.AddRecent("#FF3A7BD5");
        r.Picker.OpenPopup();
        Flush(r.Window);
        r.Pop.Child.UpdateLayout();
        var list = r.Part<ItemsControl>("RecentList");
        return (Button)VisualTreeHelper.GetChild(list.ItemContainerGenerator.ContainerFromIndex(0), 0);
    }

    [Fact]
    public void Enter_on_the_Cancel_button_cancels() => WithRig(r =>
    {
        r.Picker.Value = Other;
        Assert.True(Press(r.Part<Button>("CancelBtn"), Key.Enter).Handled);
        Assert.Equal(new[] { false }, r.Ended);
        Assert.Equal(Start, r.Picker.Value);
    });

    [Fact]
    public void Enter_on_a_recent_swatch_applies()
    {
        WithRig(r =>
        {
            var recent = OpenWithRecent(r);
            r.Picker.Value = Colors.Lime;
            Assert.True(Press(recent, Key.Enter).Handled);
            Assert.Equal(new[] { true }, r.Ended);
            Assert.Equal(Colors.Lime, r.Picker.Value);
        }, open: false);
        ColorSettings.Recent.Clear();
    }

    [Theory]
    [InlineData("CancelBtn", false)]
    [InlineData("ApplyBtn", true)]
    public void Space_presses_the_focused_popup_button(string name, bool applied) => WithRig(r =>
    {
        r.Picker.Value = Other;
        Stroke(r.Part<Button>(name), Key.Space);
        Assert.Equal(new[] { applied }, r.Ended);
        Assert.Equal(applied ? Other : Start, r.Picker.Value);
    });

    [Fact]
    public void Space_presses_a_recent_swatch_and_keeps_the_popup_open()
    {
        WithRig(r =>
        {
            Stroke(OpenWithRecent(r), Key.Space);
            Assert.Equal(Other, r.Picker.Value);
            Assert.True(r.Pop.IsOpen);
            Assert.Empty(r.Ended);
        }, open: false);
        ColorSettings.Recent.Clear();
    }

    [Fact]
    public void Space_and_editor_keys_stay_blocked_elsewhere() => WithRig(r =>
    {
        Assert.True(Press(r.Outside, Key.Space).Handled);
        Assert.True(Press(r.Part<Button>("Swatch"), Key.Space).Handled);
        Assert.True(Press(r.Part<Grid>("SV"), Key.Space).Handled);
        Assert.True(Press(r.Part<Button>("CancelBtn"), Key.Delete).Handled);
        Assert.Empty(r.Ended);
    });

    [Fact]
    public void Open_raises_SelectionStarted_and_sets_OpenPicker() => WithRig(r =>
    {
        Assert.Equal(1, r.Started);
        Assert.Same(r.Picker, ColorPickerControl.OpenPicker);
        Assert.True(r.Pop.StaysOpen);
        Assert.Equal("Edt.Pick.Color.Cancel", AutomationProperties.GetAutomationId(r.Part<Button>("CancelBtn")));
        Assert.Equal("Edt.Pick.Color.Apply", AutomationProperties.GetAutomationId(r.Part<Button>("ApplyBtn")));
    });

    [Fact]
    public void Outside_mouse_down_is_swallowed_and_frame_highlighted() => WithRig(r =>
    {
        var e = Down(r.Outside);
        Assert.True(e.Handled);
        Assert.True(r.Pop.IsOpen);
        Assert.Equal(Start, r.Picker.Value);
        var frame = r.Part<Border>("PopFrame");
        Assert.Same(frame.FindResource("Studio.Accent"), frame.BorderBrush);
        Assert.Empty(r.Ended);
    });

    [Fact]
    public void Outside_wheel_is_swallowed_and_inside_events_pass() => WithRig(r =>
    {
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
        r.Outside.RaiseEvent(wheel);
        Assert.True(wheel.Handled);
        Assert.False(Down(r.Part<Grid>("SV")).Handled);
        Assert.False(Down(r.Hex).Handled);
        Assert.False(Press(r.Hex, Key.A).Handled);
        Assert.True(Press(r.Outside, Key.A).Handled);
    });

    [Fact]
    public void Swatch_click_while_open_does_not_close() => WithRig(r =>
    {
        Click(r.Part<Button>("Swatch"));
        Flush(r.Window);
        Assert.True(r.Pop.IsOpen);
        Assert.Equal(1, r.Started);
    });

    [Theory]
    [InlineData("button")]
    [InlineData("enter")]
    public void Apply_keeps_the_colour_and_closes(string how) => WithRig(r =>
    {
        r.Picker.Value = Other;
        if (how == "button") Click(r.Part<Button>("ApplyBtn"));
        else Assert.True(Press(r.Outside, Key.Enter).Handled);
        Assert.False(r.Pop.IsOpen);
        Assert.Equal(Other, r.Picker.Value);
        Assert.Equal(new[] { true }, r.Ended);
        Assert.Null(ColorPickerControl.OpenPicker);
        Assert.Equal(ColorPickerControl.HexArgb(Other), ColorSettings.Recent[0]);
    });

    [Theory]
    [InlineData("button")]
    [InlineData("esc")]
    [InlineData("close")]
    [InlineData("unload")]
    public void Cancel_restores_the_colour(string how) => WithRig(r =>
    {
        r.Picker.Value = Other;
        if (how == "button") Click(r.Part<Button>("CancelBtn"));
        else if (how == "esc") Assert.True(Press(r.Hex, Key.Escape).Handled);
        else if (how == "close") r.Window.Close();
        else { ((Panel)r.Window.Content).Children.Remove(r.Picker); Flush(r.Window); }
        Assert.False(r.Pop.IsOpen);
        Assert.Equal(Start, r.Picker.Value);
        Assert.Equal(new[] { false }, r.Ended);
        Assert.Null(ColorPickerControl.OpenPicker);
    });

    [Fact]
    public void Enter_takes_a_valid_edited_hex_and_resets_an_invalid_one()
    {
        WithRig(r =>
        {
            r.Hex.Text = "#3A7BD5";
            Press(r.Hex, Key.Enter);
            Assert.Equal(Other, r.Picker.Value);
        });
        WithRig(r =>
        {
            r.Hex.Text = "#zz";
            Press(r.Hex, Key.Enter);
            Assert.Equal(Start, r.Picker.Value);
            Assert.Equal("#E85656", r.Hex.Text);
        });
    }

    [Fact]
    public void Recent_colours_lie_in_two_rows_of_eight_and_only_preview()
    {
        ColorSettings.Recent.Clear();
        for (int i = 0; i < 15; i++) ColorSettings.AddRecent($"#FF{i * 10:X2}2040");
        ColorSettings.AddRecent("#803A7BD5");
        WithRig(r =>
        {
            var list = r.Part<ItemsControl>("RecentList");
            r.Pop.Child.UpdateLayout();
            var buttons = Enumerable.Range(0, list.Items.Count)
                .Select(i => (Button)VisualTreeHelper.GetChild(list.ItemContainerGenerator.ContainerFromIndex(i), 0)).ToList();
            Assert.Equal(16, buttons.Count);
            // picker-apply.png: every 24 px button shows an 18 px colour fill.
            Assert.All(buttons, b => Assert.Equal(new Size(18, 18), ((Border)((Grid)b.Content).Children[1]).RenderSize));
            var at = buttons.Select(b => b.TranslatePoint(new Point(), list)).ToList();
            Assert.Equal(2, at.Select(p => Math.Round(p.Y)).Distinct().Count());
            Assert.Equal(8, at.Select(p => Math.Round(p.X)).Distinct().Count());
            Assert.InRange(at.Max(p => p.X) + 24, 223, 225);

            var sv = r.Part<Border>("SvThumb");
            var hue = r.Part<Border>("HueThumb");
            var alpha = r.Part<Border>("AlphaThumb");
            var before = (Canvas.GetLeft(sv), Canvas.GetLeft(hue), Canvas.GetLeft(alpha));
            Click(buttons[0]);
            Assert.Equal(Color.FromArgb(0x80, 0x3A, 0x7B, 0xD5), r.Picker.Value);
            Assert.Equal("#803A7BD5", r.Hex.Text);
            Assert.NotEqual(before.Item1, Canvas.GetLeft(sv));
            Assert.NotEqual(before.Item2, Canvas.GetLeft(hue));
            Assert.NotEqual(before.Item3, Canvas.GetLeft(alpha));
            Assert.True(r.Pop.IsOpen);
            Assert.Empty(r.Ended);
        });
        ColorSettings.Recent.Clear();
    }

    // T1592: the checker under the preview must not show through an opaque colour; with alpha it stays visible.
    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    public void Preview_checker_shows_only_through_alpha(OpenTurzx.App.Shell.ThemeMode mode) => WithRig(r =>
    {
        ThemeManager.Apply(mode, r.Window.Resources);
        var square = (Grid)r.Part<Border>("Preview").Parent;
        var checker = (Border)square.Children[0];

        byte[] Render()
        {
            Flush(r.Window);
            square.UpdateLayout();
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(square), null, new Rect(square.RenderSize));
            var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var px = new byte[32 * 32 * 4];
            bmp.CopyPixels(px, 32 * 4, 0);
            return px;
        }

        (byte[] AsIs, byte[] Hidden) Both(Color value)
        {
            r.Picker.Value = value;
            var asIs = Render();
            checker.Visibility = Visibility.Hidden;
            return (asIs, Render());
        }

        var opaque = Both(Other);
        Assert.Equal(Other.B, opaque.AsIs[(16 * 32 + 16) * 4]); // the render is not empty
        Assert.Equal(opaque.Hidden, opaque.AsIs);
        var translucent = Color.FromArgb(0x80, Other.R, Other.G, Other.B);
        var alpha = Both(translucent);
        Assert.NotEqual(alpha.Hidden, alpha.AsIs);
        r.Picker.Value = Color.FromArgb(0x40, Other.R, Other.G, Other.B); // the product shows the checker again
        var again = Both(Other);
        Assert.Equal(again.Hidden, again.AsIs);
    });

    // T1594: the checker under the closed swatch and recent colours must not show through opaque colours.
    [Theory]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Dark)]
    [InlineData(OpenTurzx.App.Shell.ThemeMode.Light)]
    public void Closed_swatch_checker_shows_only_through_alpha(OpenTurzx.App.Shell.ThemeMode mode) => WithRig(r =>
    {
        ThemeManager.Apply(mode, r.Window.Resources);
        var swatchGrid = (Grid)r.Part<Button>("Swatch").Content;
        var checker = (Border)swatchGrid.Children[0];

        byte[] Render()
        {
            Flush(r.Window);
            swatchGrid.UpdateLayout();
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(swatchGrid), null, new Rect(swatchGrid.RenderSize));
            var bmp = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var px = new byte[32 * 32 * 4];
            bmp.CopyPixels(px, 32 * 4, 0);
            return px;
        }

        (byte[] AsIs, byte[] Hidden) Both(Color value)
        {
            r.Picker.Value = value;
            var asIs = Render();
            checker.Visibility = Visibility.Hidden;
            return (asIs, Render());
        }

        var opaque = Both(Other);
        Assert.Equal(Other.B, opaque.AsIs[(16 * 32 + 16) * 4]);
        Assert.Equal(opaque.Hidden, opaque.AsIs);
        var translucent = Color.FromArgb(0x80, Other.R, Other.G, Other.B);
        var alpha = Both(translucent);
        Assert.NotEqual(alpha.Hidden, alpha.AsIs);
    });

    [Fact]
    public void Recent_colours_checker_shows_only_through_alpha()
    {
        ColorSettings.Recent.Clear();
        ColorSettings.AddRecent("#803A7BD5"); // AddRecent inserts at 0, so the opaque one ends up last
        ColorSettings.AddRecent("#FF1C1C1C");
        WithRig(r =>
        {
            var list = r.Part<ItemsControl>("RecentList");
            r.Pop.Child.UpdateLayout();
            Flush(r.Window); // let bindings evaluate
            Assert.Equal(2, list.Items.Count); // verify items were created
            var opaqueBtn = (Button)VisualTreeHelper.GetChild(list.ItemContainerGenerator.ContainerFromIndex(0), 0);
            var translucentBtn = (Button)VisualTreeHelper.GetChild(list.ItemContainerGenerator.ContainerFromIndex(1), 0);

            byte[] Render(Button btn)
            {
                Flush(r.Window);
                btn.UpdateLayout();
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(btn), null, new Rect(btn.RenderSize));
                var bmp = new RenderTargetBitmap(24, 24, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(visual);
                var px = new byte[24 * 24 * 4];
                bmp.CopyPixels(px, 24 * 4, 0);
                return px;
            }

            // verify the RecentItem property is correct
            var opaqueItem = (ColorPickerControl.RecentItem)list.Items[0];
            var transItem = (ColorPickerControl.RecentItem)list.Items[1];
            Assert.Equal(Visibility.Hidden, opaqueItem.CheckerVisibility);
            Assert.Equal(Visibility.Visible, transItem.CheckerVisibility);

            // opaque #1C1C1C: the binding should have hid the checker
            var opaqueGrid = (Grid)opaqueBtn.Content;
            var opaqueChecker = (Border)opaqueGrid.Children[0];
            var opaqueAsIs = Render(opaqueBtn);
            opaqueChecker.Visibility = Visibility.Visible; // force it visible to prove the binding hid it
            var opaqueShown = Render(opaqueBtn);
            Assert.NotEqual(opaqueShown, opaqueAsIs);

            // translucent #803A7BD5: the binding keeps the checker visible
            var transGrid = (Grid)translucentBtn.Content;
            var transChecker = (Border)transGrid.Children[0];
            var transAsIs = Render(translucentBtn);
            transChecker.Visibility = Visibility.Hidden;
            var transHidden = Render(translucentBtn);
            Assert.NotEqual(transHidden, transAsIs);
        });
        ColorSettings.Recent.Clear();
    }

    [Fact]
    public void After_the_selection_ends_the_window_gets_input_again() => WithRig(r =>
    {
        r.Picker.Apply();
        r.Picker.Apply();
        r.Picker.Cancel();
        Assert.Equal(new[] { true }, r.Ended);
        Assert.False(Down(r.Outside).Handled);
        Assert.False(Press(r.Outside, Key.A).Handled);
        Assert.False(Press(r.Outside, Key.Escape).Handled);
    });

    // Picture for the visual check against picker-apply.png; writes only when OPENTURZX_SCREENSHOT_DIR is set.
    [Fact]
    [Trait("Category", "Screenshots")]
    public void Render_popup_dark_and_light()
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) return;
        Directory.CreateDirectory(dir);
        ColorSettings.Recent.Clear();
        foreach (var hex in new[] { "#16A085", "#C0392B", "#8E8E93", "#5E5CE6", "#34C759", "#FFD60A", "#FF2D55", "#9B59B6",
                     "#2A5DB0", "#7ED321", "#F5A623", "#1C1C1C", "#FFFFFF", "#00D4FF", "#80FFFF", "#E85656" })
            ColorSettings.AddRecent("#FF" + hex[1..]);
        foreach (var (mode, name) in new[] { (OpenTurzx.App.Shell.ThemeMode.Dark, "dark"), (OpenTurzx.App.Shell.ThemeMode.Light, "light") })
            WithRig(r =>
            {
                ThemeManager.Apply(mode, r.Window.Resources);
                r.Picker.OpenPopup();
                Flush(r.Window);
                var child = (FrameworkElement)r.Pop.Child;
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
                using var fs = File.Create(Path.Combine(dir, $"colour-popup-{name}.png"));
                png.Save(fs);
            }, open: false);
        ColorSettings.Recent.Clear();
    }
}
