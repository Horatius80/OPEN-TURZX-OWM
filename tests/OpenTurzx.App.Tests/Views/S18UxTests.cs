// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.Editor.Dialogs;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S18 UX pass (2026-11-17): modal name dialog seam, focus restore, focus rings, 24 px hit areas, dark error contrast.
[Collection("Views")]
public class S18UxTests
{
    private const string DeviceId = "dev-1";

    private sealed record Rig(Window Win, ShellModel Shell);

    private static Rig Build(UiSession ui)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, null, Array.Empty<ScheduleRowDto>(), HideData: false));
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var library = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(new[] { "Alpha", "Beta" }), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, library, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        return ui.Invoke(() => new Rig(window, (ShellModel)window.DataContext!));
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        if (d is System.Windows.Controls.Primitives.Popup p && p.Child is DependencyObject pc)
        {
            yield return pc;
            foreach (var x in Walk(pc)) yield return x;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    private static FrameworkElement Need(Rig r, string id)
    {
        var el = Walk((DependencyObject)r.Win.Content).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    private static void Invoke(Rig r, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(r, id))?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(p is not null, $"{id} has no Invoke pattern");
        p!.Invoke();
        r.Win.UpdateLayout();
    }

    private static double Lum(Color c)
    {
        static double L(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return (0.2126 * L(c.R)) + (0.7152 * L(c.G)) + (0.0722 * L(c.B));
    }

    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Lum(a), Lum(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void NameDialog_New_GoesThroughInjectableShower_WithOwner_NeverRealModal()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            var main = (MainWindow)r.Win;
            Window? shown = null;
            main.NameDialogShower = w => shown = w;
            Invoke(r, "DevDetail.EditMenu.Trigger");
            Invoke(r, "DevDetail.EditMenu.New");
            Assert.IsType<NewThemeDialog>(shown);
            Assert.Same(main, shown!.Owner);
            return true;
        });
    }

    [Fact]
    public void NameDialog_DefaultShower_IsModal()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            Assert.True(((MainWindow)r.Win).NameDialogShowsModal, "production default must be ShowDialog");
            return true;
        });
    }

    [Fact]
    [Trait("Category", "Activation")]
    public void Focus_ReturnsToEditorIcon_WhenMenuCloses()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            var icon = Need(r, "DevDetail.EditMenu.Trigger");
            Invoke(r, "DevDetail.EditMenu.Trigger");
            Need(r, "DevDetail.Theme.Combo").Focus();
            r.Shell.Themes.EditMenuOpen = false; // same path as Esc / outside click / item pick
            r.Win.UpdateLayout();
            Assert.Same(icon, FocusManager.GetFocusedElement(r.Win));
            return true;
        });
    }

    [Fact]
    public void Focus_ReturnsToEditorIcon_WhenSharedListCloses()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            var icon = Need(r, "DevDetail.EditMenu.Trigger");
            Invoke(r, "DevDetail.EditMenu.Trigger");
            Invoke(r, "DevDetail.EditMenu.Open");
            var cb = (ComboBox)Need(r, "DevDetail.Theme.Combo");
            Assert.True(cb.IsDropDownOpen);
            cb.Focus();
            cb.IsDropDownOpen = false;
            r.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            r.Win.UpdateLayout();
            Assert.Same(icon, FocusManager.GetFocusedElement(r.Win));
            return true;
        });
    }

    [Fact]
    public void EditMenuItems_HaveOnePixelAccentFocusVisual()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            Invoke(r, "DevDetail.EditMenu.Trigger");
            foreach (var id in new[] { "DevDetail.EditMenu.New", "DevDetail.EditMenu.EditCurrent", "DevDetail.EditMenu.Open" })
            {
                var el = Need(r, id);
                var st = el.FocusVisualStyle;
                Assert.True(st is not null, id + " has no FocusVisualStyle");
                var tpl = (ControlTemplate)st!.Setters.OfType<Setter>().First(s => s.Property == Control.TemplateProperty).Value;
                var rect = (System.Windows.Shapes.Rectangle)tpl.LoadContent();
                Assert.Equal(1.0, rect.StrokeThickness);
            }

            return true;
        });
    }

    [Fact]
    public void RailIcons_HitArea_AtLeast24_GlyphCentred()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            foreach (var id in new[] { "Rail.Device.Rename", "DevDetail.EditMenu.Trigger" })
            {
                var b = Need(r, id);
                Assert.True(b.ActualWidth >= 24 && b.ActualHeight >= 24, $"{id} {b.ActualWidth}x{b.ActualHeight}");
                var cp = Walk(b).OfType<ContentPresenter>().First();
                var c = cp.TranslatePoint(new Point(cp.ActualWidth / 2, cp.ActualHeight / 2), b);
                Assert.InRange(c.X, (b.ActualWidth / 2) - 1, (b.ActualWidth / 2) + 1);
                Assert.InRange(c.Y, (b.ActualHeight / 2) - 1, (b.ActualHeight / 2) + 1);
            }

            return true;
        });
    }

    [Fact]
    public void NameDialog_ErrorText_Dark_ContrastAtLeast4_5()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var dlg = new NewThemeDialog(Array.Empty<string>());
            ThemeManager.Apply(ThemeMode.Dark, dlg.Resources);
            dlg.UpdateLayout();
            var err = (TextBlock)dlg.FindName("ErrText");
            var fg = ((SolidColorBrush)err.Foreground).Color;
            var bg = ((SolidColorBrush)dlg.Background).Color;
            Assert.True(Contrast(fg, bg) >= 4.5, $"contrast {Contrast(fg, bg):0.00} fg {fg} bg {bg}");
            return true;
        });
    }

    private static Color Over(Color top, Color under)
    {
        var a = top.A / 255.0;
        return Color.FromRgb((byte)(top.R * a + under.R * (1 - a)), (byte)(top.G * a + under.G * (1 - a)), (byte)(top.B * a + under.B * (1 - a)));
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    public void PreviewChevrons_ContrastAtLeast3_OnBrightestThumbnail(ThemeMode mode)
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            ThemeManager.Apply(mode, r.Win.Resources);
            r.Win.UpdateLayout();
            var stroke = ((SolidColorBrush)r.Win.FindResource("S18.Br.OnImage")).Color;
            var scrim = ((SolidColorBrush)r.Win.FindResource("S18.Br.ChevronScrim")).Color;
            var bg = Over(scrim, Colors.White); // worst case: white thumbnail under the chevron
            Assert.True(Contrast(stroke, bg) >= 3, $"{mode} chevron contrast {Contrast(stroke, bg):0.00}");
            return true;
        });
    }

    [Fact]
    public void CaptionStrip_Dark_UsesPageBackground()
    {
        using var ui = new UiSession();
        var r = Build(ui);
        ui.Invoke(() =>
        {
            ThemeManager.Apply(ThemeMode.Dark, r.Win.Resources);
            r.Win.UpdateLayout();
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)r.Win.ActualWidth, (int)r.Win.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(r.Win);
            var px = new byte[4];
            rtb.CopyPixels(new Int32Rect(700, 24, 1, 1), px, 4, 0);
            var want = ((SolidColorBrush)r.Win.FindResource("S18.Br.FFFFFFFF")).Color;
            Assert.Equal((want.R, want.G, want.B), (px[2], px[1], px[0]));
            return true;
        });
    }
}
