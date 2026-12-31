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
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T679: Forget button on disconnected device rows in the rail list (S09 sec 3.1, spec line 84,93).
[Collection("Views")]
public class DeviceForgetButtonTests
{
    private static readonly string[] ThemeNames = { "1.2_ENGv309" };

    // Shows the MainWindow with the given source and navigates to the Device page.
    private static (Window Window, DeviceListViewModel List, FakeDialogService Dialogs) ShowDevices(
        UiSession ui, IDeviceSource source, FakeDialogService dialogs, ThemeMode? mode = null)
    {
        var list = new DeviceListViewModel(source, dialogs);
        var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary(ThemeNames), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var loc = DeviceViewTests.CreateLocalization();
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc);
            if (mode is { } m) ThemeManager.Apply(m, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        return (window, list, dialogs);
    }

    private const string ForgetId = "Rail.Device.Forget";

    private static ListBox RailList(Window window) => (ListBox)DeviceViewTests.FindElement(window, "Rail.DeviceList")!;

    // All rail rows share one automation id, so the button is searched inside its row container.
    private static Button? RowForget(Window window, int row)
    {
        window.UpdateLayout();
        return RailList(window).ItemContainerGenerator.ContainerFromIndex(row) is DependencyObject item
            ? DeviceViewTests.FindElement(item, ForgetId) as Button
            : null;
    }

    private static bool HasForgetButton(UiSession ui, Window window, int row) =>
        ui.Invoke(() => RowForget(window, row) is { IsVisible: true });

