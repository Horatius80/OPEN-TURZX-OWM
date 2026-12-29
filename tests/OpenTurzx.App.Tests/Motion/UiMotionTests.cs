// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenTurzx.App.Motion;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Motion;

// T950: ui.animations + UiMotion. Off-screen only. UiMotion state is static, so the class shares the "Views" collection.
[Collection("Views")]
public class UiMotionTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    private JsonNode? _value;

    private void Run(Action<Window, Border> body)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var target = new Border { Width = 50, Height = 50 };
            var w = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, Content = target };
            UiSession.PlaceOffscreen(w);
            try
            {
                UiMotion.Attach(() => _value);
                w.Show();
                Pump(w);
                body(w, target);
            }
            finally
            {
                _value = null;
                UiMotion.Attach(() => _value);
                w.Close();
            }
            return true;
        });
    }

    private static void Pump(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // Runs the dispatcher (timers included) until the condition holds or the limit passes.
    private static void PumpUntil(Func<bool> done, int limitMs = 3000)
    {
        var clock = Stopwatch.StartNew();
        while (!done() && clock.ElapsedMilliseconds < limitMs)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("{}")]
    public void Missing_or_invalid_value_is_off(string? json) => Run((_, target) =>
    {
        _value = json is null ? null : JsonNode.Parse(json);
        Assert.False(UiMotion.Enabled);
        Assert.Equal(PopupAnimation.None, UiMotion.PopupValue);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.25, Long);
        Assert.False(target.HasAnimatedProperties);
        Assert.Equal(0.25, target.ReadLocalValue(UIElement.OpacityProperty));
    });

    [Fact]
    public void Switching_is_live_and_popup_resource_follows() => Run((_, _) =>
    {
        var app = Application.Current;
        PumpUntil(() => app.Resources[UiMotion.PopupResourceKey] is PopupAnimation.None);
        Assert.Equal(PopupAnimation.None, app.Resources[UiMotion.PopupResourceKey]);

        _value = JsonValue.Create(true);
        Assert.True(UiMotion.Enabled);
        PumpUntil(() => app.Resources[UiMotion.PopupResourceKey] is PopupAnimation.Fade);
        Assert.Equal(PopupAnimation.Fade, app.Resources[UiMotion.PopupResourceKey]);

        _value = JsonValue.Create(false);
        PumpUntil(() => app.Resources[UiMotion.PopupResourceKey] is PopupAnimation.None);
        Assert.Equal(PopupAnimation.None, app.Resources[UiMotion.PopupResourceKey]);
    });

    [Fact]
    public void On_runs_one_finite_animation_and_leaves_no_clock() => Run((w, target) =>
    {
        _value = JsonValue.Create(true);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.2, TimeSpan.FromMilliseconds(100));
        Assert.True(target.HasAnimatedProperties);
        PumpUntil(() => !target.HasAnimatedProperties);
        Assert.False(target.HasAnimatedProperties);
        Assert.Equal(0.2, target.Opacity);
    });

    [Fact]
    public void Turning_off_during_a_run_finishes_it() => Run((_, target) =>
    {
        _value = JsonValue.Create(true);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.9, Long);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.1, Long);
        Assert.True(target.HasAnimatedProperties);

        Task.Run(() => _value = JsonValue.Create(false)).Wait();
        PumpUntil(() => !target.HasAnimatedProperties);

        Assert.False(target.HasAnimatedProperties);
        Assert.Equal(0.1, target.ReadLocalValue(UIElement.OpacityProperty));
        Assert.Equal(0.1, target.Opacity);
    });

    [Fact]
    public void Hidden_target_and_bad_arguments_are_set_at_once() => Run((w, target) =>
    {
        _value = JsonValue.Create(true);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.3, TimeSpan.Zero);
        Assert.False(target.HasAnimatedProperties);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.4, TimeSpan.FromSeconds(-1));
        Assert.False(target.HasAnimatedProperties);
        UiMotion.Animate(target, FrameworkElement.WidthProperty, double.NaN, Long);
        Assert.False(target.HasAnimatedProperties);
        Assert.True(double.IsNaN(target.Width));

        w.Hide();
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.6, Long);
        Assert.False(target.HasAnimatedProperties);
        Assert.Equal(0.6, target.Opacity);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FadeOpacity_setter_and_helpers_move_opacity(bool on) => Run((_, target) =>
    {
        _value = JsonValue.Create(on);
        var style = new Style(typeof(Border));
        style.Setters.Add(new Setter(UiMotion.FadeOpacityProperty, 0.0));
        target.Style = style;
        Assert.Equal(on, target.HasAnimatedProperties);
        PumpUntil(() => !target.HasAnimatedProperties);
        Assert.Equal(0.0, target.Opacity);

        UiMotion.FadeIn(target);
        Assert.Equal(on, target.HasAnimatedProperties);
        PumpUntil(() => !target.HasAnimatedProperties);
        Assert.Equal(1.0, target.Opacity);

        UiMotion.FadeOut(target);
        Assert.Equal(on, target.HasAnimatedProperties);
        PumpUntil(() => !target.HasAnimatedProperties);
        Assert.Equal(0.0, target.Opacity);
    });

    // T951
    private sealed class HalfWay : IEasingFunction
    {
        public double Ease(double normalizedTime) => 0.5;
    }

    [Fact]
    public void Easing_is_applied_to_the_run() => Run((_, target) =>
    {
        _value = JsonValue.Create(true);
        UiMotion.Animate(target, UIElement.OpacityProperty, 0.2, Long, new HalfWay());
        PumpUntil(() => Math.Abs(target.Opacity - 0.6) < 1e-6);
        Assert.Equal(0.6, target.Opacity, 6);
    });

    private static (RailView Rail, Func<string, Button> Button) ShowRail(Window w)
    {
        var rail = new RailView();
        w.Height = 700;
        w.Width = 300;
        w.Content = rail;
        Pump(w);
        return (rail, name => (Button)rail.FindName(name));
    }

    private static FrameworkElement Marker(Button b) => (FrameworkElement)b.Template.FindName("Marker", b);

    private static double Top(RailView rail, Button b) => b.TransformToAncestor(rail).Transform(default).Y;

    [Fact]
    public void RailView_marker_slides_from_the_old_to_the_new_item() => Run((w, _) =>
    {
        var (rail, button) = ShowRail(w);
        _value = JsonValue.Create(true);
        double offset = Top(rail, button("NavInfo")) - Top(rail, button("NavSysInfo"));
        Assert.True(offset < 0);

        rail.ActiveNav = "Nav.SysInfo";

        var shift = Assert.IsType<TranslateTransform>(Marker(button("NavSysInfo")).RenderTransform);
        Assert.True(shift.HasAnimatedProperties);
        Assert.Equal(0.0, shift.ReadLocalValue(TranslateTransform.YProperty));
        PumpUntil(() => shift.Y < 0);
        Assert.InRange(shift.Y, offset, -double.Epsilon);
        PumpUntil(() => !shift.HasAnimatedProperties);
        Assert.False(shift.HasAnimatedProperties);
        Assert.Equal(0.0, shift.Y);
        Assert.Equal(Visibility.Visible, Marker(button("NavSysInfo")).Visibility);
        Assert.Null(button("NavInfo").Tag);

        rail.ActiveNav = "Nav.SysInfo";
        Assert.False(shift.HasAnimatedProperties);
    });

    [Fact]
    public void RailView_fast_changes_end_at_the_last_item() => Run((w, _) =>
    {
        var (rail, button) = ShowRail(w);
        _value = JsonValue.Create(true);
        rail.ActiveNav = "Nav.Settings";
        rail.ActiveNav = "Nav.SysInfo";
        rail.ActiveNav = "Nav.Settings";

        var shift = Assert.IsType<TranslateTransform>(Marker(button("NavSettings")).RenderTransform);
        Assert.True(shift.HasAnimatedProperties);
        PumpUntil(() => !shift.HasAnimatedProperties && !Marker(button("NavSysInfo")).RenderTransform.HasAnimatedProperties);
        Assert.Equal(0.0, shift.Y);
        Assert.Equal(Visibility.Visible, Marker(button("NavSettings")).Visibility);
        Assert.Equal(Visibility.Collapsed, Marker(button("NavSysInfo")).Visibility);
        Assert.Equal(Visibility.Collapsed, Marker(button("NavInfo")).Visibility);
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void RailView_marker_stays_still_when_off_or_hidden(bool on, bool hide) => Run((w, _) =>
    {
        var (rail, button) = ShowRail(w);
        _value = JsonValue.Create(on);
        if (hide) w.Hide();

        rail.ActiveNav = "Nav.SysInfo";

        var marker = Marker(button("NavSysInfo"));
        Assert.Equal("Active", button("NavSysInfo").Tag);
        Assert.False(marker.RenderTransform.HasAnimatedProperties);
        Assert.False(marker.RenderTransform is TranslateTransform);
    });
}
