// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// OWM look step 3 picture: Device page, 1140x800, one connected device (ref u3 state).
// Shot b: editor-icon menu open (ref u4). Shot c: theme drop-list open (ref u6).
// Light renders are the ref-compare set (refs are light); Dark renders are separate (u3, u4 only).
// Popups are not in the root bitmap, so each open popup child is rendered on its own and composited at its window position.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmShellStep3ShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private static readonly string[] ThemeNames =
    {
        "1.2_ENGv309", "2.AMD", "3.aorus", "4.APEX", "5.AresGif1", "6.2_ENGv309", "7.AresVid1", "8.Assassin's Creed",
    };

    [Theory]
    [InlineData(ThemeMode.Light, "light")]
    [InlineData(ThemeMode.Dark, "dark")]
    public void Render_Owm_Step3_Device_u3_OneDevice_1140x800(ThemeMode mode, string tag)
    {
        var path = ShotPath($"step3-ours-u3-{tag}-v5.png");
        using var ui = new UiSession();
        var (win, _) = Build(ui, mode);
        ui.Invoke(() => { Capture(win, path, null); return true; });
        AssertPng(path);
    }

    [Theory]
    [InlineData(ThemeMode.Light, "light")]
    [InlineData(ThemeMode.Dark, "dark")]
    public void Render_Owm_Step3_Device_u4_EditMenuOpen_1140x800(ThemeMode mode, string tag)
    {
        var path = ShotPath($"step3-ours-u4-{tag}-v5.png");
        using var ui = new UiSession();
        var (win, _) = Build(ui, mode);
        ui.Invoke(() =>
        {
            InvokeButton(win, "DevDetail.EditMenu.Trigger");
            // The edit menu is in the rail visual tree (not a Popup), so the root bitmap already contains it.
            Assert.True(Need(win, "DevDetail.EditMenu").IsVisible, "edit menu did not open");
            Pump(win);
            // Full window root (1140x800); the RailView overlay Border is part of this tree.
            Capture(win, path, OpenPopups(win));
            return true;
        });
        AssertPng(path);
    }

    [Fact]
    public void Render_Owm_Step3_Device_u6_ThemeDropListOpen_1140x800()
    {
        var path = ShotPath("step3-ours-u6-light-v5.png");
        using var ui = new UiSession();
        var (win, _) = Build(ui, ThemeMode.Light);
        ui.Invoke(() =>
        {
            var combo = Need(win, "DevDetail.Theme.Combo") as ComboBox;
            Assert.True(combo is not null, "DevDetail.Theme.Combo is not a ComboBox");
            Assert.True(combo!.Items.Count > 0, "theme drop-list has no items");
            combo.ApplyTemplate();
            combo.IsDropDownOpen = true;
            Pump(win);
            // Popup content is only measured/arranged once the dispatcher reaches ApplicationIdle.
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Pump(win);
            // The template's own Popup (PART_Popup) owns the drop-list content; capture that child directly.
            var popup = combo.Template.FindName("PART_Popup", combo) as Popup;
            Assert.True(popup is not null, "ComboBox template has no PART_Popup");
            Assert.True(popup!.IsOpen, "theme drop-list popup did not open");
            Assert.True(popup.Child is FrameworkElement, "theme drop-list popup has no child element");
            var child = (FrameworkElement)popup.Child;
            child.UpdateLayout();
            Assert.True(child.ActualHeight > 0, "theme drop-list popup has zero height");
            // Popup's own screen origin reads (0,0) in the off-screen window (its HWND is not placed), so anchor the list
            // to the combo's bottom-left in root pixels, which is where a ComboBox drop-list opens.
            var rootEl = (FrameworkElement)win.Content;
            var anchor = combo.TransformToAncestor(rootEl).Transform(new Point(0, combo.ActualHeight));
            Capture(win, path, new List<FrameworkElement> { child }, anchor);
            return true;
        });
        AssertPng(path);
    }

    private static string ShotPath(string name)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        return Path.Combine(dir!, name);
    }

    private static (Window Win, DeviceListViewModel List) Build(UiSession ui, ThemeMode mode)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0) });
        var store = new FakeDeviceSettingsStore();
        // ref u3: name 88inch, brightness ~10, rotation 0, theme 1 (1.2_ENGv309) selected.
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, ThemeNames[0],
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(ThemeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() =>
        {
            list.Select(0);
            Assert.True(list.Detail is not null, "device detail did not load");
            list.Detail!.ThemeRunning = true; // ref u3: theme running, button shows Zastavit
            Pump(window);
            return true;
        });
        return (window, list);
    }

    // Lets layout and pending ApplicationIdle work (popup placement, item containers) finish before a shot.
    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    // Writes the window root, plus each open popup child composited at its window-root position.
    // placeAt (root pixels) overrides the popup's own position when its screen origin is not usable.
    private static void Capture(Window win, string path, IReadOnlyList<FrameworkElement>? popups, Point? placeAt = null)
    {
        win.UpdateLayout();
        var root = (FrameworkElement)win.Content;
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        var rootBmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rootBmp.Render(root);
        BitmapSource output = rootBmp;
        if (popups is { Count: > 0 })
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(rootBmp, new Rect(0, 0, w, h));
                foreach (var p in popups)
                {
                    int pw = (int)Math.Ceiling(p.ActualWidth), ph = (int)Math.Ceiling(p.ActualHeight);
                    var pb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                    pb.Render(p);
                    // ScreenRect already returns root-relative pixels.
                    var at = placeAt ?? ScreenRect(p, win).TopLeft;
                    dc.DrawImage(pb, new Rect(at.X, at.Y, pw, ph));
                }
            }
            var composed = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            composed.Render(dv);
            output = composed;
        }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(output));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void AssertPng(string path)
    {
        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal(1140, decoded.PixelWidth);
        Assert.Equal(800, decoded.PixelHeight);
    }

    private static List<FrameworkElement> OpenPopups(Window win) =>
        Walk((DependencyObject)win.Content)
            .OfType<Popup>()
            .Where(p => p.IsOpen && p.Child is FrameworkElement)
            .Select(p => (FrameworkElement)p.Child)
            .ToList();

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        if (d is Popup p && p.Child is DependencyObject pc)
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

    private static FrameworkElement Need(Window win, string id)
    {
        var el = Walk((DependencyObject)win.Content).OfType<FrameworkElement>()
            .FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    // Element rectangle in window-root pixels (works for popup children too).
    private static Rect ScreenRect(FrameworkElement e, Window w)
    {
        var o = e.PointToScreen(new Point(0, 0));
        var r = ((FrameworkElement)w.Content).PointToScreen(new Point(0, 0));
        return new Rect(o.X - r.X, o.Y - r.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void InvokeButton(Window win, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(win, id))?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(p is not null, $"{id} has no Invoke pattern");
        p!.Invoke();
        win.UpdateLayout();
    }
}
