// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T069 (T063 slice B): the Library "new theme" path uses the unified NewThemeDialog; name/size/orientation/bg reach creation.
// Expected new API: IEditorWindowOpener.OpenNew(string name, int width, int height, string backgroundHex); ThemeLibraryViewModel.NewTheme(string name, int width, int height).
[Collection("Views")]
public class T069LibraryNewThemeTests
{
    private sealed class RecOpener : IEditorWindowOpener
    {
        public List<(string Name, int W, int H, string Bg)> Calls { get; } = new();
        public void OpenTheme(string themeKey) { }
        public void OpenNew() { }
        public void OpenNew(string name, int width, int height, string backgroundHex) => Calls.Add((name, width, height, backgroundHex));
    }

    private static MainWindow Build(UiSession ui)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang") });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var store = new FakeDeviceSettingsStore();
        store.Seed("dev-1", new DeviceSettingsDto("TURZX 88inch", 10, false, 5, 0, 0, 0, 0, "1.2_ENGv309", Array.Empty<ScheduleRowDto>()));
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var library = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(new[] { "Alpha", "Beta" }), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, library, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        return (MainWindow)win;
    }

    private static void Click(Window w, string name)
    {
        var b = (Button)w.FindName(name);
        b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));   // synchronous (peer Invoke is dispatched async)
    }

    private static (Window? Shown, NewThemeDialog? Dlg) OpenFromLibrary(MainWindow main, Action<NewThemeDialog> act)
    {
        Window? shown = null;
        main.NameDialogShower = w => { shown = w; if (w is NewThemeDialog nd) act(nd); };
        ((ShellModel)main.DataContext!).Themes.MenuNewCommand.Execute(null);
        return (shown, shown as NewThemeDialog);
    }

    [Fact]
    public void Library_NewTheme_RequestsUnifiedDialog_NotNameDialog()
    {
        using var ui = new UiSession();
        var main = Build(ui);
        ui.Invoke(() =>
        {
            var (shown, dlg) = OpenFromLibrary(main, d => Click(d, "CancelBtn"));
            Assert.IsType<NewThemeDialog>(shown);
            Assert.NotNull(dlg);
            Assert.Same(main, dlg!.Owner);
            return true;
        });
    }

    [Fact]
    public void Library_NewTheme_ShellModel_CreatesWithNameSizeOrientationAndBackground()
    {
        var rec = new RecOpener();
        var vm = new ThemeLibraryViewModel(new FakeDeviceSource(), new FakeThemeLibrary(new[] { "Alpha" }), new FakeDialogService(), null, null, null, rec);
        vm.NewTheme("Dev", 480, 1920);
        var c = Assert.Single(rec.Calls);
        Assert.Equal("Dev", c.Name);
        Assert.Equal((480, 1920), (c.W, c.H));
        Assert.Equal("#FF202020", c.Bg);
    }

    [Fact]
    public void Library_NewTheme_Dialog_OkReturnsNameAndVerticalSize()
    {
        using var ui = new UiSession();
        var main = Build(ui);
        ui.Invoke(() =>
        {
            NewThemeDialog.DeviceW = 1920; NewThemeDialog.DeviceH = 480;
            var (_, dlg) = OpenFromLibrary(main, d => { d.NameBox.Text = "Dev"; d.OrientV.IsChecked = true; Click(d, "OkBtn"); });
            Assert.True(dlg!.Result);
            Assert.Equal("Dev", dlg.ThemeName);
            Assert.Equal((480, 1920), (dlg.ThemeWidth, dlg.ThemeHeight));
            return true;
        });
    }

    [Fact]
    public void Library_NewTheme_Cancel_CreatesNothing()
    {
        using var ui = new UiSession();
        var main = Build(ui);
        ui.Invoke(() =>
        {
            var (_, dlg) = OpenFromLibrary(main, d => Click(d, "CancelBtn"));
            Assert.False(dlg!.Result);
            Assert.Null(dlg.ThemeName);
            Assert.Empty(main.OwnedWindows.OfType<EditorWindow>());
            return true;
        });
    }

    [Fact]
    public void Library_NewTheme_DuplicateName_RejectedUsingLibraryNames()
    {
        using var ui = new UiSession();
        var main = Build(ui);
        ui.Invoke(() =>
        {
            var (_, dlg) = OpenFromLibrary(main, d => { d.NameBox.Text = "alpha"; Click(d, "OkBtn"); });
            Assert.NotEqual(true, dlg!.Result);
            Assert.Null(dlg.ThemeName);
            Assert.Equal(Visibility.Visible, dlg.ErrText.Visibility);
            return true;
        });
    }
}
