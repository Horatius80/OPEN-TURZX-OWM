// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Motion;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Motion;

// T953: the hover/selection fades of the shared ComboBoxItem styles obey ui.animations. Off-screen only.
[Collection("Views")]
public class ListFadeMotionTests
{
    // IsHighlighted has a protected setter; no mouse or keyboard input is emulated.
    private sealed class Probe : ComboBoxItem
    {
        public void Highlight(bool value) => IsHighlighted = value;
    }

    private JsonNode? _value;

    private void Run(string dictionary, bool on, Action<Probe, Border, Border> body, bool selected = false)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var resources = new ResourceDictionary { Source = new Uri($"/OpenTURZX;component/Themes/{dictionary}.xaml", UriKind.Relative) };
            object key = dictionary == "Common" ? typeof(ComboBoxItem) : "S27.ComboItem";
            var item = new Probe { Style = (Style)resources[key], Content = "x", IsSelected = selected };
            var w = new Window { Width = 200, Height = 120, WindowStyle = WindowStyle.None, Content = item };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                body(item, (Border)item.Template.FindName("Hv", item), (Border)item.Template.FindName("Sel", item));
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

    private static void Flip(Border overlay, Action change, double expected, bool on)
    {
        change();
        Assert.Equal(on, overlay.HasAnimatedProperties);
        PumpUntil(() => !overlay.HasAnimatedProperties && overlay.Opacity == expected);
        Assert.False(overlay.HasAnimatedProperties);
        Assert.Equal(expected, overlay.Opacity);
    }

    [Theory]
    [InlineData("Common", false)]
    [InlineData("Common", true)]
    [InlineData("CheckS21", false)]
    [InlineData("CheckS21", true)]
    public void Hover_and_selection_overlays_follow_the_option(string dictionary, bool on) => Run(dictionary, on, (item, hv, sel) =>
    {
        // Rest: invisible from the first frame (no flash while the template is built); OFF starts no clock.
        Assert.Equal(0.0, hv.Opacity);
        Assert.Equal(0.0, sel.Opacity);
        if (!on)
        {
            Assert.False(hv.HasAnimatedProperties);
            Assert.False(sel.HasAnimatedProperties);
        }
        PumpUntil(() => !hv.HasAnimatedProperties && !sel.HasAnimatedProperties);
        Assert.False(hv.HasAnimatedProperties);
        Assert.False(sel.HasAnimatedProperties);
        Assert.Equal(0.0, hv.Opacity);
        Assert.Equal(0.0, sel.Opacity);

        Flip(hv, () => item.Highlight(true), 1.0, on);
        Flip(hv, () => item.Highlight(false), 0.0, on);
        Flip(sel, () => item.IsSelected = true, 1.0, on);
        Flip(sel, () => item.IsSelected = false, 0.0, on);
    });

    [Theory]
    [InlineData("Common", 3)]
    [InlineData("CheckS21", 2)]
    public void Triggers_drive_the_fade_property_and_start_no_actions(string dictionary, int fades) => Run(dictionary, false, (item, _, _) =>
    {
        var triggers = item.Template.Triggers.OfType<Trigger>().ToArray();
        Assert.Equal(fades, triggers.Length);
        foreach (var trigger in triggers)
        {
            Assert.Empty(trigger.EnterActions);
            Assert.Empty(trigger.ExitActions);
            var fade = Assert.Single(trigger.Setters.OfType<Setter>(), s => s.Property == UiMotion.FadeOpacityProperty);
            Assert.Equal(trigger.Property == ComboBoxItem.IsSelectedProperty ? "Sel" : "Hv", fade.TargetName);
            Assert.Equal(1.0, fade.Value);
        }
    });

