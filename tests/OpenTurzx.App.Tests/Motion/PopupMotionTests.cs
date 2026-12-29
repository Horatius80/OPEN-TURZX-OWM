// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenTurzx.App.Motion;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Motion;

// T955+: shared Popup animation obeys Motion.Popup (None when ui.animations=false, Fade when true). Off-screen only.
[Collection("Views")]
public class PopupMotionTests
{
    private JsonNode? _value;

    private static string RepoRoot()
    {
        var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return d!.FullName;
    }

    private void AssertTemplatePopup(ControlTemplate template, bool on)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var box = new ComboBox { Template = template };
            box.Items.Add("a");
            var w = new Window { Width = 240, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = box };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                box.ApplyTemplate();
                var popup = (Popup)box.Template.FindName("PART_Popup", box);
                Assert.NotNull(popup);
                Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
            }
            finally
            {
                _value = null;
                UiMotion.Attach(() => _value);
                w.Close();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }
            return true;
        });
    }

    [Theory]
    [InlineData("Theme.ComboBoxTemplate", false)]
    [InlineData("Theme.ComboBoxTemplate", true)]
    [InlineData("Theme.ComboBoxTemplate.Fixed", false)]
    [InlineData("Theme.ComboBoxTemplate.Fixed", true)]
    public void Controls_ComboBoxPopups_FollowUiMotion(string templateKey, bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var dict = new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/Controls.xaml", UriKind.Relative) };
            tpl = (ControlTemplate)dict[templateKey];
            return true;
        });
        AssertTemplatePopup(tpl!, on);
    }

    [Theory]
    [InlineData("S18.ThemeComboT", false)]
    [InlineData("S18.ThemeComboT", true)]
    [InlineData("S18.RotComboT", false)]
    [InlineData("S18.RotComboT", true)]
    public void MainWindow_ComboBoxPopups_FollowUiMotion(string templateKey, bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var prevMain = Application.Current.MainWindow;
            var mw = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(Array.Empty<DeviceInfo>()), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(Array.Empty<DeviceInfo>()), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
                new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = System.IO.Path.Combine(RepoRoot(), "lang"), Setting = "en" }));
            var ddTemplate = (DataTemplate)mw.Resources[new DataTemplateKey(typeof(DeviceDetailViewModel))];
            tpl = (ControlTemplate)ddTemplate.Resources[templateKey];
            typeof(Window).GetMethod("OnClosed", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(mw, new object[] { EventArgs.Empty });
            Application.Current.MainWindow = prevMain;
            return true;
        });
        AssertTemplatePopup(tpl!, on);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StudioStyles_ComboBoxPopup_FollowsUiMotion(bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var dict = new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/StudioStyles.xaml", UriKind.Relative) };
            var style = (Style)dict[typeof(ComboBox)];
            tpl = (ControlTemplate)style.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value;
            return true;
        });
        using var ui2 = UiSession.OnApplicationThread();
        ui2.Invoke(() =>
        {
            var box = new ComboBox { Template = tpl };
            var w = new Window { Width = 240, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = box };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                box.ApplyTemplate();
                var popup = Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount((DependencyObject)System.Windows.Media.VisualTreeHelper.GetChild(box, 0)))
                    .Select(i => System.Windows.Media.VisualTreeHelper.GetChild(System.Windows.Media.VisualTreeHelper.GetChild(box, 0), i))
                    .OfType<Popup>()
                    .Single();
                Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditorWindow_ToolbarPopups_FollowUiMotion(bool on)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            _value = JsonValue.Create(on);
            UiMotion.Attach(() => _value);
            var doc = new OpenTurzx.Editor.EditorDocument(new OpenTurzx.Core.OpenTheme.OpenThemeDocument { Name = "T", Canvas = new OpenTurzx.Core.OpenTheme.OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
            var opener = new OpenTurzx.App.Views.EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
            opener.OpenTheme("Alpha");
            var w = opener.Windows.Single();
            try
            {
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var names = new HashSet<string> { "ArrangeBtn", "AddBtn", "OrientBtn", "BgBtn", "EditBtn", "MoreBtn" };
                var popups = LogicalPopups(w).Where(p => p.PlacementTarget is System.Windows.Controls.Primitives.ToggleButton tb && names.Contains(tb.Name)).ToList();
                Assert.Equal(6, popups.Count);
                foreach (var p in popups)
                {
                    Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, p.PopupAnimation);
                }
            }
            finally
            {
                _value = null;
                UiMotion.Attach(() => _value);
                opener.CloseAll();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditorWindow_PatternComboPopup_FollowsUiMotion(bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var xaml = (string)typeof(OpenTurzx.App.Views.EditorWindow)
                .GetField("PatternComboTemplate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .GetValue(null)!;
            var studio = new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/StudioStyles.xaml", UriKind.Relative) };
            Application.Current.Resources.MergedDictionaries.Add(studio);
            try
            {
                tpl = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(xaml);
            }
            finally
            {
                Application.Current.Resources.MergedDictionaries.Remove(studio);
            }
            return true;
        });
        AssertTemplatePopup(tpl!, on);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SettingsView_Popups_FollowUiMotion(bool on)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            _value = JsonValue.Create(on);
            UiMotion.Attach(() => _value);
            var view = new OpenTurzx.App.Views.SettingsView();
            var w = new Window { Width = 900, Height = 750, WindowStyle = WindowStyle.None, ShowActivated = false, Content = view };
            UiSession.PlaceOffscreen(w);
            try
            {
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                foreach (var name in new[] { "FansPopup", "NetUnitPopup" })
                {
                    var popup = (Popup)view.FindName(name);
                    Assert.NotNull(popup);
                    Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
                }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeviceSubPageView_ComboBoxPopup_FollowsUiMotion(bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var view = new OpenTurzx.App.Views.DeviceSubPageView();
            var comboStyle = (Style)view.Resources["S20.Combo"];
            tpl = (ControlTemplate)comboStyle.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value;
            return true;
        });
        using var ui2 = UiSession.OnApplicationThread();
        ui2.Invoke(() =>
        {
            var box = new ComboBox { Template = tpl };
            var w = new Window { Width = 240, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = box };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                box.ApplyTemplate();
                var root = System.Windows.Media.VisualTreeHelper.GetChild(box, 0);
                var popup = Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(root))
                    .Select(i => System.Windows.Media.VisualTreeHelper.GetChild(root, i))
                    .OfType<Popup>()
                    .Single();
                Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StatusBar_Popups_FollowUiMotion(bool on)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            _value = JsonValue.Create(on);
            UiMotion.Attach(() => _value);
            var bar = new OpenTurzx.App.Editor.Views.StatusBar();
            var w = new Window { Width = 600, Height = 80, WindowStyle = WindowStyle.None, ShowActivated = false, Content = bar };
            UiSession.PlaceOffscreen(w);
            try
            {
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                foreach (var name in new[] { "LangPopup", "ThemePopup" })
                {
                    var popup = (Popup)bar.FindName(name);
                    Assert.NotNull(popup);
                    Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
                }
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CheckS21_ComboBoxPopup_FollowsUiMotion(bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var dict = new ResourceDictionary { Source = new Uri("/OpenTURZX;component/Themes/CheckS21.xaml", UriKind.Relative) };
            var comboStyle = (Style)dict["S20.Combo"];
            tpl = (ControlTemplate)comboStyle.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value;
            return true;
        });
        using var ui2 = UiSession.OnApplicationThread();
        ui2.Invoke(() =>
        {
            var box = new ComboBox { Template = tpl };
            var w = new Window { Width = 240, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = box };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                box.ApplyTemplate();
                var root = System.Windows.Media.VisualTreeHelper.GetChild(box, 0);
                var popup = Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(root))
                    .Select(i => System.Windows.Media.VisualTreeHelper.GetChild(root, i))
                    .OfType<Popup>()
                    .Single();
                Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ColorPickerControl_Popup_FollowsUiMotion(bool on)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            _value = JsonValue.Create(on);
            UiMotion.Attach(() => _value);
            var ctrl = new OpenTurzx.App.Editor.Dialogs.ColorPickerControl();
            var w = new Window { Width = 240, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = ctrl };
            UiSession.PlaceOffscreen(w);
            try
            {
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var popup = (Popup)ctrl.FindName("Pop");
                Assert.NotNull(popup);
                Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FontPickerControl_Popup_FollowsUiMotion(bool on)
    {
        ControlTemplate? tpl = null;
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var ctrl = new OpenTurzx.App.Editor.Dialogs.FontPickerControl();
            var comboStyle = (Style)ctrl.Resources[typeof(ComboBox)];
            tpl = (ControlTemplate)comboStyle.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value;
            return true;
        });
        using var ui2 = UiSession.OnApplicationThread();
        ui2.Invoke(() =>
        {
            var box = new ComboBox { Template = tpl };
            var w = new Window { Width = 240, Height = 120, WindowStyle = WindowStyle.None, ShowActivated = false, Content = box };
            UiSession.PlaceOffscreen(w);
            try
            {
                _value = JsonValue.Create(on);
                UiMotion.Attach(() => _value);
                w.Show();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                box.ApplyTemplate();
                var root = System.Windows.Media.VisualTreeHelper.GetChild(box, 0);
                var popup = Enumerable.Range(0, System.Windows.Media.VisualTreeHelper.GetChildrenCount(root))
                    .Select(i => System.Windows.Media.VisualTreeHelper.GetChild(root, i))
                    .OfType<Popup>()
                    .Single();
                Assert.Equal(on ? PopupAnimation.Fade : PopupAnimation.None, popup.PopupAnimation);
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

    private static IEnumerable<Popup> LogicalPopups(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is Popup p) yield return p;
            foreach (var nested in LogicalPopups(child)) yield return nested;
        }
    }

    private sealed class FixedClock : OpenTurzx.Editor.IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }
}
