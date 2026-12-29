// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenTurzx.Core.Settings;

namespace OpenTurzx.App.Motion;

// T950: the single gate for UI effects (setting ui.animations, default off).
// OFF = final value at once, no clock. ON = one short run, never repeated, never on an invisible element.
public sealed class UiMotion
{
    public const string PopupResourceKey = "Motion.Popup";

    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan EnterDuration = TimeSpan.FromSeconds(0.1);
    private static readonly TimeSpan ExitDuration = TimeSpan.FromSeconds(0.4);

    // Active runs; touched only on the UI thread.
    private static readonly Dictionary<(IAnimatable, DependencyProperty), AnimationTimeline> Runs = new();

    private static Func<JsonNode?>? _reader;
    private static DispatcherTimer? _timer;
    private static bool? _published;

    public static readonly DependencyProperty FadeOpacityProperty = DependencyProperty.RegisterAttached(
        "FadeOpacity", typeof(double), typeof(UiMotion), new PropertyMetadata(double.NaN, OnFadeOpacityChanged));

    public static bool Enabled => _reader?.Invoke() is JsonValue v && v.TryGetValue(out bool on) && on;

    public static PopupAnimation PopupValue => Enabled ? PopupAnimation.Fade : PopupAnimation.None;

    public static void Attach(SettingsStore store) => Attach(() => store.Model.Get("ui.animations"));

    // The store has no public change event, so the value is polled. A repeated call replaces the reader.
    public static void Attach(Func<JsonNode?> reader)
    {
        _reader = reader;
        _published = null;
        Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        if (_timer?.Dispatcher != dispatcher)
        {
            _timer?.Stop();
            _timer = new DispatcherTimer(PollInterval, DispatcherPriority.Background, (_, _) => Refresh(), dispatcher);
        }
        dispatcher.Invoke(Refresh);
    }

    public static void Animate(DependencyObject target, DependencyProperty dp, double to, TimeSpan duration) =>
        Animate(target, dp, to, duration, null);

    public static void Animate(DependencyObject target, DependencyProperty dp, double to, TimeSpan duration, IEasingFunction? easing)
    {
        Refresh();
        double from = (double)target.GetValue(dp);
        if (target is IAnimatable running && Runs.Remove((running, dp))) running.BeginAnimation(dp, null);
        // The local value is the final value from the start; the clock only covers it while it runs.
        target.SetValue(dp, to);

        if (!Enabled || duration <= TimeSpan.Zero || !double.IsFinite(from) || !double.IsFinite(to)
            || target is not IAnimatable animatable || target is UIElement { IsVisible: false })
        {
            return;
        }

        var animation = new DoubleAnimation(from, to, new Duration(duration), FillBehavior.Stop) { EasingFunction = easing };
        animation.Completed += (_, _) =>
        {
            // A replaced run must not end its successor.
            if (Runs.TryGetValue((animatable, dp), out AnimationTimeline? current) && ReferenceEquals(current, animation))
            {
                Runs.Remove((animatable, dp));
                animatable.BeginAnimation(dp, null);
            }
        };
        Runs[(animatable, dp)] = animation;
        animatable.BeginAnimation(dp, animation);
    }

    public static void FadeIn(UIElement element) => Animate(element, UIElement.OpacityProperty, 1, EnterDuration);

    public static void FadeOut(UIElement element) => Animate(element, UIElement.OpacityProperty, 0, ExitDuration);

    public static double GetFadeOpacity(DependencyObject element) => (double)element.GetValue(FadeOpacityProperty);

    public static void SetFadeOpacity(DependencyObject element, double value) => element.SetValue(FadeOpacityProperty, value);

    private static void OnFadeOpacityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        double to = (double)e.NewValue;
        if (double.IsNaN(to)) return;
        Animate(d, UIElement.OpacityProperty, to, to < (double)e.OldValue ? ExitDuration : EnterDuration);
    }

    private static void Refresh()
    {
        bool on = Enabled;
        if (!on && Runs.Count > 0)
        {
            foreach (var (target, dp) in Runs.Keys) target.BeginAnimation(dp, null);
            Runs.Clear();
        }

        // Written only on change: every Application.Resources write walks all window trees.
        if (on != _published && Application.Current is { } app && app.Dispatcher.CheckAccess())
        {
            app.Resources[PopupResourceKey] = on ? PopupAnimation.Fade : PopupAnimation.None;
            _published = on;
        }
    }
}