    [Theory]
    [InlineData("Common", false)]
    [InlineData("Common", true)]
    [InlineData("CheckS21", false)]
    [InlineData("CheckS21", true)]
    public void Item_selected_before_its_template_is_built_shows_the_selection(string dictionary, bool on) => Run(dictionary, on, (_, _, sel) =>
    {
        PumpUntil(() => !sel.HasAnimatedProperties && sel.Opacity == 1.0);
        Assert.Equal(1.0, sel.Opacity);
    }, selected: true);

    private void RunThemeItem(bool on, Action<Probe, Border, Border> body, bool selected = false)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var mw = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(Array.Empty<DeviceInfo>()), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(Array.Empty<DeviceInfo>()), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
                new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = System.IO.Path.Combine(RepoRoot(), "lang"), Setting = "en" }));
            var ddTemplate = (DataTemplate)mw.Resources[new DataTemplateKey(typeof(DeviceDetailViewModel))];
            var style = (Style)ddTemplate.Resources["S18.ThemeItem"];
            var item = new Probe { Style = style, Content = "x", IsSelected = selected };
            var w = new Window { Width = 300, Height = 260, WindowStyle = WindowStyle.None, Content = item };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                body(item, (Border)item.Template.FindName("Hv", item), (Border)item.Template.FindName("Sel", item));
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

    private static string RepoRoot()
    {
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return d!.FullName;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T954_S18ThemeItem_UsesFadeOpacity_NoStoryboards_AndPreselectedShows(bool on)
    {
        RunThemeItem(on, (item, hv, sel) =>
        {
            foreach (var trigger in item.Template.Triggers.OfType<Trigger>())
            {
                Assert.Empty(trigger.EnterActions);
                Assert.Empty(trigger.ExitActions);
            }
            Assert.Equal(0.0, hv.Opacity);
            Assert.Equal(0.0, sel.Opacity);
            Flip(hv, () => item.Highlight(true), 1.0, on);
            Flip(hv, () => item.Highlight(false), 0.0, on);
            Flip(sel, () => item.IsSelected = true, 1.0, on);
            Flip(sel, () => item.IsSelected = false, 0.0, on);
        });

        RunThemeItem(on, (_, _, sel) =>
        {
            PumpUntil(() => !sel.HasAnimatedProperties && sel.Opacity == 1.0);
            Assert.Equal(1.0, sel.Opacity);
        }, selected: true);
    }

    [Fact]
    public void T954_RailNavButton_HasHoverAndFocusOverlays_WithFadeOpacity_AndFocusClearsHover()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var rail = new OpenTurzx.App.Views.RailView();
            var style = (Style)rail.Resources["RailNavButton"];
            var btn = new Button { Style = style };
            var w = new Window { Width = 260, Height = 100, WindowStyle = WindowStyle.None, Content = btn };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(false);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                var root = (Grid)btn.Template.FindName("Root", btn);
                var overlays = root.Children.OfType<Border>().Where(b => b.Name is "Hv" or "Foc").ToList(); // "Prs" is a plain pressed overlay
                Assert.Equal(2, overlays.Count);
                Assert.All(overlays, o => Assert.False(o.IsHitTestVisible));
                Assert.True(overlays.All(o => (double)o.GetValue(UiMotion.FadeOpacityProperty) == 0.0));

                var triggers = btn.Template.Triggers.OfType<Trigger>().ToList();
                var hover = triggers.Single(t => t.Property == UIElement.IsMouseOverProperty);
                var focus = triggers.Single(t => t.Property == UIElement.IsKeyboardFocusedProperty);
                Assert.Single(hover.Setters.OfType<Setter>(), s => s.Property == UiMotion.FadeOpacityProperty && Equals(s.Value, 1.0));
                Assert.Single(focus.Setters.OfType<Setter>(), s => s.Property == UiMotion.FadeOpacityProperty && Equals(s.Value, 1.0));
                Assert.Single(focus.Setters.OfType<Setter>(), s => s.Property == UiMotion.FadeOpacityProperty && Equals(s.Value, 0.0));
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
}
