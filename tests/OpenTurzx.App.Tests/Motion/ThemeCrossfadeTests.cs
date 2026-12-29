// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using OpenTurzx.App.Motion;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Motion;

// T959: light/dark ThemeController.Reapply() cross-fades visible, non-minimized windows via AdornerLayer.
[Collection("Views")]
public class ThemeCrossfadeTests
{
    private sealed class FakeOsTheme : IOsThemeSource
    {
        public bool AppsUseLightTheme { get; set; } = true;
        public bool HighContrast { get; set; }
        public event EventHandler? Changed;
        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void PumpUntil(Func<bool> done, int limitMs = 2000)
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

    private static int AdornerCount(Window w)
    {
        if (w.Content is not UIElement el) return 0;
        var layer = AdornerLayer.GetAdornerLayer(el);
        return layer?.GetAdorners(el)?.Length ?? 0;
    }

    [Fact]
    public void Off_AppliesAtOnce_WithNoAdorner()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            JsonNode? flag = JsonValue.Create(false);
            UiMotion.Attach(() => flag);
            string theme = "light";
            var dict = new ResourceDictionary();
            var ctrl = new ThemeController(new FakeOsTheme(), () => theme, dict);
            var w = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = new Border { Child = new Button { Content = "OK" } } };
            UiSession.PlaceOffscreen(w);
            try
            {
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                ctrl.Track(w);
                theme = "dark";
                ctrl.Reapply();
                Assert.Equal(ThemeMode.Dark, ctrl.Current);
                Assert.Equal(0, AdornerCount(w));
            }
            finally
            {
                flag = null;
                UiMotion.Attach(() => flag);
                w.Close();
            }
            return true;
        });
    }

    [Fact]
    public void On_AddsAdorner_FadesAndRemoves_AndClickPassesThrough()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            JsonNode? flag = JsonValue.Create(true);
            UiMotion.Attach(() => flag);
            string theme = "light";
            var dict = new ResourceDictionary();
            var ctrl = new ThemeController(new FakeOsTheme(), () => theme, dict);
            var btn = new Button { Content = "OK" };
            var w = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = new Border { Child = btn } };
            UiSession.PlaceOffscreen(w);
            try
            {
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                ctrl.Track(w);

                theme = "dark";
                ctrl.Reapply();
                Assert.Equal(1, AdornerCount(w));
                var adorner = AdornerLayer.GetAdornerLayer((UIElement)w.Content)!.GetAdorners((UIElement)w.Content)![0];
                Assert.False(adorner.IsHitTestVisible);
                Assert.False(adorner.Focusable);

                // Double switch during fade removes old overlay and ends cleanly with 0 adorners
                theme = "light";
                ctrl.Reapply();
                Assert.Equal(1, AdornerCount(w));

                PumpUntil(() => AdornerCount(w) == 0);
                Assert.Equal(0, AdornerCount(w));
            }
            finally
            {
                flag = null;
                UiMotion.Attach(() => flag);
                w.Close();
            }
            return true;
        });
    }

    [Fact]
    public void On_SkipsHiddenMinimizedAndClosedWindows()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            JsonNode? flag = JsonValue.Create(true);
            UiMotion.Attach(() => flag);
            string theme = "light";
            var dict = new ResourceDictionary();
            var ctrl = new ThemeController(new FakeOsTheme(), () => theme, dict);
            var hidden = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = new Border() };
            var minimized = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, WindowState = WindowState.Minimized, Content = new Border() };
            var closed = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = new Border() };
            UiSession.PlaceOffscreen(minimized);
            UiSession.PlaceOffscreen(closed);
            try
            {
                minimized.Show();
                closed.Show();
                closed.Close();
                ctrl.Track(hidden);
                ctrl.Track(minimized);
                ctrl.Track(closed);

                theme = "dark";
                ctrl.Reapply();
                Assert.Equal(0, AdornerCount(hidden));
                Assert.Equal(0, AdornerCount(minimized));
                Assert.Equal(0, AdornerCount(closed));
            }
            finally
            {
                flag = null;
                UiMotion.Attach(() => flag);
                minimized.Close();
            }
            return true;
        });
    }
}
