// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T183: shared ComboBox popup follows S41 sec 1 (border 2, radius 1/1/3/3, theme brushes, item radius 2).
// Renders the opened popup off-screen, dark and light; PNG dir = OPENTURZX_SCREENSHOT_DIR or temp.
[Collection("Views")]
public class ComboPopupLookTests
{
    [Fact]
    public void Combo_popup_matches_S41_dark() => Check(ThemeMode.Dark, "dark");

    [Fact]
    public void Combo_popup_matches_S41_light() => Check(ThemeMode.Light, "light");

    // T184: device-page S20.Combo popup uses the same S41 sec 1 look.
    [Fact]
    public void Device_page_combo_popup_matches_S41_dark() => Check(ThemeMode.Dark, "devpage-dark", true);

    [Fact]
    public void Device_page_combo_popup_matches_S41_light() => Check(ThemeMode.Light, "devpage-light", true);

    // T186: device-card theme picker (S18.ThemeComboT/S18.ThemeItem) per S41 1.06, 1.09, 1.08, 1.10, 1.17-1.20 with theme tokens.
    [Fact]
    public void Theme_picker_matches_S41_dark() => CheckThemePicker(ThemeMode.Dark, "dark");

    [Fact]
    public void Theme_picker_matches_S41_light() => CheckThemePicker(ThemeMode.Light, "light");

