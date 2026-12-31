// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S18 device page (OWM look step 3). Reference numbers are ref px of the 1140x800 window at 100 % DPI (1 ref px = 1 window px).
// Headless: UiSession.ShowOffscreen (off-screen, non-activating). Popups are read through their Popup.Child; their pixels are not in the root bitmap.
[Collection("Views")]
public class DevicePageS18Tests
{
    private const string DeviceId = "dev-1";
    private static readonly string[] ThemeNames =
    {
        "1.2_ENGv309", "2.AMD", "3.aorus", "4.APEX", "5.AresGif1", "6.2_ENGv309", "7.AresVid1", "8.Assassin's Creed",
    };
    private static readonly string[] ButtonIds =
    {
        "DevDetail.Btn.Background", "DevDetail.Btn.StopStart", "DevDetail.Btn.Device", "DevDetail.Btn.Refresh",
    };

    private sealed record Shot(int W, int H, byte[] Px, Window Win);

    private static FakeDeviceSettingsStore SeededStore(bool hideData = false, string? activeTheme = null)
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, activeTheme,
            Array.Empty<ScheduleRowDto>(), HideData: hideData));
        return store;
    }

    private static Shot Render(UiSession ui, FakeDeviceSettingsStore store, FakeLiveDeviceSink sink, ThemeMode mode = ThemeMode.Light, int deviceCount = 1, string lang = "cs", string[]? themeNames = null, DeviceConnectionState state = DeviceConnectionState.Connected)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(Enumerable.Range(0, deviceCount).Select(i => new DeviceInfo(i == 0 ? DeviceId : "dev-" + (i + 1), "TURZX 88inch", state, 0)).ToArray());
        var list = new DeviceListViewModel(devices, dialogs, store, sink, new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(themeNames ?? ThemeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        return ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return Snapshot(window);
        });
    }

    private static Shot Snapshot(Window win)
    {
        win.UpdateLayout();
        var root = (FrameworkElement)win.Content;
        var w = (int)Math.Ceiling(root.ActualWidth);
        var h = (int)Math.Ceiling(root.ActualHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var px = new byte[w * h * 4];
        rtb.CopyPixels(px, w * 4, 0);
        return new Shot(w, h, px, win);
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

    private static FrameworkElement Need(Shot s, string id)
    {
        var el = Walk((FrameworkElement)s.Win.Content).OfType<FrameworkElement>()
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

    private static void Near(double actual, double expected, double tol, string what) =>
        Assert.True(Math.Abs(actual - expected) <= tol, $"{what}: actual {actual:0.##}, expected {expected}+-{tol}");

    private static void AssertBounds(Rect r, double x, double y, double w, double h, double tol, string what)
    {
        Near(r.Left, x, tol, what + " x");
        Near(r.Top, y, tol, what + " y");
        Near(r.Width, w, tol, what + " w");
        Near(r.Height, h, tol, what + " h");
    }

    private static (int R, int G, int B) Px(Shot s, int x, int y)
    {
        var o = ((y * s.W) + x) * 4;
        return (s.Px[o + 2], s.Px[o + 1], s.Px[o]);
    }

    private static void Colour(Shot s, int x, int y, string hex, string what)
    {
        var v = Convert.ToInt32(hex.TrimStart('#'), 16);
        var (r, g, b) = (((v >> 16) & 255), ((v >> 8) & 255), (v & 255));
        var (pr, pg, pb) = Px(s, x, y);
        Assert.True(Math.Abs(pr - r) <= 3 && Math.Abs(pg - g) <= 3 && Math.Abs(pb - b) <= 3,
            $"{what} at ({x},{y}): got #{pr:X2}{pg:X2}{pb:X2}, want {hex}");
    }

    // Bounding box of pixels matching pred inside r; null when none.
    private static Rect? InkBox(Shot s, Rect r, Func<int, int, int, bool> pred)
    {
        int x0 = Math.Max(0, (int)Math.Floor(r.Left)), x1 = Math.Min(s.W - 1, (int)Math.Ceiling(r.Right) - 1);
        int y0 = Math.Max(0, (int)Math.Floor(r.Top)), y1 = Math.Min(s.H - 1, (int)Math.Ceiling(r.Bottom) - 1);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var (pr, pg, pb) = Px(s, x, y);
                if (!pred(pr, pg, pb)) continue;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        }

        return maxX < 0 ? null : new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private static bool NonWhite(int r, int g, int b) => r < 250 || g < 250 || b < 250;

    private static bool Dark(int r, int g, int b) => r < 60 && g < 60 && b < 60;

    private static void BoxNear(Rect? box, double x, double y, double w, double h, double tol, string what)
    {
        Assert.True(box.HasValue, $"{what}: no ink found");
        AssertBounds(box!.Value, x, y, w, h, tol, what);
    }

    private static IToggleProvider TogglePattern(Shot s, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(s, id))?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
        Assert.True(p is not null, $"{id} has no Toggle pattern");
        return p!;
    }

    private static void InvokeButton(Shot s, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(s, id))?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(p is not null, $"{id} has no Invoke pattern");
        p!.Invoke();
        s.Win.UpdateLayout();
    }

    private static void Expand(Shot s, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(s, id))?.GetPattern(PatternInterface.ExpandCollapse) as IExpandCollapseProvider;
        Assert.True(p is not null, $"{id} has no ExpandCollapse pattern");
        p!.Expand();
        s.Win.UpdateLayout();
    }

    // ---- 1. Preview box ----

    [Fact]
    public void DarkMode_DevicePage_IsNotWhite_AndKeysMatchLight()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), ThemeMode.Dark);
        var (r, g, b) = Px(s, 600, 700);
        Assert.True(r < 80 && g < 80 && b < 80, $"dark page bg at (600,700) is #{r:X2}{g:X2}{b:X2}");
        static string[] Keys(string f) => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), @"x:Key=""(S18\.[\w.]+)""").Select(m => m.Groups[1].Value).OrderBy(x => x).ToArray();
        var themes = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "OpenTurzx.App", "Themes");
        var light = Keys(Path.Combine(themes, "Light.xaml"));
        Assert.NotEmpty(light);
        Assert.Equal(light, Keys(Path.Combine(themes, "Dark.xaml")));
    }

    [Fact]
    public void Preview_Bounds_722x181_CentredOnAreaCentre()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var r = ScreenRect(Need(s, "DevDetail.Preview"), s.Win);
            Near(r.Width, 722, 2, "preview width");
            Near(r.Height, 181, 2, "preview height");
            Near((r.Left + r.Right) / 2, 692.5, 1, "preview centre x");
            return true;
        });
    }

    [Fact]
    public void Preview_GapToFormTop_Is164()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var preview = ScreenRect(Need(s, "DevDetail.Preview"), s.Win);
            var form = ScreenRect(Need(s, "DevDetail.Theme.Combo"), s.Win);
            Near(form.Top - preview.Bottom, 164, 2, "preview bottom to form top gap");
            return true;
        });
    }

    [Fact]
    public void Preview_InkBox_NonWhite_Matches_x332_y203_722x181()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var box = InkBox(s, new Rect(246, 190, 894, 200), NonWhite);
            BoxNear(box, 332, 203, 722, 181, 2, "preview ink");
            return true;
        });
    }

    // ---- 2. Form rows ----

    [Theory]
    [InlineData("DevDetail.Theme.Combo", 522, 547, 329, 31)]
    [InlineData("DevDetail.Display.Rotation", 522, 607, 329, 31)]
    [InlineData("DevDetail.Brightness", 523, 667, 325, 41)]
    public void FormControl_Bounds_MatchReference(string id, double x, double y, double w, double h)
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            AssertBounds(ScreenRect(Need(s, id), s.Win), x, y, w, h, 1, id);
            return true;
        });
    }

    [Fact]
    public void BrightnessSlider_Track_DarkLeftLightRight()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var sl = ScreenRect(Need(s, "DevDetail.Brightness"), s.Win);
            var mid = (int)(sl.Top + (sl.Height / 2));
            Assert.True(Px(s, (int)sl.Left + 1, mid).R < 20, "slider left pixel should be near black");
            Assert.True(Px(s, (int)sl.Right - 2, mid).R > 240, "slider right pixel should be near white");
            return true;
        });
    }

    [Fact]
    public void ThemeCombo_ArrowInk_Is_x829_y556_14x9()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var c = ScreenRect(Need(s, "DevDetail.Theme.Combo"), s.Win);
            var box = InkBox(s, new Rect(800, c.Top, c.Right - 800, c.Height), Dark);
            BoxNear(box, 829, 556, 14, 9, 1, "combo arrow");
            return true;
        });
    }

    // ---- 3. Buttons ----

    [Theory]
    [InlineData("DevDetail.Btn.Background", 876, 547, 127, 51)]
    [InlineData("DevDetail.Btn.StopStart", 876, 606, 127, 111)]
    [InlineData("DevDetail.Btn.Device", 665, 726, 94, 38)]
    [InlineData("DevDetail.Btn.Refresh", 771, 726, 94, 38)]
    public void Button_Bounds_MatchReference(string id, double x, double y, double w, double h)
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            AssertBounds(ScreenRect(Need(s, id), s.Win), x, y, w, h, 1, id);
            return true;
        });
    }

    [Fact]
    public void Buttons_Fill_IsDisabledOrEnabledColour_PerIsEnabled()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            foreach (var id in ButtonIds)
            {
                var el = Need(s, id);
                var r = ScreenRect(el, s.Win);
                Colour(s, (int)r.Left + 6, (int)r.Top + 6, el.IsEnabled ? "#174580" : "#D1DCE9", id);
            }

            return true;
        });
    }

    public static IEnumerable<object[]> ShippedLangLabels()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var files = Directory.GetFiles(Path.Combine(d!.FullName, "lang"), "*.json").OrderBy(f => f, StringComparer.Ordinal);
        foreach (var f in files)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            var text = doc.RootElement.GetProperty("dev.s18.ui.label").GetString()!;
            yield return new object[] { Path.GetFileNameWithoutExtension(f), text };
        }
    }

    [Theory]
    [MemberData(nameof(ShippedLangLabels))]
    public void UiSwitchLabel_RightEdge_IsLeftOfSwitch(string lang, string text)
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), lang: lang);
        ui.Invoke(() =>
        {
            var lbl = Walk((FrameworkElement)s.Win.Content).OfType<TextBlock>().First(t => t.Text == text);
            var sw = ScreenRect(Need(s, "DevDetail.UiSwitch"), s.Win);
            var lr = ScreenRect(lbl, s.Win);
            var culture = System.Globalization.CultureInfo.GetCultureInfo(lang);
            var measured = new FormattedText(text, culture, FlowDirection.LeftToRight, new Typeface(lbl.FontFamily, lbl.FontStyle, lbl.FontWeight, lbl.FontStretch), lbl.FontSize, Brushes.Black, 1.0).WidthIncludingTrailingWhitespace;
            // Right-aligned text: ink spans [box right - measured width, box right].
            var inkLeft = lr.Right - measured;
            var inkRight = lr.Right;
            Assert.True(lr.Right < sw.Left, $"{lang} '{text}': label box right {lr.Right:0.#} must be < switch left {sw.Left:0.#}");
            Assert.True(inkRight < sw.Left, $"{lang} '{text}': label text right {inkRight:0.#} must be < switch left {sw.Left:0.#}");
            Assert.True(measured <= lbl.ActualWidth, $"{lang} '{text}': measured text width {measured:0.#} must be <= label width {lbl.ActualWidth:0.#} (no overflow)");
            Assert.True(inkLeft >= lr.Left, $"{lang} '{text}': label text left {inkLeft:0.#} must be >= label box left {lr.Left:0.#} (no left clip); text width {measured:0.#}, box width {lbl.ActualWidth:0.#}");
            return true;
        });
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "#2A5FA8")]
    [InlineData(ThemeMode.Light, "#174580")]
    public void EmptyHintImportButton_UsesThemedButtonFill(ThemeMode mode, string hex)
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), mode, themeNames: Array.Empty<string>());
        ui.Invoke(() =>
        {
            var b = Need(s, "DevDetail.Theme.EmptyHint.Import");
            Assert.True(b.IsEnabled, "import button enabled");
            var r = ScreenRect(b, s.Win);
            Colour(Snapshot(s.Win), (int)r.Left + 3, (int)r.Top + 3, hex, "Import button fill " + mode);
            return true;
        });
    }

    [Theory]
    [InlineData(ThemeMode.Light, "#D1DCE9")]
    [InlineData(ThemeMode.Dark, "#2F4A68")]
    public void NoDeviceAttached_DeviceAndRefresh_AreDisabled_WithOffFill(ThemeMode mode, string hex)
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), mode, state: DeviceConnectionState.Disconnected);
        ui.Invoke(() =>
        {
            foreach (var id in new[] { "DevDetail.Btn.Device", "DevDetail.Btn.Refresh" })
            {
                var el = Need(s, id);
                Assert.False(el.IsEnabled, id + " must be disabled without a device");
                var r = ScreenRect(el, s.Win);
                Colour(Snapshot(s.Win), (int)r.Left + 6, (int)r.Top + 6, hex, id + " off fill " + mode);
            }

            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData(ThemeMode.Light, "light")]
    [InlineData(ThemeMode.Dark, "dark")]
    public void Shot_DeviceMain_Cs(ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir), "on-demand only: set OPENTURZX_SCREENSHOT_DIR");
        Directory.CreateDirectory(dir!);
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), mode);
        ui.Invoke(() =>
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(s.W, s.H, 96, 96, PixelFormats.Pbgra32, null, s.Px, s.W * 4)));
            using var fs = File.Create(Path.Combine(dir!, name + "-device-main-cs.png"));
            enc.Save(fs);
            return true;
        });
    }

    // User decision 2026-12-25 (user-decisions.md "CEO split"): background stays LIVE while the panel runs.
    [Fact]
    public void StopStart_BackgroundButton_StaysEnabled_WithEnabledFill()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        var before = ui.Invoke(() => Need(s, "DevDetail.Btn.Background").IsEnabled);
        Assert.True(before, "precondition: background enabled while stopped");
        // ButtonAutomationPeer.Invoke defers the click via Dispatcher.BeginInvoke,
        // so the command runs after this call; assert in a separate Invoke.
        ui.Invoke(() =>
        {
            InvokeButton(s, "DevDetail.Btn.StopStart");
            return true;
        });
        ui.Invoke(() =>
        {
            // Pump queued Normal-priority click work before reading state.
            s.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var bg = Need(s, "DevDetail.Btn.Background");
            Assert.True(bg.IsEnabled, "background must stay enabled while running");
            var r = ScreenRect(bg, s.Win);
            var snap = Snapshot(s.Win);
            Colour(snap, (int)r.Left + 6, (int)r.Top + 6, "#174580", "Background fill after StopStart");
            return true;
        });
    }

    // ---- S18 bugs: running state, rotation text, active theme ----

    private static string[] Texts(DependencyObject root) =>
        Walk(root).OfType<TextBlock>().Select(x => x.Text).ToArray();

    // User decision 2026-12-25 (user-decisions.md "CEO split"): theme choice, rotation, background, device page and refresh stay LIVE while running.
    [Fact]
    public void Running_ShowsStopLabel_AndKeepsFiveControlsEnabled()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var btn = Need(s, "DevDetail.Btn.StopStart");
            Assert.Contains("Spustit", Texts(btn));
            return true;
        });
        ui.Invoke(() => { InvokeButton(s, "DevDetail.Btn.StopStart"); return true; });
        ui.Invoke(() =>
        {
            s.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            s.Win.UpdateLayout();
            var btn = Need(s, "DevDetail.Btn.StopStart");
            Assert.Contains("Zastavit", Texts(btn));
            foreach (var id in new[] { "DevDetail.Theme.Combo", "DevDetail.Display.Rotation", "DevDetail.Btn.Background", "DevDetail.Btn.Device", "DevDetail.Btn.Refresh" })
                Assert.True(Need(s, id).IsEnabled, id);
            return true;
        });
    }

    [Fact]
    public void Rotation0_ShowsZeroDegrees()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var cb = (ComboBox)Need(s, "DevDetail.Display.Rotation");
            Assert.Contains("0°", Texts(cb));
            return true;
        });
    }

    [Fact]
    public void Rotation_DisplayIgnoresComboText()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var cb = (ComboBox)Need(s, "DevDetail.Display.Rotation");
            cb.SetCurrentValue(ComboBox.TextProperty, "0");
            s.Win.UpdateLayout();
            Assert.Contains("0°", Texts(cb));
            return true;
        });
    }

    // A-022c: the drop-down offers 90/270 only on square screens (the seeded 88inch is not square).
    [Fact]
    public void RotationCombo_NonSquare_Offers0And180Only()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var cb = (ComboBox)Need(s, "DevDetail.Display.Rotation");
            Assert.Equal(new[] { 0, 180 }, cb.Items.Cast<int>().ToArray());
            return true;
        });
    }

    [Fact]
    public void ThemeCombo_SelectsDeviceActiveTheme()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(activeTheme: ThemeNames[0]), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var cb = (ComboBox)Need(s, "DevDetail.Theme.Combo");
            Assert.Equal(0, cb.SelectedIndex);
            Assert.Contains(ThemeNames[0], Texts(cb));
            return true;
        });
    }

    // ---- 4. Editor-icon menu ----

    [Fact]
    public void EditMenu_OpensUnderTrigger_Is179x107()
    {
        // Trigger id DevDetail.EditMenu.Trigger confirmed by CEO.
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            InvokeButton(s, "DevDetail.EditMenu.Trigger");
            var tr = ScreenRect(Need(s, "DevDetail.EditMenu.Trigger"), s.Win);
            var mr = ScreenRect(Need(s, "DevDetail.EditMenu"), s.Win);
            Near(mr.Left, tr.Left + 5, 1, "menu left = editor icon ink left");
            Near(mr.Top, tr.Bottom + 3, 2, "menu top = trigger bottom + 3");
            Near(mr.Width, 179, 2, "w");
            Near(mr.Height, 107, 2, "h");
            return true;
        });
    }

    [Fact]
    public void EditMenu_FollowsClickedTrigger_Row2()
    {
        using var ui = new UiSession();
        var store = SeededStore();
        store.Seed("dev-2", store.Load(DeviceId)); // selecting row 2 loads its settings
        var s = Render(ui, store, new FakeLiveDeviceSink(), ThemeMode.Light, 2);
        ui.Invoke(() =>
        {
            var triggers = Walk((FrameworkElement)s.Win.Content).OfType<FrameworkElement>()
                .Where(e => AutomationProperties.GetAutomationId(e) == "DevDetail.EditMenu.Trigger").ToList();
            Assert.Equal(2, triggers.Count);
            // The editor icon is active only on the selected rail row: select row 2 as a click does.
            var railList = (ListBox)Need(s, "Rail.DeviceList");
            railList.SelectedIndex = 1;
            s.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            s.Win.UpdateLayout();
            Assert.Equal(1, railList.SelectedIndex);
            Assert.True(triggers[1].IsEnabled);
            var t2 = ScreenRect(triggers[1], s.Win);
            var t1 = ScreenRect(triggers[0], s.Win);
            ((System.Windows.Controls.Primitives.ButtonBase)triggers[1]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            s.Win.UpdateLayout();
            var m = ScreenRect(Need(s, "DevDetail.EditMenu"), s.Win);
            Near(m.Left, t2.Left + 5, 1, "menu left = own icon ink left");
            Near(m.Top, t2.Bottom + 3, 2, "menu top = own trigger bottom + 3");
            Assert.True(t2.Top > t1.Top + 5, "rows differ");
            return true;
        });
    }

    [Fact]
    public void EditMenu_Items_InOrder_WithPitchNear31_5()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            InvokeButton(s, "DevDetail.EditMenu.Trigger");
            string[] ids = { "DevDetail.EditMenu.New", "DevDetail.EditMenu.EditCurrent", "DevDetail.EditMenu.Open" };
            string[] texts = { "Nový motiv", "Upravit aktuální motiv", "Otevřít motiv…" };
            var tops = new double[ids.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                var item = Need(s, ids[i]);
                var text = Walk(item).OfType<TextBlock>().Select(t => t.Text).FirstOrDefault();
                Assert.Equal(texts[i], text);
                tops[i] = ScreenRect(item, s.Win).Top;
            }

            for (var i = 1; i < ids.Length; i++) Near(tops[i] - tops[i - 1], 31.5, 2, $"menu item pitch {i}");
            return true;
        });
    }

    // ---- 5. Theme drop-list ----

    [Fact]
    public void ThemeList_Names_FollowNumberedFormat()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            Expand(s, "DevDetail.Theme.Combo");
            var list = Need(s, "DevDetail.Theme.List");
            var names = Walk(list).OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.True(names.Length >= 8, $"expected >= 8 theme names, got {names.Length}");
            Assert.Equal(ThemeNames, names.Take(8).ToArray());
            return true;
        });
    }

    [Fact]
    public void ThemeList_Items_BindPerThemeThumbnail_NotPlaceholder()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var items = ((ShellModel)s.Win.DataContext).ThemeItems;
            var px = new byte[4 * 4 * 4];
            Array.Fill(px, (byte)200);
            var distinct = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, px, 16);
            distinct.Freeze();
            items[1].Thumbnail = distinct;
            Expand(s, "DevDetail.Theme.Combo");
            s.Win.UpdateLayout();
            var imgs = Walk(Need(s, "DevDetail.Theme.List")).OfType<Image>().Select(i => i.Source).ToArray();
            Assert.True(imgs.Length >= 2, "expected theme thumbnails");
            Assert.Same(distinct, imgs[1]);
            Assert.NotSame(imgs[0], imgs[1]);
            return true;
        });
    }

    [Fact]
    public void EditMenu_RendersOverPage_BeyondRailEdge()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            InvokeButton(s, "DevDetail.EditMenu.Trigger");
            var shot = Snapshot(s.Win);
            // menu face is #F3F5FA; the page behind x300..350 at y 425..500 is not that colour without the menu
            var rtb = shot.Px; var hit = 0;
            for (var y = 430; y < 500; y += 5)
                for (var x = 300; x < 350; x += 5)
                {
                    var i = (y * shot.W + x) * 4;
                    if (Math.Abs(rtb[i] - 0xFA) < 4 && Math.Abs(rtb[i + 1] - 0xF5) < 4 && Math.Abs(rtb[i + 2] - 0xF3) < 4) hit++;
                }
            Assert.True(hit > 20, "menu face ink at x300..350 = " + hit);
            return true;
        });
    }

    [Fact]
    public void Preview_ShowsActiveThemeThumbnail()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(activeTheme: ThemeNames[0]), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var m = (ShellModel)s.Win.DataContext;
            var px = new byte[4 * 4 * 4];
            Array.Fill(px, (byte)200);
            var bmp = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, px, 16);
            bmp.Freeze();
            var active = m.ActiveThemeItem!;
            active.Thumbnail = bmp;
            s.Win.UpdateLayout();
            var img = Walk(Need(s, "DevDetail.Preview")).OfType<Image>().First();
            Assert.Same(bmp, img.Source);
            return true;
        });
    }

    [Fact]
    public void EditMenu_ClosesOnEscape()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            InvokeButton(s, "DevDetail.EditMenu.Trigger");
            var themes = ((ShellModel)s.Win.DataContext).Themes;
            Assert.True(themes.EditMenuOpen);
            var e = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(s.Win), 0, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            s.Win.RaiseEvent(e);
            Assert.False(themes.EditMenuOpen);
            return true;
        });
    }

    // ---- 7. UI toggle (HideData) ----

    [Fact]
    public void UiSwitch_DefaultOn_WhenHideDataFalse_FilledRightHalf()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(hideData: false), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            Assert.Equal(ToggleState.On, TogglePattern(s, "DevDetail.UiSwitch").ToggleState);
            var r = ScreenRect(Need(s, "DevDetail.UiSwitch"), s.Win);
            Colour(Snapshot(s.Win), (int)r.Right - 5, (int)(r.Top + r.Height / 2), "#184A87", "UI switch ON fill");
            return true;
        });
    }

    [Fact]
    public void UiSwitch_ToggleOff_PersistsHideData_AndAppliesToSink()
    {
        using var ui = new UiSession();
        var store = SeededStore(hideData: false);
        var sink = new FakeLiveDeviceSink();
        var s = Render(ui, store, sink);
        ui.Invoke(() =>
        {
            TogglePattern(s, "DevDetail.UiSwitch").Toggle();
            s.Win.UpdateLayout();
            return true;
        });
        Assert.NotEmpty(store.Saves);
        Assert.True(store.Saves[^1].Settings.HideData, "toggle OFF must persist HideData=true");
        Assert.Contains((DeviceId, true), sink.HideDataApplies);
    }

    // ---- S18 P2: rail icons, caption buttons, rectangular UI switch ----

    [Theory]
    [InlineData("Rail.Device.Rename", "")]
    [InlineData("DevDetail.EditMenu.Trigger", "")]
    public void RailDeviceRow_Icons_UseFluentGlyphs(string id, string glyph)
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var b = (Button)Need(s, id);
            Assert.Equal(glyph, (string)b.Content);
            Assert.Equal("Segoe Fluent Icons, Segoe MDL2 Assets", b.FontFamily.Source);
            Assert.Equal(26, b.ActualWidth);
            Assert.Equal(26, b.ActualHeight);
            return true;
        });
    }

    [Fact]
    public void CaptionButtons_InkSize_MatchesReference_AndMinBarSitsOnXBottom()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var m = InkBox(s, ScreenRect(Need(s, "Win.Minimize"), s.Win), (r, g, b) => r < 215 && g < 215 && b < 215);
            var x = InkBox(s, ScreenRect(Need(s, "Win.Close"), s.Win), (r, g, b) => r < 215 && g < 215 && b < 215);
            Assert.True(m.HasValue && x.HasValue, $"caption ink missing m={m} x={x} rm={ScreenRect(Need(s, "Win.Minimize"), s.Win)} rx={ScreenRect(Need(s, "Win.Close"), s.Win)} img={s.W}x{s.H}");
            Near(m!.Value.Width, 14, 1, "min ink w");
            Near(m.Value.Height, 2, 1, "min ink h");
            Near(x!.Value.Width, 17, 1, "close ink w");
            Near(x.Value.Height, 16, 1, "close ink h");
            Near(m.Value.Bottom, x.Value.Bottom, 1, "min bar bottom vs X bottom");
            return true;
        });
    }

    // Template visual of the UiSwitch (40x15 Border inside the 25 px tall hit-area control).
    private static Rect SwitchVisualRect(FrameworkElement sw, Window w)
    {
        var q = new Queue<DependencyObject>();
        q.Enqueue(sw);
        while (q.Count > 0)
        {
            var d = q.Dequeue();
            if (d is Border b && Math.Abs(b.ActualWidth - 40) <= 1 && Math.Abs(b.ActualHeight - 15) <= 1)
            {
                return ScreenRect(b, w);
            }

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                q.Enqueue(VisualTreeHelper.GetChild(d, i));
            }
        }

        Assert.Fail("UiSwitch template visual Border 40x15 not found");
        return default;
    }

    [Fact]
    public void UiSwitch_VisualBounds_Unchanged_And_HitAreaIs25Tall()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var sw = Need(s, "DevDetail.UiSwitch");
            AssertBounds(SwitchVisualRect(sw, s.Win), 432, 737, 40, 15, 1, "UiSwitch visual");
            AssertBounds(ScreenRect(sw, s.Win), 432, 732, 40, 25, 1, "UiSwitch hit area");
            return true;
        });
    }

    [Fact]
    public void UiSwitch_IsRectangular_OutlineCorners()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(hideData: false), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var r = SwitchVisualRect(Need(s, "DevDetail.UiSwitch"), s.Win);
            int l = (int)Math.Round(r.Left), t = (int)Math.Round(r.Top), rt = (int)Math.Round(r.Right) - 1, bt = (int)Math.Round(r.Bottom) - 1;
            Colour(s, l, t, "#333333", "TL corner");
            Colour(s, rt, t, "#333333", "TR corner");
            Colour(s, l, bt, "#333333", "BL corner");
            Colour(s, rt, bt, "#333333", "BR corner");
            Colour(s, l + 5, t + 7, "#FFFFFF", "ON: left half white");
            Colour(s, rt - 5, t + 7, "#184A87", "ON: right half blue");
            return true;
        });
    }

    [Fact]
    public void UiSwitch_Off_LeftHalfBlue_RightHalfWhite()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(hideData: true), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var r = SwitchVisualRect(Need(s, "DevDetail.UiSwitch"), s.Win);
            int l = (int)Math.Round(r.Left), t = (int)Math.Round(r.Top), rt = (int)Math.Round(r.Right) - 1;
            Colour(s, l + 5, t + 7, "#184A87", "OFF: left half blue");
            Colour(s, rt - 5, t + 7, "#FFFFFF", "OFF: right half white");
            return true;
        });
    }

    [Fact]
    public void OldHideDataCheckbox_Removed()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            Assert.DoesNotContain(Walk((FrameworkElement)s.Win.Content).OfType<FrameworkElement>(),
                e => AutomationProperties.GetAutomationId(e) == "DevDetail.Display.HideData");
            return true;
        });
    }

    [Fact]
    public void NoDarkLine_UnderTitleBar_OrAtWindowBottom()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            var snap = Snapshot(s.Win);
            for (int y = 46; y <= 50; y++)
                for (int x = 300; x <= 1100; x += 50)
                {
                    var (r, g, b) = Px(snap, x, y);
                    Assert.False(r == 0x1E && g == 0x1E && b == 0x1E, $"dark pixel at ({x},{y})");
                }
            for (int y = 794; y <= 799 && y < snap.H; y++)
                for (int x = 300; x <= 1100; x += 50)
                {
                    var (r, g, b) = Px(snap, x, y);
                    Assert.False(r == 0x1E && g == 0x1E && b == 0x1E, $"dark pixel at ({x},{y})");
                }
            return true;
        });
    }

    // ---- Preview chevrons ----

    private static int ComboIndex(Shot s) => ((OpenTurzx.App.ShellModel)s.Win.DataContext).Themes.ActiveIndex;

    private static void Click(Shot s, string id) =>
        ((System.Windows.Controls.Primitives.ButtonBase)Need(s, id)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    [Fact]
    public void PreviewChevrons_NextAndPrev_SwitchThemeWithWrap()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(activeTheme: ThemeNames[0]), new FakeLiveDeviceSink());
        ui.Invoke(() =>
        {
            Assert.True(ThemeNames.Length > 1);
            Click(s, "DevDetail.Preview.Next");
            Assert.Equal(1, ComboIndex(s));
            Click(s, "DevDetail.Preview.Prev");
            Assert.Equal(0, ComboIndex(s));
            Click(s, "DevDetail.Preview.Prev");
            Assert.Equal(ThemeNames.Length - 1, ComboIndex(s));
            return true;
        });
    }

    // User decision 2026-12-25 (user-decisions.md "CEO split"): theme combo and arrows stay LIVE while running.
    [Fact]
    public void PreviewChevrons_AndThemeCombo_StayEnabled_AfterStart()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink());
        ui.Invoke(() => Assert.True(Need(s, "DevDetail.Theme.Combo").IsEnabled, "precondition: theme combo enabled while stopped"));
        ui.Invoke(() => { InvokeButton(s, "DevDetail.Btn.StopStart"); return true; });
        ui.Invoke(() =>
        {
            s.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.True(Need(s, "DevDetail.Theme.Combo").IsEnabled, "theme combo must stay enabled while running");
            Assert.True(Need(s, "DevDetail.Preview.Next").IsEnabled);
            Assert.True(Need(s, "DevDetail.Preview.Prev").IsEnabled);
            return true;
        });
    }

    [Fact]
    public async Task RailStateTooltip_TwoWindowsTwoSessions_NoCrossThreadException()
    {
        using var ui1 = new UiSession();
        using var ui2 = new UiSession();
        var a = Render(ui1, SeededStore(), new FakeLiveDeviceSink());
        var b = Render(ui2, SeededStore(), new FakeLiveDeviceSink());
        for (var i = 0; i < 20; i++)
        {
            var t1 = Task.Run(() => ui1.Invoke(() => { Walk((FrameworkElement)a.Win.Content).OfType<OpenTurzx.App.Views.RailView>().First().RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); a.Win.UpdateLayout(); return true; }));
            var t2 = Task.Run(() => ui2.Invoke(() => { Walk((FrameworkElement)b.Win.Content).OfType<OpenTurzx.App.Views.RailView>().First().RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); b.Win.UpdateLayout(); return true; }));
            await Task.WhenAll(t1, t2);
        }
    }
}
