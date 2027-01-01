// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using Path = System.IO.Path;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// Search box and filtered theme list inside the open theme drop-list; the list has no star button.
// Headless: no OS input, popups are read through Popup.Child.
[Collection("Views")]
public class ThemeSearchLikeViewTests
{
    private const string DeviceId = "dev-1";

    private sealed class NoopImport : IImportWindowOpener { public void ShowImport() { } }

    private sealed class NoopEditor : IEditorWindowOpener
    {
        public void OpenTheme(string themeKey) { }
        public void OpenNew() { }
    }

    private sealed record Rig(UiSession Ui, Window Win, ShellModel Shell, FakeDeviceSettingsStore Store, FakeAppSettingsStore App);

    private static Rig Build(UiSession ui, string[] themes, string activeTheme)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, activeTheme,
            Array.Empty<ScheduleRowDto>(), HideData: false));
        var app = new FakeAppSettingsStore();
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo(DeviceId, "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var library = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(themes), dialogs, app, null, new NoopImport(), new NoopEditor(),
            new ThemeDeviceApplier(store, new FakeLiveDeviceSink(), null));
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
        return ui.Invoke(() => new Rig(ui, window, (ShellModel)window.DataContext!, store, app));
    }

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

    private static FrameworkElement? Find(Rig r, string id) =>
        Walk((DependencyObject)r.Win.Content).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static T Need<T>(Rig r, string id) where T : FrameworkElement
    {
        var el = Find(r, id);
        Assert.True(el is T, $"missing AutomationId {id}");
        return (T)el!;
    }

    private static void Pump(Rig r)
    {
        r.Win.UpdateLayout();
        r.Win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static ComboBox Open(Rig r)
    {
        var cb = Need<ComboBox>(r, "DevDetail.Theme.Combo");
        cb.IsDropDownOpen = true;
        Pump(r);
        return cb;
    }

    private static void Type(Rig r, string text)
    {
        Need<TextBox>(r, "Thm.Search").Text = text;
        Pump(r);
    }

    private static string[] Shown(ComboBox cb) => cb.Items.Cast<object>().Select(i => i.ToString()!).ToArray();

    private static ComboBoxItem[] Items(ComboBox cb) =>
        Walk(((Popup)cb.Template.FindName("PART_Popup", cb)).Child).OfType<ComboBoxItem>().ToArray();

    private static string[] ItemNames(ComboBox cb) => Items(cb).Select(AutomationProperties.GetName).ToArray();

    // The items must be found in the open list, so the missing star is not an empty search.
    private static void AssertNoStar(Rig r)
    {
        var items = Items(Need<ComboBox>(r, "DevDetail.Theme.Combo"));
        Assert.NotEmpty(items);
        Assert.All(items, item => Assert.Empty(Walk(item).OfType<ButtonBase>()));
        Assert.Null(Find(r, "Thm.Item.0.Like"));
        Assert.DoesNotContain(Walk((DependencyObject)r.Win.Content).OfType<FrameworkElement>().Select(AutomationProperties.GetAutomationId),
            id => id.EndsWith(".Like", StringComparison.Ordinal));
    }

    private static void Run(string[] themes, string active, Action<Rig> body)
    {
        using var ui = new UiSession();
        var r = Build(ui, themes, active);
        ui.Invoke(() => { body(r); return true; });
    }

    [Fact]
    public void Typing_FiltersCaseInsensitive_ListStaysOpen_NothingApplied() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var cb = Open(r);
        r.Store.Saves.Clear();
        Type(r, "bET");
        Assert.Equal(new[] { "Beta" }, Shown(cb));
        Assert.True(cb.IsDropDownOpen, "search rebuild closed the list");
        Type(r, "zzz");
        Assert.Empty(Shown(cb));
        Assert.True(cb.IsDropDownOpen);
        Assert.NotNull(Find(r, "Thm.Search"));
        Type(r, "");
        Assert.Equal(new[] { "Alpha", "Beta" }, Shown(cb));
        Assert.True(cb.IsDropDownOpen);
        Assert.Empty(r.Store.Saves);
    });

    [Fact]
    public void OpenList_HasNoStarButton_NoApply_AlsoAfterReopen() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var cb = Open(r);
        r.Store.Saves.Clear();
        AssertNoStar(r);
        Assert.Equal(new[] { "Alpha", "Beta" }, ItemNames(cb));
        Assert.Equal(new[] { "Alpha", "Beta" }, Shown(cb));
        cb.IsDropDownOpen = false;
        Pump(r);
        Open(r);
        AssertNoStar(r);
        Assert.Equal(new[] { "Alpha", "Beta" }, ItemNames(cb));
        Assert.Empty(r.Store.Saves);
    });

    [Fact]
    public void OpenList_ShowsNoHeartOrStarGlyph() => Run(new[] { "Alpha" }, "Alpha", r =>
    {
        var cb = Open(r);
        AssertNoStar(r);
        var popup = ((Popup)cb.Template.FindName("PART_Popup", cb)).Child;
        var text = string.Concat(Walk(popup).OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("Alpha", text);
        Assert.DoesNotContain(text, ch => "\u2661\u2665\u2764\u2605\u2606\uEB51\uEB52\uE734\uE735".Contains(ch));
    });

    [Fact]
    public void FilteredList_ShowsOnlyTheMatch_WithSearchBox_AndNoStar() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var cb = Open(r);
        r.Store.Saves.Clear();
        Type(r, "bet");
        Assert.Equal("bet", r.Shell.Themes.SearchText);
        Assert.Equal("bet", Need<TextBox>(r, "Thm.Search").Text);
        Assert.Equal(new[] { "Beta" }, Shown(cb));
        AssertNoStar(r);
        Assert.Equal(new[] { "Beta" }, ItemNames(cb));
        Assert.True(cb.IsDropDownOpen);
        Type(r, "");
        Assert.Equal(new[] { "Alpha", "Beta" }, Shown(cb));
        Assert.Equal(new[] { "Alpha", "Beta" }, ItemNames(cb));
        AssertNoStar(r);
        Assert.Empty(r.Store.Saves);
    });

    [Fact]
    public void ActiveFilteredOut_PickingFirstResultApplies() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var cb = Open(r);
        r.Store.Saves.Clear();
        Type(r, "bet");
        Assert.Equal(-1, cb.SelectedIndex);
        cb.SelectedIndex = 0;
        Pump(r);
        Assert.False(cb.IsDropDownOpen);
        Assert.Equal("Beta", r.Store.Saves.Last().Settings.ActiveThemeId);
    });

    [Fact]
    public void Close_ResetsSearch_ComboShowsActiveThemeAgain() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var cb = Open(r);
        r.Store.Saves.Clear();
        Type(r, "bet");
        cb.IsDropDownOpen = false;
        Pump(r);
        Assert.Equal(string.Empty, r.Shell.Themes.SearchText);
        Assert.Equal(new[] { "Alpha", "Beta" }, Shown(cb));
        Assert.Equal("Alpha", cb.SelectedItem?.ToString());
        Assert.Empty(r.Store.Saves);
    });

    [Fact]
    public void PopupHeight_StaysFixedWhileFiltering() => Run(new[] { "Alpha", "Beta", "Gamma", "Delta" }, "Alpha", r =>
    {
        var cb = Open(r);
        var popup = (Popup)cb.Template.FindName("PART_Popup", cb);
        var box = (FrameworkElement)popup.Child;
        var height = box.ActualHeight;
        var offset = popup.VerticalOffset;
        Type(r, "gam");
        Assert.Equal(height, box.ActualHeight, 1);
        Assert.Equal(offset, popup.VerticalOffset);
    });

    [Fact]
    public void NavigationKeysInSearchBox_DoNotApplyOrClose() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var cb = Open(r);
        r.Store.Saves.Clear();
        var box = Need<TextBox>(r, "Thm.Search");
        foreach (var key in new[] { Key.Space, Key.Home, Key.End, Key.Up, Key.Down, Key.Left, Key.Right })
        {
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box)!, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
            Pump(r);
            Assert.True(cb.IsDropDownOpen, $"{key} closed the list");
        }

        Assert.Empty(r.Store.Saves);
    });

    // Look of the open drop-list in the real main window: empty search with a landscape and a portrait thumbnail.
    [Fact]
    public void Shots_OpenList_PlaceholderAndThumbnails() => Run(new[] { "Alpha", "Beta" }, "Alpha", r =>
    {
        var dir = ShotDir();
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            ThemeManager.Apply(mode, r.Win.Resources);
            var cb = Open(r);
            var items = r.Shell.ThemeItems;
            items[0].Thumbnail = Bands(400, 100, Colors.SteelBlue);
            items[1].IsPortrait = true;
            items[1].Thumbnail = Bands(140, 560, Colors.DarkOrange);
            Pump(r);

            var search = Need<TextBox>(r, "Thm.Search");
            Assert.Equal(string.Empty, search.Text);
            var hint = (TextBlock)search.Template.FindName("Hint", search);
            Assert.True(hint.IsVisible, "placeholder not visible");
            Assert.Equal(r.Shell.SearchPlaceholder, hint.Text);
            AssertNoStar(r);

            var box = (FrameworkElement)((Popup)cb.Template.FindName("PART_Popup", cb)).Child;
            for (var i = 0; i < 2; i++)
            {
                var item = (ComboBoxItem)cb.ItemContainerGenerator.ContainerFromIndex(i);
                var thumb = (Image)item.Template.FindName("Th", item);
                var t = thumb.TransformToAncestor(box).TransformBounds(new Rect(thumb.RenderSize));
                Assert.True(t.Width > 0 && t.Height > 0, $"thumbnail {i} not laid out: {t}");
                Assert.True(t.Left >= 0 && t.Right <= box.ActualWidth + 0.01, $"thumbnail {i} {t} leaves the list ({box.ActualWidth})");
            }

            foreach (var scale in new[] { 1.0, 1.5 })
                SaveShot(box, scale, Path.Combine(dir, FormattableString.Invariant($"t748-{mode.ToString().ToLowerInvariant()}-{scale:0.0}.png")));
            cb.IsDropDownOpen = false;
            Pump(r);
        }
    });

    // Workspace shots folder when the repo sits in the workspace, otherwise a temp folder.
    private static string ShotDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "03-work", "ACTIVE_PROJECT"))) d = d.Parent;
        var dir = d is null
            ? Path.Combine(Path.GetTempPath(), "openturzx-shots")
            : Path.Combine(d.FullName, "03-work", "projects", "open-turzx-owm", "outputs", "shots");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // Test thumbnail: white frame around a solid colour so edges and overlap are visible.
    private static BitmapSource Bands(int w, int h, Color c)
    {
        var px = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var edge = x < 4 || y < 4 || x >= w - 4 || y >= h - 4;
                var o = (y * w + x) * 4;
                px[o] = edge ? (byte)255 : c.B;
                px[o + 1] = edge ? (byte)255 : c.G;
                px[o + 2] = edge ? (byte)255 : c.R;
                px[o + 3] = 255;
            }

        return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
    }

    private static void SaveShot(FrameworkElement el, double scale, string path)
    {
        var size = new Rect(el.RenderSize);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(el), null, size);
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(new FileInfo(path).Length > 1000, path);
    }
}