    private static void ClickForget(UiSession ui, Window window, int row)
    {
        ui.Invoke(() =>
        {
            var button = RowForget(window, row);
            Assert.NotNull(button);
            var invoke = (IInvokeProvider)new ButtonAutomationPeer(button!).GetPattern(PatternInterface.Invoke)!;
            invoke.Invoke();
            return true;
        });
        ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            return true;
        });
    }

    [Fact]
    public void ConnectedRow_HasNoForgetButton()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        var devices = new RowSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var (window, _, _) = ShowDevices(ui, devices, dialogs);

        var hasForget = HasForgetButton(ui, window, 0);
        Assert.False(hasForget, "Connected row must NOT show a Forget button (S09 spec: only disconnected rows).");
    }

    [Fact]
    public void DisconnectedRow_HasForgetButton()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        var devices = new RowSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0));
        var (window, _, _) = ShowDevices(ui, devices, dialogs);

        var hasForget = HasForgetButton(ui, window, 0);
        Assert.True(hasForget, "Disconnected row MUST show a Forget button (S09 spec line 84,93).");
    }

    [Fact]
    public void OffRow_HasNoForgetButton()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        var devices = new RowSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Off, 0));
        var (window, _, _) = ShowDevices(ui, devices, dialogs);

        var hasForget = HasForgetButton(ui, window, 0);
        Assert.False(hasForget, "T679: button only when StateKey is dev.state.disconnected.");
    }

    [Fact]
    public void CompanionOnlyRow_HasNoForgetButton()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService();
        // CompanionOnly: empty device list + CompanionOnly flag on source (pattern from CompanionOnlyViewModelTests)
        var source = new RowSource { CompanionOnly = true };
        var (window, _, _) = ShowDevices(ui, source, dialogs);

        var hasForget = HasForgetButton(ui, window, 0);
        Assert.False(hasForget, "CompanionOnly row must NOT show Forget (it is not a real device).");
    }

    // Mutable source: Forget raises Changed like RuntimeDeviceSource does.
    private sealed class RowSource : IDeviceSource
    {
        private readonly List<DeviceInfo> _devices;
        public RowSource(params DeviceInfo[] devices) => _devices = devices.ToList();
        public bool CompanionOnly { get; init; }
        public IReadOnlyList<DeviceInfo> Devices => _devices;
        public event EventHandler? Changed;

        public bool Forget(string id)
        {
            var removed = _devices.RemoveAll(d => d.Id == id) > 0;
            if (removed) Changed?.Invoke(this, EventArgs.Empty);
            return removed;
        }
    }

    [Fact]
    public void ForgetButton_YesRemovesRow_NoLeavesUnchanged()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService { Answer = true };
        var devices = new RowSource(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0),
            new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Disconnected, 0));
        var (window, list, _) = ShowDevices(ui, devices, dialogs);

        // Before: 2 rows
        var beforeCount = ui.Invoke(() => list.Rows.Count);
        Assert.Equal(2, beforeCount);

        ClickForget(ui, window, 0);

        var afterCount = ui.Invoke(() => list.Rows.Count);
        Assert.Equal(1, afterCount);
        Assert.Single(dialogs.Requests);
        // ConfirmRequest is positional: (DialogId, Title, Message, DefaultButton, OkLabelKey?, CancelLabelKey?)
        // The title for forget is "dlg.confirm.forget.title" (en.json:96)
        Assert.Contains("forget", dialogs.Requests[0].Title);
    }

    [Fact]
    public void ForgetButton_NoLeavesListUnchanged()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService { Answer = false };
        var devices = new RowSource(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0),
            new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Disconnected, 0));
        var (window, list, _) = ShowDevices(ui, devices, dialogs);

        var beforeCount = ui.Invoke(() => list.Rows.Count);
        Assert.Equal(2, beforeCount);

        ClickForget(ui, window, 0);

        var afterCount = ui.Invoke(() => list.Rows.Count);
        Assert.Equal(2, afterCount);
    }

    [Fact]
    public void ForgetButton_MultiDevice_ReindexesAfterRemoval()
    {
        using var ui = new UiSession();
        var dialogs = new FakeDialogService { Answer = true };
        var devices = new RowSource(
            new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0),
            new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Disconnected, 0));
        var (window, list, _) = ShowDevices(ui, devices, dialogs);

        ClickForget(ui, window, 1);

        // After removal: only row 0 remains, reindexed
        var afterCount = ui.Invoke(() => list.Rows.Count);
        Assert.Equal(1, afterCount);
        var hasRow0 = HasForgetButton(ui, window, 0);
        var hasRow1 = HasForgetButton(ui, window, 1);
        Assert.True(hasRow0, "Row 0 must still exist after removing row 1.");
        Assert.False(hasRow1, "Row 1 must be gone after removing it (reindexed).");
    }

    [Fact]
    public void ForgetButton_IsNamedUncovered_AndDoesNotSelectRow()
    {
        using var ui = new UiSession();
        var devices = new RowSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0));
        var (window, _, dialogs) = ShowDevices(ui, devices, new FakeDialogService { Answer = false });
        var loc = DeviceViewTests.CreateLocalization();

        var (name, tip, hit, selected) = ui.Invoke(() =>
        {
            var button = RowForget(window, 0)!;
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
            var node = window.InputHitTest(center) as DependencyObject;
            while (node is not null && node != button) node = VisualTreeHelper.GetParent(node);
            return (AutomationProperties.GetName(button), button.ToolTip as string, node == button, RailList(window).SelectedIndex);
        });

        Assert.Equal(loc.Get("dlg.confirm.forget.title"), name);
        Assert.Equal(name, tip);
        Assert.True(hit, "Forget button is covered by another element.");

        ClickForget(ui, window, 0);

        Assert.Single(dialogs.Requests);
        Assert.Equal(selected, ui.Invoke(() => RailList(window).SelectedIndex));
    }

    [Fact]
    public void ForgetButton_DarkAndLightTheme_BothRender()
    {
        // Visual check: button exists in both themes (no crash, element found)
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            using var ui = new UiSession();
            var dialogs = new FakeDialogService();
            var devices = new RowSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Disconnected, 0));
            var list = new DeviceListViewModel(devices, dialogs);
            var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(ThemeNames), dialogs);
            var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
            var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
            var loc = DeviceViewTests.CreateLocalization();
            var window = ui.ShowOffscreen(() =>
            {
                var w = new MainWindow(list, themes, settings, weather, loc);
                ThemeManager.Apply(mode, w.Resources);
                return w;
            });
            UiNavigation.InvokeControl(ui, window, "Nav.Device");

            var hasForget = HasForgetButton(ui, window, 0);
            Assert.True(hasForget, $"Forget button must be present in {mode} theme.");
        }
    }

    [Fact]
    [Trait("Category", "Screenshots")]
    public void Shot_DisconnectedRow_DarkAndLight()
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir), "Set OPENTURZX_SCREENSHOT_DIR.");
        Directory.CreateDirectory(dir!);
        var shots = new List<BitmapSource>();
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            using var ui = new UiSession();
            var source = new RowSource(
                new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0),
                new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Disconnected, 0));
            var (window, _, _) = ShowDevices(ui, source, new FakeDialogService(), mode);
            shots.Add(ui.Invoke(() =>
            {
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(window);
                rtb.Freeze();
                return (BitmapSource)rtb;
            }));
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(shots[0], new Rect(0, 0, shots[0].PixelWidth, shots[0].PixelHeight));
            dc.DrawImage(shots[1], new Rect(0, shots[0].PixelHeight, shots[1].PixelWidth, shots[1].PixelHeight));
        }

        var all = new RenderTargetBitmap(Math.Max(shots[0].PixelWidth, shots[1].PixelWidth), shots[0].PixelHeight + shots[1].PixelHeight, 96, 96, PixelFormats.Pbgra32);
        all.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(all));
        var path = Path.Combine(dir!, "T679-impl.png");
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(new FileInfo(path).Length > 0, path);
    }

    // T786 (user decision 2026-12-23): marker x 13, name x 25, editor/rename/Forget at x 159/185/211.
    private const string EditorId = "DevDetail.EditMenu.Trigger", RenameId = "Rail.Device.Rename";

    private static readonly string LongName = new string('W', 60);

    private static RowSource ThreeRows() => new(
        new DeviceInfo("dev-1", LongName, DeviceConnectionState.Connected, 0),
        new DeviceInfo("dev-2", "Panel B", DeviceConnectionState.Disconnected, 0),
        new DeviceInfo("dev-3", "Panel C", DeviceConnectionState.Disconnected, 0));

    private static ListBoxItem Row(Window window, int row)
    {
        window.UpdateLayout();
        return (ListBoxItem)RailList(window).ItemContainerGenerator.ContainerFromIndex(row);
    }

    private static FrameworkElement RailOf(Window window)
    {
        DependencyObject node = RailList(window);
        while (node is not OpenTurzx.App.Views.RailView) node = VisualTreeHelper.GetParent(node);
        return (FrameworkElement)node;
    }

    private static Rect InRail(Window window, FrameworkElement el) =>
        el.TransformToAncestor(RailOf(window)).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

    private static FrameworkElement Icon(ListBoxItem row, string id) => (FrameworkElement)DeviceViewTests.FindElement(row, id)!;

    private static TextBlock NameBlock(ListBoxItem row) => Descendants(row).OfType<TextBlock>().First(t => t.TextTrimming == TextTrimming.CharacterEllipsis);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    [Fact]
    public void DeviceRow_MarkerNameAndIcons_AreAtApprovedPositions()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            for (var i = 0; i < 3; i++)
            {
                RailList(window).SelectedIndex = i;
                var row = Row(window, i);
                var marker = (FrameworkElement)row.Template.FindName("Marker", row);
                Assert.Equal(13, InRail(window, marker).X);
                Assert.Equal(25, InRail(window, NameBlock(row)).X);
                Assert.Equal(159, InRail(window, Icon(row, EditorId)).X);
                Assert.Equal(185, InRail(window, Icon(row, RenameId)).X);
                var forget = Icon(row, ForgetId);
                Assert.Equal(211, InRail(window, forget).X);
                Assert.Equal(237, InRail(window, forget).Right);
                Assert.Equal(InRail(window, Icon(row, EditorId)).Y, InRail(window, forget).Y);
                Assert.Equal(InRail(window, Icon(row, RenameId)).Y, InRail(window, forget).Y);
                Assert.Equal(46, row.ActualHeight);
            }

            return true;
        });
    }

    [Fact]
    public void LongName_EndsBeforeEditorIcon()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            var row = Row(window, 0);
            var name = InRail(window, NameBlock(row));
            Assert.Equal(159, name.Right);
            Assert.True(name.Right <= InRail(window, Icon(row, EditorId)).Left);
            return true;
        });
    }

    [Fact]
    public void ConnectedRow_ForgetSlot_CannotBeHitOrFocused()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            var button = (Button)Icon(Row(window, 0), ForgetId);
            Assert.Equal(Visibility.Hidden, button.Visibility);
            Assert.False(button.Focus());
            var node = window.InputHitTest(button.TranslatePoint(new Point(13, 13), window)) as DependencyObject;
            while (node is not null && node != button) node = VisualTreeHelper.GetParent(node);
            Assert.Null(node);
            return true;
        });
    }

    [Fact]
    public void EditMenu_IsAnchoredToMovedEditorIcon()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            SelectRow(window, 1);
            var icon = (Button)Icon(Row(window, 1), EditorId);
            ((IInvokeProvider)new ButtonAutomationPeer(icon).GetPattern(PatternInterface.Invoke)!).Invoke();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var menu = (FrameworkElement)DeviceViewTests.FindElement(window, "DevDetail.EditMenu")!;
            var at = icon.TranslatePoint(new Point(0, icon.ActualHeight), window);
            var m = menu.TranslatePoint(new Point(0, 0), window);
            Assert.Equal(159, InRail(window, icon).X);
            Assert.InRange(m.X - at.X, 4, 6);
            Assert.InRange(m.Y - at.Y, 1, 5);
            return true;
        });
    }

    // Selects a rail row as a user click does (ListBox selection -> RailView.DeviceSelected) and settles layout.
    private static void SelectRow(Window window, int row)
    {
        RailList(window).SelectedIndex = row;
        Settle(window);
        Assert.Equal(row, RailList(window).SelectedIndex);
    }

    private static void Settle(Window window)
    {
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static OpenTurzx.App.Views.RailView Rail(Window window) => (OpenTurzx.App.Views.RailView)RailOf(window);

    private static bool MenuOpen(Window window) => ((ShellModel)window.DataContext).Themes.EditMenuOpen;

    private static void RaiseClick(Window window, int row, string id)
    {
        ((Button)Icon(Row(window, row), id)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Settle(window);
    }

    private static void AssertIconsEnabledOnlyOn(Window window, int selected)
    {
        for (var row = 0; row < 3; row++)
        {
            Assert.Equal(row == selected, Icon(Row(window, row), EditorId).IsEnabled);
            Assert.Equal(row == selected, Icon(Row(window, row), RenameId).IsEnabled);
        }
    }

    // User decision 2026-12-30: editor and rename icons work only on the selected rail row.
    [Fact]
    public void EditorAndRename_AreEnabledOnlyOnSelectedRow()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            SelectRow(window, 0);
            AssertIconsEnabledOnlyOn(window, 0);
            SelectRow(window, 1);
            AssertIconsEnabledOnlyOn(window, 1);
            return true;
        });
    }

    [Fact]
    public void EditorAndRename_NothingSelected_AllDisabled()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            Rail(window).SetSelectedDevice(-1);
            Settle(window);
            Assert.Equal(-1, RailList(window).SelectedIndex);
            AssertIconsEnabledOnlyOn(window, -1);
            return true;
        });
    }

    // RaiseEvent bypasses IsEnabled, so this checks the handler guard itself.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(-1, 0)]
    [InlineData(-1, 1)]
    public void ClickOnUnselectedRow_OpensNoMenu_AndRequestsNoRename(int selected, int clicked)
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            ((MainWindow)window).NameDialogShower = _ => { };
            var renames = new List<int>();
            Rail(window).RenameRequested += (_, index) => renames.Add(index);
            if (selected < 0) Rail(window).SetSelectedDevice(-1);
            else SelectRow(window, selected);
            Settle(window);

            RaiseClick(window, clicked, EditorId);
            Assert.False(MenuOpen(window));
            RaiseClick(window, clicked, RenameId);
            Assert.Empty(renames);
            Assert.Equal(selected, RailList(window).SelectedIndex);
            return true;
        });
    }

    // Positive control for the test above: the same raised click does act on the selected row.
    [Fact]
    public void ClickOnSelectedRow_OpensMenu_AndRequestsRename()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            ((MainWindow)window).NameDialogShower = _ => { };
            var renames = new List<int>();
            Rail(window).RenameRequested += (_, index) => renames.Add(index);
            SelectRow(window, 1);

            RaiseClick(window, 1, EditorId);
            Assert.True(MenuOpen(window));
            RaiseClick(window, 1, RenameId);
            Assert.Equal(new[] { 1 }, renames);
            return true;
        });
    }

    [Fact]
    public void OpenEditMenu_ClosesWhenSelectionIsCleared()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        ui.Invoke(() =>
        {
            SelectRow(window, 0);
            RaiseClick(window, 0, EditorId);
            Assert.True(MenuOpen(window));
            Rail(window).SetSelectedDevice(-1);
            Settle(window);
            Assert.False(MenuOpen(window));
            return true;
        });
    }

    // First pixel row of a button that differs from the rail background left of the glyph.
    private static int InkTop(BitmapSource bmp, Rect r)
    {
        var w = (int)r.Width;
        var px = new byte[w * (int)r.Height * 4];
        bmp.CopyPixels(new Int32Rect((int)r.X, (int)r.Y, w, (int)r.Height), px, w * 4, 0);
        for (var y = 0; y < (int)r.Height; y++)
            for (var x = 1; x < w; x++)
            {
                var o = ((y * w) + x) * 4;
                var b = y * w * 4;
                if (Math.Abs(px[o] - px[b]) + Math.Abs(px[o + 1] - px[b + 1]) + Math.Abs(px[o + 2] - px[b + 2]) > 90) return y;
            }

        return -1;
    }

    private static BitmapSource Render(Window window)
    {
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        return Snap(window);
    }

    private static BitmapSource Snap(Window window)
    {
        window.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth), (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(window);
        rtb.Freeze();
        return rtb;
    }

    [Fact]
    public void TrashGlyph_InkTop_MatchesRenameGlyph()
    {
        using var ui = new UiSession();
        var (window, _, _) = ShowDevices(ui, ThreeRows(), new FakeDialogService());
        var (rename, forget) = ui.Invoke(() =>
        {
            var bmp = Render(window);
            var row = Row(window, 2);
            Rect At(string id) { var el = Icon(row, id); return el.TransformToAncestor(window).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight)); }
            return (InkTop(bmp, At(RenameId)), InkTop(bmp, At(ForgetId)));
        });
        Assert.True(rename >= 0 && forget >= 0, $"no ink rename={rename} forget={forget}");
        Assert.Equal(rename, forget);
    }

    [Fact]
    [Trait("Category", "Screenshots")]
    public void Shot_RailRows_T786()
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir), "Set OPENTURZX_SCREENSHOT_DIR.");
        Directory.CreateDirectory(dir!);
        var lang = new DirectoryInfo(AppContext.BaseDirectory);
        while (lang is not null && !File.Exists(Path.Combine(lang.FullName, "lang", "cs.json"))) lang = lang.Parent;
        var shots = new List<BitmapSource>();
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            using var ui = new UiSession();
            var source = new RowSource(
                new DeviceInfo("dev-1", "Obývací pokoj TURZX 8.8", DeviceConnectionState.Connected, 0),
                new DeviceInfo("dev-2", "Pracovna TURZX 8.8 palců", DeviceConnectionState.Disconnected, 0),
                new DeviceInfo("dev-3", "Panel B", DeviceConnectionState.Disconnected, 0));
            var dialogs = new FakeDialogService();
            var list = new DeviceListViewModel(source, dialogs);
            var loc = new OpenTurzx.Core.Localization.LocalizationService(
                new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(lang!.FullName, "lang"), Setting = "cs" });
            var window = ui.ShowOffscreen(() =>
            {
                var w = new MainWindow(list, new ThemeLibraryViewModel(source, new FakeThemeLibrary(ThemeNames), dialogs),
                    new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
                    new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
                { Width = 1140, Height = 800 };
                ThemeManager.Apply(mode, w.Resources);
                return w;
            });
            UiNavigation.InvokeControl(ui, window, "Nav.Device");
            shots.Add(ui.Invoke(() =>
            {
                Render(window); // flush first, then mark row 2 without raising the selection event (as in the approved preview)
                ((OpenTurzx.App.Views.RailView)RailOf(window)).SetSelectedDevice(1);
                return Snap(window);
            }));
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Gray, null, new Rect(0, 0, shots[0].PixelWidth, shots[0].PixelHeight * 2 + 16));
            dc.DrawImage(shots[0], new Rect(0, 0, shots[0].PixelWidth, shots[0].PixelHeight));
            dc.DrawImage(shots[1], new Rect(0, shots[0].PixelHeight + 16, shots[1].PixelWidth, shots[1].PixelHeight));
        }

        var all = new RenderTargetBitmap(shots[0].PixelWidth, shots[0].PixelHeight * 2 + 16, 96, 96, PixelFormats.Pbgra32);
        all.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(all));
        var path = Path.Combine(dir!, "T786-rail.png");
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(new FileInfo(path).Length > 0, path);
    }
}
