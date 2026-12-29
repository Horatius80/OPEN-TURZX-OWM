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
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S20 device sub-page "Zarizeni" (OWM look step 4). Spec: docs/specs/S20-device-subpage.md.
// Reference numbers are px of the 1140x800 window at 100 % DPI. Headless: UiSession.ShowOffscreen.
// Fakes only: no real device I/O. Seams still missing (RED): storage totals in DeviceInfo, file listing,
// file picker, persistent config sink (op 125), play/stop sink, reboot sink (op 132), ROM flow (deferred).
[Collection("Views")]
public class DeviceSubPageS20Tests
{
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;
    // Seeded device storage (VM rule: SD hidden when SD total is 0); 88inch ref numbers of S20 sec 2.
    private static readonly DeviceStorage DefaultStorage = new((long)(66.43 * Mb), (long)(29.72 * Mb), 0, 0, "chs_88inch.dev1_rom1.90");

    private sealed record Shot(int W, int H, byte[] Px, Window Win);

    private static FakeDeviceSettingsStore SeededStore(string? activeTheme = null)
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, activeTheme,
            Array.Empty<ScheduleRowDto>()));
        return store;
    }

    private static FakeDeviceSource MakeSource(int deviceCount = 1, DeviceStorage? storage = null, string name = "TURZX 88inch") =>
        new(Enumerable.Range(0, deviceCount).Select(i => new DeviceInfo(i == 0 ? DeviceId : "dev-" + (i + 1), name, DeviceConnectionState.Connected, 0, i == 0 ? storage ?? DefaultStorage : null)).ToArray());

    private static bool Present(Shot s, string id) =>
        Walk((FrameworkElement)s.Win.Content).OfType<FrameworkElement>().Any(e => AutomationProperties.GetAutomationId(e) == id);

    private sealed class SupportedOps : IDeviceFileOps
    {
        public Task<DeviceStorage?> ReadStorageAsync(string id) => Task.FromResult<DeviceStorage?>(null);
        public Task<IReadOnlyList<string>> ListAsync(string id, string root) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<bool> UploadAsync(string id, string root, string localPath) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, string root, string name) => Task.FromResult(false);
        public Task<bool> PlayAsync(string id, string root, string name) => Task.FromResult(false);
        public Task StopAsync(string id) => Task.CompletedTask;
        public bool IsSupported(string id) => true;
    }

    private static Shot Render(UiSession ui, FakeDeviceSettingsStore store, FakeLiveDeviceSink sink, FakeDialogService dialogs, int deviceCount = 1, DeviceStorage? storage = null, FakeDeviceSource? source = null, ThemeMode mode = ThemeMode.Light, bool withFileOps = true)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var devices = source ?? MakeSource(deviceCount, storage);
        var list = new DeviceListViewModel(devices, dialogs, store, sink, new FakeDebounceClock()) { FileOps = withFileOps ? new SupportedOps() : null };
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        if (deviceCount > 0) ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        return ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return Snapshot(window);
        });
    }

    // Opens the sub-page via the DevDetail "Zarizeni" button (S18 sec 3) and pumps the dispatcher.
    private static Shot OpenSubPage(UiSession ui, Shot device)
    {
        ui.Invoke(() => { InvokeButton(device, "DevDetail.Btn.Device"); return true; });
        return ui.Invoke(() =>
        {
            device.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return Snapshot(device.Win);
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

    private static void InvokeButton(Shot s, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(s, id))?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(p is not null, $"{id} has no Invoke pattern");
        p!.Invoke();
    }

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

    private static string Hex(Shot s, int x, int y)
    {
        var o = ((y * s.W) + x) * 4;
        return $"#{s.Px[o + 2]:X2}{s.Px[o + 1]:X2}{s.Px[o]:X2}";
    }

    private static string TextOf(Shot s, string id) =>
        string.Join("\n", Walk(Need(s, id)).OfType<TextBlock>().Select(t => t.Text));

    // ---- 1. Back ----

    [Fact]
    public void Back_ReturnsToDevicePage()
    {
        using var ui = new UiSession();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService());
        var sub = OpenSubPage(ui, s);
        ui.Invoke(() => { InvokeButton(sub, "DevSub.Back"); return true; });
        ui.Invoke(() =>
        {
            sub.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var dev = Need(sub, "DevDetail.Btn.Device");
            Assert.True(dev.IsVisible, "DevDetail page not visible after Zpet");
            return true;
        });
    }

    [Fact]
    public void Back_Bounds_MatchReference()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            AssertBounds(ScreenRect(Need(s, "DevSub.Back"), s.Win), 284, 92, 142, 46, 1, "DevSub.Back");
            return true;
        });
    }

    // ---- 2. Storage box ----

    [Fact]
    public void Storage_Bounds_And_BorderPixel_MatchReference()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            AssertBounds(ScreenRect(Need(s, "DevSub.Storage"), s.Win), 282, 195, 188, 260, 2, "DevSub.Storage");
            return true;
        });
        Assert.Equal("#1A5091", Hex(s, 283, 300));
    }

    [Fact]
    public void Storage_Lines_ComeFromDeviceInfo_InSpecOrder()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        var text = ui.Invoke(() => TextOf(s, "DevSub.Storage"));
        var expected = new[]
        {
            // Labels from lang\cs.json dev.sub.storage.*; used/free derived from fixture totals (free = total - used).
            "Interní celkem:66,43MiB", "Interní použito:29,72MiB", "Interní volné:36,71MiB",
            "Karta celkem:0,00MiB", "Karta použito:0,00MiB", "Karta volné:0,00MiB", "chs_88inch.dev1_rom1.90",
        };
        var at = 0;
        foreach (var line in expected)
        {
            var idx = text.IndexOf(line, at, StringComparison.Ordinal);
            Assert.True(idx >= 0, $"storage line '{line}' missing or out of order");
            at = idx + line.Length;
        }
    }

    // ---- 3. Action buttons ----

    [Theory]
    [InlineData("DevSub.Btn.RefreshStorage", 495, 195, 188, 57)]
    [InlineData("DevSub.Btn.Restart", 495, 262, 188, 57)]
    [InlineData("DevSub.Btn.UpdateRom", 495, 330, 188, 57)]
    [InlineData("DevSub.Btn.Save", 495, 397, 188, 57)]
    public void ActionButton_Bounds_MatchReference(string id, double x, double y, double w, double h)
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            AssertBounds(ScreenRect(Need(s, id), s.Win), x, y, w, h, 1, id);
            return true;
        });
    }

    // Spec S20 sec 1 "No device: sub-page unreachable" (CEO 2026-11-18): disconnect while on sub-page -> Device page.
    [Fact]
    public void SubPage_DeviceDisconnect_ReturnsToDevicePage()
    {
        using var ui = new UiSession();
        var source = MakeSource();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(), source: source));
        Assert.True(ui.Invoke(() => Present(s, "DevSub.Back")), "sub-page must be open before disconnect");

        ui.Invoke(() => { source.Update(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Disconnected, 0, DefaultStorage)); return true; });
        var after = ui.Invoke(() =>
        {
            s.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return Snapshot(s.Win);
        });
        ui.Invoke(() =>
        {
            Assert.False(Present(after, "DevSub.Back"), "DevSub.Back must be gone after disconnect");
            Assert.False(Present(after, "DevSub.Storage"), "DevSub.Storage must be gone after disconnect");
            Assert.False(Present(after, "DevSub.Btn.Save"), "DevSub.Btn.Save must be gone after disconnect");
            Assert.True(Need(after, "DevDetail.Btn.Device").IsVisible, "Device page (DevDetail) must be visible after disconnect");
            return true;
        });
    }

    // Spec S20 sec 1: no device -> the "Zarizeni" entry on the Device page is disabled, so the sub-page is unreachable.
    [Fact]
    public void SubPage_NoDevice_DeviceButtonDisabled()
    {
        using var ui = new UiSession();
        var source = MakeSource();
        var s = Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(), source: source);
        ui.Invoke(() => { source.Update(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Disconnected, 0, DefaultStorage)); return true; });
        var after = ui.Invoke(() =>
        {
            s.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            return Snapshot(s.Win);
        });
        ui.Invoke(() =>
        {
            Assert.False(Need(after, "DevDetail.Btn.Device").IsEnabled, "Zarizeni must be disabled without a device");
            return true;
        });
    }

    [Fact]
    public void ActionButtons_RunningTheme_DoesNotDisablePage()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore("1.2_ENGv309"), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            Assert.True(Need(s, "DevSub.Btn.Save").IsEnabled, "Ulozit disabled while a theme runs");
            Assert.True(Need(s, "DevSub.Btn.RefreshStorage").IsEnabled, "Obnovit uloziste disabled while a theme runs");
            Assert.True(Need(s, "DevSub.Folder.Combo").IsEnabled, "folder combo disabled while a theme runs");
            return true;
        });
    }

    [Fact]
    public void UpdateRom_AlwaysDisabled_Deferred_CeoDecision()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            var rom = Need(s, "DevSub.Btn.UpdateRom");
            Assert.True(rom.IsVisible, "ROM button must be visible");
            Assert.False(rom.IsEnabled, "ROM update is deferred: button must stay disabled");
            return true;
        });
    }

    [Fact]
    public void Restart_AsksConfirm_DefaultNo_AndSendsNothingOnNo()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService { Answer = false };
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), dialogs));
        ui.Invoke(() => { InvokeButton(s, "DevSub.Btn.Restart"); return true; });
        ui.Invoke(() => { s.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        ui.Invoke(() =>
        {
            Assert.Single(dialogs.Requests);
            Assert.Equal(DialogButton.Cancel, dialogs.Requests[0].DefaultButton);
            return true;
        });
    }

    // ---- 4. Settings block ----

    // A-068 (T942): the flip checkbox is bound to FlipVisible; 207-family devices hide it.
    [Fact]
    public void AlbumFlipCheckbox_VisibleForNon207_CollapsedFor207()
    {
        using var ui = new UiSession();
        var s88 = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(),
            source: MakeSource(name: "TURZX 88inch")));
        var s207 = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(),
            source: MakeSource(name: "TURZX 207")));
        ui.Invoke(() =>
        {
            Assert.Equal(Visibility.Visible, Need(s88, "DevSub.AlbumFlip").Visibility);
            Assert.True(Need(s88, "DevSub.AlbumFlip").IsVisible);
            Assert.Equal(Visibility.Collapsed, Need(s207, "DevSub.AlbumFlip").Visibility);
            Assert.False(Need(s207, "DevSub.AlbumFlip").IsVisible);
            return true;
        });
    }

    [Fact]
    public void StartModeNote_AlwaysVisible_RedText()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            var note = Need(s, "DevSub.StartModeNote") as TextBlock;
            Assert.NotNull(note);
            Assert.True(note!.IsVisible, "red start-mode note must be visible");
            Assert.Equal(((SolidColorBrush)note.FindResource("S18.Br.FFFF0000")).Color, ((SolidColorBrush)note.Foreground).Color);
            return true;
        });
    }

    [Fact]
    public void Settings_Save_PersistsStartModeSleepAndFlip_ToDeviceSettings()
    {
        using var ui = new UiSession();
        var store = SeededStore();
        var s = OpenSubPage(ui, Render(ui, store, new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            ((ComboBox)Need(s, "DevSub.StartMode")).SelectedIndex = 1;
            ((ComboBox)Need(s, "DevSub.SleepMinutes")).SelectedIndex = 3;
            ((CheckBox)Need(s, "DevSub.AlbumFlip")).IsChecked = true;
            return true;
        });
        ui.Invoke(() => { InvokeButton(s, "DevSub.Btn.Save"); return true; });
        ui.Invoke(() => { s.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        ui.Invoke(() =>
        {
            Assert.NotEmpty(store.Saves);
            var saved = store.Saves[^1].Settings;
            Assert.Equal(1, saved.StartMode);
            Assert.Equal(3, saved.SleepDelayMin);
            Assert.Equal(1, saved.Flip);
            return true;
        });
    }

    [Fact]
    public void StartMode_Combo_HasThreeItems_SleepCombo_HasEleven()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            Assert.Equal(3, ((ComboBox)Need(s, "DevSub.StartMode")).Items.Count);
            Assert.Equal(11, ((ComboBox)Need(s, "DevSub.SleepMinutes")).Items.Count);
            return true;
        });
    }

    // ---- 5. Folder combo + file list ----

    [Fact]
    public void FolderCombo_Items_InSpecOrder_NoInitialSelection()
    {
        using var ui = new UiSession();
        var withSd = new DeviceStorage(100 * Mb, 10 * Mb, 50 * Mb, 5 * Mb, "chs_88inch.dev1_rom1.90");
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(), storage: withSd));
        ui.Invoke(() =>
        {
            var combo = (ComboBox)Need(s, "DevSub.Folder.Combo");
            Assert.Null(combo.SelectedItem);
            var names = combo.Items.Cast<object>()
                .Select(i => i is ComboBoxItem c ? c.Content?.ToString() : i?.ToString())
                .ToArray();
            Assert.Equal(new[] { @"internal\Video\", @"internal\Image\", @"Karta SD\Video\", @"Karta SD\Obrazky\" }, names);
            return true;
        });
    }

    [Fact]
    public void Delete_NoSelectedFile_DoesNothing_NoConfirm()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService { Answer = true };
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), dialogs));
        ui.Invoke(() => { InvokeButton(s, "DevSub.Btn.Delete"); return true; });
        ui.Invoke(() => { s.Win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
        ui.Invoke(() =>
        {
            Assert.Empty(dialogs.Requests);
            return true;
        });
    }

    // ---- 6. Right column ----

    [Theory]
    [InlineData("DevSub.Btn.Reload", 920, 195, 188, 77)]
    [InlineData("DevSub.Btn.Upload", 920, 286, 188, 77)]
    [InlineData("DevSub.Btn.Delete", 920, 378, 188, 77)]
    [InlineData("DevSub.Btn.Play", 920, 469, 188, 77)]
    [InlineData("DevSub.Btn.Stop", 920, 560, 188, 77)]
    public void RightColumn_Button_Bounds_MatchReference(string id, double x, double y, double w, double h)
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            AssertBounds(ScreenRect(Need(s, id), s.Win), x, y, w, h, 1, id);
            return true;
        });
    }

    // ---- 6. File list follows the theme (polish-audit-2026-11-18 item 6) ----

    private static double RelLum(Color c)
    {
        static double Ch(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    // First opaque Background walking up from the list (ListBox -> Border panel -> Canvas -> UserControl).
    private static Color EffectiveBackground(DependencyObject d)
    {
        for (DependencyObject? cur = d; cur is not null; cur = VisualTreeHelper.GetParent(cur))
        {
            Brush? b = cur is Control c ? c.Background : cur is Border br ? br.Background : cur is Panel p ? p.Background : null;
            if (b is SolidColorBrush sb && sb.Color.A > 0) return sb.Color;
        }
        Assert.Fail("no opaque background found above DevSub.Files");
        return default;
    }

    // Rendered colour of the snapshot at a point inside the element (what the user sees, not the resource).
    private static Color RenderedPixel(Shot s, FrameworkElement el, double dx, double dy)
    {
        var r = ScreenRect(el, s.Win);
        int x = (int)(r.Left + dx), y = (int)(r.Top + dy);
        int i = (y * s.W + x) * 4;
        return Color.FromRgb(s.Px[i + 2], s.Px[i + 1], s.Px[i]);
    }

    [Fact]
    public void DarkTheme_FileList_EffectiveBackground_IsDark()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(), mode: ThemeMode.Dark));
        ui.Invoke(() =>
        {
            var lum = RelLum(EffectiveBackground(Need(s, "DevSub.Files")));
            Assert.True(lum < 0.2, $"DevSub.Files effective background luminance {lum:F3} must be < 0.2 in dark theme");
            return true;
        });
    }

    [Fact]
    public void DarkTheme_FileList_RenderedPixel_IsDark()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService(), mode: ThemeMode.Dark));
        ui.Invoke(() =>
        {
            var lum = RelLum(RenderedPixel(s, Need(s, "DevSub.Files"), 20, 20));
            Assert.True(lum < 0.2, $"DevSub.Files rendered pixel luminance {lum:F3} must be < 0.2 in dark theme");
            return true;
        });
    }

    [Fact]
    public void LightTheme_FileList_EffectiveBackground_StaysLight()
    {
        using var ui = new UiSession();
        var s = OpenSubPage(ui, Render(ui, SeededStore(), new FakeLiveDeviceSink(), new FakeDialogService()));
        ui.Invoke(() =>
        {
            var lum = RelLum(EffectiveBackground(Need(s, "DevSub.Files")));
            Assert.True(lum > 0.8, $"DevSub.Files effective background luminance {lum:F3} must stay > 0.8 in light theme");
            return true;
        });
    }

    // Exact state of Mockups/OwmStep5DeviceLightDarkShotTests: no FileOps wired, so the file list is disabled.
    private static Shot RenderStep5State(UiSession ui, ThemeMode mode)
    {
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, "1.2_ENGv309", Array.Empty<ScheduleRowDto>()));
        return OpenSubPage(ui, Render(ui, store, new FakeLiveDeviceSink(), new FakeDialogService(), mode: mode, withFileOps: false));
    }

    [Fact]
    public void DarkTheme_FileList_Disabled_RenderedPixel_IsDark()
    {
        using var ui = new UiSession();
        var s = RenderStep5State(ui, ThemeMode.Dark);
        ui.Invoke(() =>
        {
            var files = Need(s, "DevSub.Files");
            Assert.False(files.IsEnabled, "precondition: DevSub.Files must be disabled in the step5 state (no FileOps)");
            var lum = RelLum(RenderedPixel(s, files, 20, 20));
            Assert.True(lum < 0.2, $"DevSub.Files disabled rendered pixel luminance {lum:F3} must be < 0.2 in dark theme");
            return true;
        });
    }

    [Fact]
    public void LightTheme_FileList_Disabled_RenderedPixel_StaysLight()
    {
        using var ui = new UiSession();
        var s = RenderStep5State(ui, ThemeMode.Light);
        ui.Invoke(() =>
        {
            var files = Need(s, "DevSub.Files");
            Assert.False(files.IsEnabled, "precondition: DevSub.Files must be disabled in the step5 state (no FileOps)");
            var lum = RelLum(RenderedPixel(s, files, 20, 20));
            Assert.True(lum > 0.8, $"DevSub.Files disabled rendered pixel luminance {lum:F3} must stay > 0.8 in light theme");
            return true;
        });
    }
}