    public sealed record ThemeRow(string Name, bool IsPortrait = false, object? Thumbnail = null);

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new DirectoryNotFoundException("lang");
    }

    private static void CheckThemePicker(ThemeMode mode, string modeName)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Path.GetTempPath(), "t186");
        Directory.CreateDirectory(dir);
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var none = new OpenTurzx.App.Tests.FakeDeviceSource(Array.Empty<OpenTurzx.App.ViewModels.DeviceInfo>());
            var dialogs = new OpenTurzx.App.Tests.FakeDialogService();
            var mw = new MainWindow(new OpenTurzx.App.ViewModels.DeviceListViewModel(none, dialogs),
                new OpenTurzx.App.ViewModels.ThemeLibraryViewModel(none, new OpenTurzx.App.Tests.FakeThemeLibrary(), dialogs),
                new OpenTurzx.App.ViewModels.SettingsViewModel(new OpenTurzx.App.Tests.FakeAppSettingsStore(), new OpenTurzx.App.Tests.FakeFpsStatusSource(OpenTurzx.App.ViewModels.FpsState.Off), dialogs),
                new OpenTurzx.App.ViewModels.WeatherViewModel(new OpenTurzx.App.Tests.FakeWeatherStateSource(OpenTurzx.App.ViewModels.WeatherState.NoKey), new OpenTurzx.App.Tests.FakeAppSettingsStore(), dialogs),
                new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = LangDir(), Setting = "en" }));
            var res = ((DataTemplate)mw.Resources[new DataTemplateKey(typeof(OpenTurzx.App.ViewModels.DeviceDetailViewModel))]).Resources;
            var combo = new ComboBox { Width = 329, Height = 31, Margin = new Thickness(20, 160, 20, 20), VerticalAlignment = VerticalAlignment.Top,
                Template = (ControlTemplate)res["S18.ThemeComboT"], ItemContainerStyle = (Style)res["S18.ThemeItem"] };
            combo.Items.Add(new ThemeRow("Theme one"));
            combo.Items.Add(new ThemeRow("Theme two"));
            combo.SelectedIndex = 0;
            var w = new Window { Width = 400, Height = 420, Content = combo, ShowActivated = false,
                Left = StudioTestHost.OffscreenCoord, Top = StudioTestHost.OffscreenCoord };
            ThemeManager.Apply(mode, w.Resources);
            foreach (var k in mw.Resources.Keys.OfType<string>().Where(k => k.StartsWith("S18.")).ToList())
                if (!w.Resources.Contains(k)) w.Resources[k] = mw.Resources[k];
            foreach (var k in res.Keys.OfType<string>().Where(k => k.StartsWith("S18.")).ToList())
                if (!w.Resources.Contains(k)) w.Resources[k] = res[k];
            w.Show();
            try
            {
                w.UpdateLayout();
                combo.IsDropDownOpen = true;
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var pop = (Popup)combo.Template.FindName("PART_Popup", combo);
                var pb = (Border)pop.Child;
                pb.UpdateLayout();
                Assert.Equal(276.0, pb.Width);
                Assert.Equal(new Thickness(2), pb.BorderThickness);
                Assert.Equal(new CornerRadius(1, 1, 3, 3), pb.CornerRadius);
                Assert.Same(w.Resources["Brush.Popup.Bg"], pb.Background);
                Assert.Same(w.Resources["Brush.Popup.Border"], pb.BorderBrush);
                var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(1);
                item.ApplyTemplate();
                var bd = (Border)item.Template.FindName("Bd", item);
                Assert.Equal(new CornerRadius(2), bd.CornerRadius);
                var hv = (Border)item.Template.FindName("Hv", item);
                Assert.Equal(0.0, hv.Opacity);
                Assert.Same(w.Resources["Brush.Popup.Hover"], hv.Background);
                var sel = (Border)item.Template.FindName("Sel", item);
                Assert.Same(w.Resources["Brush.Popup.Selected"], sel.Background);
                var nm = (ContentPresenter)item.Template.FindName("Nm", item);
                Assert.Equal(15.0, System.Windows.Documents.TextElement.GetFontSize(nm));
                Assert.Same(w.Resources["Brush.Popup.ItemFg"], System.Windows.Documents.TextElement.GetForeground(nm));
                var rot = (Style)res["S18.RotItem"];
                Assert.Contains(rot.Setters.OfType<Setter>(), x => x.Property == Control.ForegroundProperty && x.Value is DynamicResourceExtension d && (string)d.ResourceKey == "Brush.Popup.ItemFg");
                Assert.Contains(rot.Setters.OfType<Setter>(), x => x.Property == Control.BackgroundProperty && x.Value is DynamicResourceExtension d && (string)d.ResourceKey == "Brush.Popup.Bg");
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(pb.ActualWidth), (int)Math.Ceiling(pb.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(pb);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(dir, $"theme-picker-{modeName}.png"));
                enc.Save(fs);
            }
            finally { w.Close(); }
            return true;
        });
    }

    private static void Check(ThemeMode mode, string modeName, bool devicePage = false)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Path.GetTempPath(), "t183");
        Directory.CreateDirectory(dir);
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var combo = new ComboBox { Width = 200, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Top };
            combo.Items.Add("Theme one");
            combo.Items.Add("Theme two");
            combo.Items.Add("Theme three");
            combo.SelectedIndex = 1;
            if (devicePage) combo.Style = (Style)new OpenTurzx.App.Views.DeviceSubPageView().Resources["S20.Combo"];
            var w = new Window { Width = 320, Height = 260, Content = combo, ShowActivated = false,
                Left = StudioTestHost.OffscreenCoord, Top = StudioTestHost.OffscreenCoord };
            ThemeManager.Apply(mode, w.Resources);
            w.Show();
            try
            {
                w.UpdateLayout();
                combo.IsDropDownOpen = true;
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                var border = (Border)combo.Template.FindName("DropDownBorder", combo);
                border.UpdateLayout();
                Assert.Equal(new Thickness(2), border.BorderThickness);
                Assert.Equal(new CornerRadius(1, 1, 3, 3), border.CornerRadius);
                Assert.Same(w.Resources["Brush.Popup.Bg"], border.Background);
                Assert.Same(w.Resources["Brush.Popup.Border"], border.BorderBrush);
                if (mode == ThemeMode.Dark)
                {
                    Assert.Equal(Color.FromRgb(0x2B, 0x2B, 0x2B), ((SolidColorBrush)border.Background).Color);
                    Assert.Equal(Color.FromRgb(0x5A, 0x5A, 0x5A), ((SolidColorBrush)border.BorderBrush).Color);
                }
                else
                {
                    Assert.Equal(Color.FromRgb(0xF3, 0xF5, 0xFA), ((SolidColorBrush)border.Background).Color);
                    Assert.Equal(Color.FromRgb(0xB0, 0xB0, 0xB0), ((SolidColorBrush)border.BorderBrush).Color);
                    Assert.Equal(Colors.White, ((SolidColorBrush)w.Resources["Brush.Popup.Hover"]).Color);
                    Assert.Equal(Colors.White, ((SolidColorBrush)w.Resources["Brush.Popup.Selected"]).Color);
                }
                // T185: item style per S41 1.17-1.19 (corner 2, fade overlays 0.1 s in / 0.4 s out); T187: device page uses S27.ComboItem, same assertions.
                var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(0);
                item.ApplyTemplate();
                var bd = (Border)item.Template.FindName("Bd", item);
                Assert.Equal(new CornerRadius(2), bd.CornerRadius);
                var hv = (Border)item.Template.FindName("Hv", item);
                Assert.Equal(new CornerRadius(2), hv.CornerRadius);
                Assert.Equal(0.0, hv.Opacity);
                Assert.Same(w.Resources["Brush.Popup.Hover"], hv.Background);
                var trig = item.Template.Triggers.OfType<Trigger>().Single(t => t.Property == ComboBoxItem.IsHighlightedProperty);
                if (trig.EnterActions.Count > 0)
                {
                    var inAnim = ((System.Windows.Media.Animation.BeginStoryboard)trig.EnterActions[0]).Storyboard.Children.OfType<System.Windows.Media.Animation.DoubleAnimation>().Single();
                    var outAnim = ((System.Windows.Media.Animation.BeginStoryboard)trig.ExitActions[0]).Storyboard.Children.OfType<System.Windows.Media.Animation.DoubleAnimation>().Single();
                    Assert.Equal(TimeSpan.FromSeconds(0.1), inAnim.Duration.TimeSpan);
                    Assert.Equal(TimeSpan.FromSeconds(0.4), outAnim.Duration.TimeSpan);
                }
                else
                {
                    Assert.Contains(trig.Setters.OfType<Setter>(), x => x.Property == OpenTurzx.App.Motion.UiMotion.FadeOpacityProperty);
                }
                var sel = (Border)item.Template.FindName("Sel", item);
                Assert.Equal(0.0, sel.Opacity);
                Assert.Same(w.Resources["Brush.Popup.Selected"], sel.Background);
                // T188: S41 1.20 item text colour token (dark #D6D6D6, light black), light hover/selected bold.
                var fg = (SolidColorBrush)w.Resources["Brush.Popup.ItemFg"];
                Assert.Equal(mode == ThemeMode.Dark ? Color.FromRgb(0xD6, 0xD6, 0xD6) : Colors.Black, fg.Color);
                Assert.Equal(fg.Color, ((SolidColorBrush)item.Foreground).Color);
                Assert.Equal(mode == ThemeMode.Dark ? FontWeights.Normal : FontWeights.Bold, (FontWeight)w.Resources["Popup.ItemHoverWeight"]);
                Assert.Contains(item.Template.Triggers.OfType<Trigger>().Single(t => t.Property == ComboBoxItem.IsHighlightedProperty).Setters.OfType<Setter>(), x => x.Property == System.Windows.Documents.TextElement.FontWeightProperty);
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(border.ActualWidth), (int)Math.Ceiling(border.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(border);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(dir, $"combo-popup-{modeName}.png"));
                enc.Save(fs);
            }
            finally { w.Close(); }
            return true;
        });
    }
}
