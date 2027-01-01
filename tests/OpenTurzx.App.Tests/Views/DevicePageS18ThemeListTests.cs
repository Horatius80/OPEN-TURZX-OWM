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

// S18 section 8 (old-project theme list + editor menu, behaviour only). Reference px at 100 % DPI.
// Headless: UiSession.ShowOffscreen. Popups are read through Popup.Child. No OS input: Invoke patterns and programmatic property sets only.
[Collection("Views")]
public class DevicePageS18ThemeListTests
{
    private const string DeviceId = "dev-1";
    private static readonly string[] Themes = { "Alpha", "Beta", "Gamma" };

    private sealed class CountingImport : IImportWindowOpener
    {
        public int Calls { get; private set; }
        public void ShowImport() => Calls++;
    }

    private sealed class CountingEditor : IEditorWindowOpener
    {
        public int OpenThemeCalls { get; private set; }
        public int OpenNewCalls { get; private set; }
        public void OpenTheme(string themeKey) => OpenThemeCalls++;
        public void OpenNew() => OpenNewCalls++;
    }

    private sealed record Rig(UiSession Ui, Window Win, ShellModel Shell, CountingImport Import, CountingEditor Editor, FakeDeviceSettingsStore Store);

    private static Rig Build(UiSession ui, string[] themes, string? activeTheme = null)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, activeTheme,
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var import = new CountingImport();
        var editor = new CountingEditor();
        // Real applier, wired as in production (Adapters.cs): without it a pick is never applied to the device.
        var applier = new OpenTurzx.App.Shell.ThemeDeviceApplier(store, new FakeLiveDeviceSink(), null);
        var library = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(themes), dialogs, null, null, import, editor, applier);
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
        return ui.Invoke(() => new Rig(ui, window, (ShellModel)window.DataContext!, import, editor, store));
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

    // Finds an element by AutomationId in the main window or any other open window (dialogs). Null when absent.
    private static FrameworkElement? Find(Rig r, string id)
    {
        var roots = new List<Window> { r.Win };
        roots.AddRange(OpenWindows().Where(w => w != r.Win));
        foreach (var w in roots)
        {
            if (w.Content is not DependencyObject root) continue;
            var el = Walk(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);
            if (el is not null) return el;
        }

        return null;
    }

    // T821: in the full suite the Application belongs to another test's STA thread; Find must still work, dialogs included.
    [Fact]
    public void Find_ApplicationOwnedByAnotherThread_StillFindsOwnDialogs()
    {
        using var appThread = UiSession.OnApplicationThread();
        using var ui = new UiSession();
        var rig = Build(ui, Themes);
        ui.ShowOffscreen(() =>
        {
            var probe = new Border();
            AutomationProperties.SetAutomationId(probe, "T821.DialogProbe");
            return new Window { Content = new Grid { Children = { probe } }, Width = 100, Height = 100 };
        });

        ui.Invoke(() =>
        {
            Assert.False(System.Windows.Application.Current!.CheckAccess());
            Assert.NotNull(Find(rig, "T821.DialogProbe"));
            Assert.Null(Find(rig, "T821.Absent"));
            return true;
        });
    }

    // T821: Application.Windows throws off the Application's thread; then take this thread's window sources.
    private static IEnumerable<Window> OpenWindows() =>
        System.Windows.Application.Current is { } app && app.CheckAccess()
            ? app.Windows.OfType<Window>()
            : PresentationSource.CurrentSources.OfType<PresentationSource>()
                .Where(s => s.CheckAccess()).Select(s => s.RootVisual).OfType<Window>();

    private static FrameworkElement Need(Rig r, string id)
    {
        var el = Find(r, id);
        Assert.True(el is not null, $"missing AutomationId {id}");
        return el!;
    }

    private static Rect ScreenRect(FrameworkElement e, Window w)
    {
        var o = e.PointToScreen(new Point(0, 0));
        var root = ((FrameworkElement)w.Content).PointToScreen(new Point(0, 0));
        return new Rect(o.X - root.X, o.Y - root.Y, e.ActualWidth, e.ActualHeight);
    }

    private static void Near(double actual, double expected, double tol, string what) =>
        Assert.True(Math.Abs(actual - expected) <= tol, $"{what}: actual {actual:0.##}, expected {expected}+-{tol}");

    private static string[] Texts(DependencyObject root) =>
        Walk(root).OfType<TextBlock>().Select(x => x.Text).ToArray();

    private static System.Windows.Controls.Primitives.Popup PopupOf(DependencyObject el)
    {
        for (DependencyObject? p = el; p is not null; p = LogicalTreeHelper.GetParent(p))
            if (p is System.Windows.Controls.Primitives.Popup pop) return pop;
        Assert.Fail("element is not hosted in a Popup");
        return null!;
    }

    private static void InvokeButton(Rig r, string id)
    {
        var p = UIElementAutomationPeer.CreatePeerForElement(Need(r, id))?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.True(p is not null, $"{id} has no Invoke pattern");
        p!.Invoke();
        r.Win.UpdateLayout();
    }

    private static TextBlock NameBlock(FrameworkElement list, string name)
    {
        var tb = Walk(list).OfType<TextBlock>().FirstOrDefault(t => t.Text == name);
        Assert.True(tb is not null, $"row name '{name}' not found in list");
        return tb!;
    }

    private static FrameworkElement OpenList(Rig r)
    {
        var cb = (ComboBox)Need(r, "DevDetail.Theme.Combo");
        r.Ui.Invoke(() => { cb.IsDropDownOpen = true; r.Win.UpdateLayout(); return true; });
        return Need(r, "DevDetail.Theme.List");
    }

    // ---- A. Motivy drop-list look (S18 sec 8 "Look") ----

    [Fact]
    public void MotivyList_Width_Is276_WithPopupChild()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            var list = OpenList(r);
            var child = (FrameworkElement)PopupOf(list).Child!;
            Near(child.ActualWidth, 276, 2, "popup width");
            return true;
        });
    }

    [Fact]
    public void MotivyList_LandscapeThumb_252Wide_AspectKept_NameBelowLeftAligned()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            var list = OpenList(r);
            var thumbs = Walk(list).OfType<Image>()
                .Where(i => i.Source is BitmapSource bs && bs.PixelWidth >= bs.PixelHeight && i.ActualWidth > 0).ToArray();
            Assert.NotEmpty(thumbs);
            var img = thumbs[0];
            var bs0 = (BitmapSource)img.Source;
            var ir = ScreenRect(img, r.Win);
            Near(ir.Width, 252, 1, "landscape thumb width");
            Near(ir.Height, 252.0 * bs0.PixelHeight / bs0.PixelWidth, 2, "landscape thumb height keeps aspect");
            var name = Walk(list).OfType<TextBlock>().First(t => !string.IsNullOrEmpty(t.Text));
            var nr = ScreenRect(name, r.Win);
            Assert.True(nr.Top >= ir.Bottom - 1, $"name top {nr.Top:0.##} must be under thumb bottom {ir.Bottom:0.##}");
            Near(nr.Left, ir.Left, 2, "name left aligned with thumb");
            return true;
        });
    }

    [Fact]
    public void MotivyList_PortraitThumb_Height200()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            // Fixture: one portrait theme item (70x280 thumbnail) added to the list.
            var pix = new WriteableBitmap(70, 280, 96, 96, PixelFormats.Bgra32, null);
            pix.Freeze();
            r.Shell.ThemeItems.Add(new ThemeItem(r.Shell.ThemeItems.Count, "Portrait") { Thumbnail = pix, IsPortrait = true });
            var list = OpenList(r);
            var portrait = Walk(list).OfType<Image>()
                .Where(i => i.Source is BitmapSource bs && bs.PixelHeight > bs.PixelWidth && i.ActualHeight > 0).ToArray();
            Assert.NotEmpty(portrait);
            Near(ScreenRect(portrait[0], r.Win).Height, 200, 1, "portrait thumb height");
            return true;
        });
    }

    [Fact]
    public void MotivyList_Hover_NameBoldAndNoBackgroundChange()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            var list = OpenList(r);
            var name = NameBlock(list, "Beta");
            var before = BackgroundOf(name);
            Assert.NotEqual(FontWeights.Bold, name.FontWeight);
            name.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = UIElement.MouseEnterEvent });
            r.Win.UpdateLayout();
            Assert.Equal(FontWeights.Bold, name.FontWeight);
            Assert.Equal(before, BackgroundOf(name));
            return true;
        });
    }

    private static Color? BackgroundOf(DependencyObject el)
    {
        for (DependencyObject? p = el; p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is Border b && b.Background is SolidColorBrush s) return s.Color;
        return null;
    }

    [Fact]
    public void MotivyCombo_Closed_ShowsNameOnly_EllipsisTrimmed()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            var cb = (ComboBox)Need(r, "DevDetail.Theme.Combo");
            Assert.False(cb.IsDropDownOpen);
            Assert.Empty(Walk(cb).OfType<Image>());
            var shown = Walk(cb).OfType<TextBlock>().FirstOrDefault(t => t.Text == "Alpha");
            Assert.True(shown is not null, "closed combo does not show the selected name 'Alpha'");
            Assert.Equal(TextTrimming.CharacterEllipsis, shown!.TextTrimming);
            return true;
        });
    }

    [Fact]
    public void MotivyList_PickClosesList()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            OpenList(r);
            var cb = (ComboBox)Need(r, "DevDetail.Theme.Combo");
            Assert.True(cb.IsDropDownOpen);
            cb.SelectedIndex = 1;
            r.Win.UpdateLayout();
            Assert.False(cb.IsDropDownOpen);
            return true;
        });
    }

    // User decision 2026-12-25 (user-decisions.md "CEO split"): theme choice stays LIVE while running; a pick really changes the active theme.
    [Fact]
    public void MotivyCombo_PickWhileRunning_ChangesActiveTheme_AndComboEnabled()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        // ButtonAutomationPeer.Invoke defers the click (Dispatcher.BeginInvoke): assert in a separate Invoke.
        ui.Invoke(() => { InvokeButton(r, "DevDetail.Btn.StopStart"); return true; });
        ui.Invoke(() =>
        {
            r.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            r.Win.UpdateLayout();
            var btn = Need(r, "DevDetail.Btn.StopStart");
            Assert.Contains("Zastavit", Texts(btn));
            var cb = (ComboBox)Need(r, "DevDetail.Theme.Combo");
            Assert.True(cb.IsEnabled, "Motivy must stay enabled while running");
            var original = r.Shell.ActiveThemeItem?.Index;
            cb.SelectedIndex = 2;
            r.Win.UpdateLayout();
            Assert.Equal(2, r.Shell.ActiveThemeItem?.Index);
            Assert.NotEqual(original, r.Shell.ActiveThemeItem?.Index);
            Assert.Equal("Gamma", r.Store.Load(DeviceId).ActiveThemeId);
            return true;
        });
    }

    [Fact]
    public void MotivyCombo_PickWhileStopped_ShowsAndStoresPickedTheme()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            Assert.DoesNotContain("Zastavit", Texts(Need(r, "DevDetail.Btn.StopStart")));
            var cb = (ComboBox)Need(r, "DevDetail.Theme.Combo");
            cb.SelectedIndex = 2;
            r.Win.UpdateLayout();
            Assert.Equal(2, r.Shell.ActiveThemeItem?.Index);
            Assert.Equal(2, cb.SelectedIndex);
            Assert.Equal("Gamma", r.Store.Load(DeviceId).ActiveThemeId);
            return true;
        });
    }

    [Fact]
    public void MotivyCombo_PickThenBrightnessChange_KeepsPickedThemeInStore()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            ((ComboBox)Need(r, "DevDetail.Theme.Combo")).SelectedIndex = 2;
            r.Win.UpdateLayout();
            var slider = (Slider)Need(r, "DevDetail.Brightness");
            slider.Value = 40;
            // The slider saves on release; raise the release event the view listens to (no OS input).
            slider.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.LostMouseCaptureEvent });
            var stored = r.Store.Load(DeviceId);
            Assert.Equal(40, stored.Brightness);
            Assert.Equal("Gamma", stored.ActiveThemeId);
            return true;
        });
    }

    // ---- B. Editor-icon menu (S18 sec 8 "Editor icon") ----

    [Fact]
    public void EditMenu_EditCurrent_DisabledWithoutCurrentTheme()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes, activeTheme: null);
        ui.Invoke(() =>
        {
            InvokeButton(r, "DevDetail.EditMenu.Trigger");
            Assert.False(Need(r, "DevDetail.EditMenu.EditCurrent").IsEnabled);
            return true;
        });
    }

    [Fact]
    public void EditMenu_EditCurrent_DisabledWhenThemeFileMissing()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes, activeTheme: @"C:\no-such-folder\missing.turtheme");
        ui.Invoke(() =>
        {
            InvokeButton(r, "DevDetail.EditMenu.Trigger");
            Assert.False(Need(r, "DevDetail.EditMenu.EditCurrent").IsEnabled);
            return true;
        });
    }

    [Fact]
    public void EditMenu_Open_DisabledWhenListEmpty()
    {
        using var ui = new UiSession();
        var r = Build(ui, Array.Empty<string>());
        ui.Invoke(() =>
        {
            InvokeButton(r, "DevDetail.EditMenu.Trigger");
            Assert.False(Need(r, "DevDetail.EditMenu.Open").IsEnabled);
            return true;
        });
    }

    [Fact]
    public void EditMenu_Open_ShowsSharedDropList_AnchoredRightOfIcon_NotImportWindow()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            InvokeButton(r, "DevDetail.EditMenu.Trigger");
            InvokeButton(r, "DevDetail.EditMenu.Open");
            Assert.Equal(0, r.Import.Calls);
            var list = Need(r, "DevDetail.Theme.List");
            var pop = PopupOf(list);
            Assert.True(pop.IsOpen, "editor drop-list is not open after Otevřít motiv");
            var child = (FrameworkElement)pop.Child!;
            // Popup offsets are relative to the combo's top-left (as set by MainWindow.ThemeCombo_Opened): absolute = combo origin + offset.
            var origin = Need(r, "DevDetail.Theme.Combo").TranslatePoint(new Point(0, 0), r.Win);
            var icon = Need(r, "DevDetail.EditMenu.Trigger");
            var ip = icon.TranslatePoint(new Point(0, 0), r.Win);
            Near(origin.X + pop.HorizontalOffset, ip.X + icon.ActualWidth + 8, 2, "list left = icon right + 8");
            Near(origin.Y + pop.VerticalOffset + child.ActualHeight / 2, ip.Y + icon.ActualHeight / 2, 2, "list vertically centred on icon");
            return true;
        });
    }

    [Fact]
    public void EditMenu_Open_PickingRow_OpensThemeInEditor()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() =>
        {
            InvokeButton(r, "DevDetail.EditMenu.Trigger");
            InvokeButton(r, "DevDetail.EditMenu.Open");
            var list = Need(r, "DevDetail.Theme.List");
            var row = NameBlock(list, "Beta");
            var item = (DependencyObject?)row;
            while (item is not null && item is not System.Windows.Controls.Primitives.ButtonBase && item is not ListBoxItem)
                item = VisualTreeHelper.GetParent(item);
            Assert.True(item is not null, "no pickable row above the name");
            if (item is System.Windows.Controls.Primitives.ButtonBase bb)
                bb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else ((ListBoxItem)item!).IsSelected = true;
            r.Win.UpdateLayout();
            Assert.Equal(1, r.Editor.OpenThemeCalls);
            Assert.Equal(0, r.Import.Calls);
            return true;
        });
    }

    // User decision 2026-12-25 (user-decisions.md "CEO split"): editor stays LIVE while running; the edit menu opens the pick list or editor.
    [Fact]
    public void EditMenu_Open_WorksWithRunning_ShowsPickList_AndOpensEditor()
    {
        using var ui = new UiSession();
        var r = Build(ui, Themes);
        ui.Invoke(() => { InvokeButton(r, "DevDetail.Btn.StopStart"); return true; });
        ui.Invoke(() =>
        {
            r.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            r.Win.UpdateLayout();
            var btn = Need(r, "DevDetail.Btn.StopStart");
            Assert.Contains("Zastavit", Texts(btn));
            Assert.True(((ComboBox)Need(r, "DevDetail.Theme.Combo")).IsEnabled, "precondition: theme combo enabled while running");
            InvokeButton(r, "DevDetail.EditMenu.Trigger");
            Assert.True(Need(r, "DevDetail.EditMenu.Open").IsEnabled, "editor pick list must be enabled while running");
            InvokeButton(r, "DevDetail.EditMenu.Open");
            var list = Need(r, "DevDetail.Theme.List");
            Assert.True(PopupOf(list).IsOpen, "pick list must open while running");
            var row = NameBlock(list, "Beta");
            var item = (DependencyObject?)row;
            while (item is not null && item is not System.Windows.Controls.Primitives.ButtonBase && item is not ListBoxItem)
                item = VisualTreeHelper.GetParent(item);
            Assert.True(item is not null, "no pickable row above the name");
            if (item is System.Windows.Controls.Primitives.ButtonBase bb)
                bb.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            else ((ListBoxItem)item!).IsSelected = true;
            r.Win.UpdateLayout();
            Assert.Equal(1, r.Editor.OpenThemeCalls);
            return true;
        });
    }
}
