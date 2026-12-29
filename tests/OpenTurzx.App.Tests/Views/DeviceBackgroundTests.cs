// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T663 (A-045 button part): the Background button opens the background file choice on a stopped theme and validates the pick.
// Every click arms BackgroundPickOverride first, so no real file dialog is ever opened.
[Collection("Views")]
public class DeviceBackgroundTests
{
    private const string DeviceA = "dev-1";
    private const string DeviceB = "dev-2";
    private const string ButtonId = "DevDetail.Btn.Background";
    private const string NoticeDialogId = "Dlg.Notice";
    private const string FormatKey = "dev.sub.err.format";
    private const string NameKey = "dev.sub.err.name";

    private sealed record Page(MainWindow Window, DeviceListViewModel Devices, FakeDialogService Notices)
    {
        public ShellModel Shell => (ShellModel)Window.DataContext;
    }

    private sealed class Picks
    {
        public int Count;
        public List<(string Path, bool IsVideo)> Chosen { get; } = new();
    }

    private static Page Open(UiSession ui)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "en" });
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var store = new FakeDeviceSettingsStore();
        foreach (var id in new[] { DeviceA, DeviceB })
        {
            store.Seed(id, new DeviceSettingsDto("TURZX 88inch", 50, false, 5, 0, 0, 0, 0, "1.2_ENGv309",
                Array.Empty<ScheduleRowDto>(), HideData: false));
        }
        var source = new FakeDeviceSource(
            new DeviceInfo(DeviceA, "TURZX 88inch", DeviceConnectionState.Connected, 0),
            new DeviceInfo(DeviceB, "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(source, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(source, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var notices = new FakeDialogService();
        var window = (MainWindow)ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800, NoticeDialogs = notices });
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        var page = new Page(window, list, notices);
        ui.Invoke(() =>
        {
            list.Select(0);
            page.Shell.ThemeFileExists = _ => true;
            Settle(window);
            return true;
        });
        return page;
    }

    private static void Settle(Window w)
    {
        w.UpdateLayout();
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    private static FrameworkElement Need(Window w, string id) =>
        Assert.Single(Walk((FrameworkElement)w.Content).OfType<FrameworkElement>(), e => AutomationProperties.GetAutomationId(e) == id);

    // Arms the picker seam (counts calls, returns the fake pick) and the hand-off capture; must precede every click.
    private static Picks Arm(UiSession ui, Page p, string? pick)
    {
        var picks = new Picks();
        ui.Invoke(() =>
        {
            p.Window.BackgroundPickOverride = () => { picks.Count++; return pick; };
            p.Window.BackgroundChosen = (path, isVideo) => picks.Chosen.Add((path, isVideo));
            return true;
        });
        return picks;
    }

    // ButtonAutomationPeer.Invoke defers the click, so each click gets its own dispatcher round-trip.
    private static void Click(UiSession ui, Window w, string id)
    {
        ui.Invoke(() =>
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(Need(w, id));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            return true;
        });
        ui.Invoke(() => { Settle(w); return true; });
    }

    private static void SetRunning(UiSession ui, Page p, bool running) => ui.Invoke(() =>
    {
        p.Devices.Detail!.ThemeRunning = running;
        Settle(p.Window);
        return true;
    });

    // T797: the dialog is only built, never shown.
    [Fact]
    public void BackgroundDialog_Title_UsesDedicatedKeyPresentInEveryPack()
    {
        using var ui = new UiSession();
        var p = Open(ui);

        var title = ui.Invoke(() => MainWindow.CreateBackgroundDialog(p.Shell).Title);

        Assert.Equal("Choose a background picture or video", title);
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var packs = Directory.GetFiles(Path.Combine(d!.FullName, "lang"), "*.json");
        Assert.True(packs.Length >= 10);
        Assert.All(packs, f =>
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(f));
            Assert.True(json.RootElement.TryGetProperty("dev.bg.pick", out var v), f);
            Assert.False(string.IsNullOrWhiteSpace(v.GetString()), f);
        });
    }

    [Fact]
    public void StoppedTheme_ButtonClick_CallsPickerExactlyOnce()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, @"C:\x\a.png");

        Click(ui, p.Window, ButtonId);

        Assert.Equal(1, picks.Count);
        Assert.Single(picks.Chosen);
        Assert.Equal((@"C:\x\a.png", false), picks.Chosen[0]);
        Assert.Empty(p.Notices.Requests);
    }

    [Fact]
    public void RunningTheme_ButtonEnabled_CommandCallsPicker()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        SetRunning(ui, p, true);
        var picks = Arm(ui, p, @"C:\x\a.png");

        ui.Invoke(() =>
        {
            Assert.True(Need(p.Window, ButtonId).IsEnabled);
            Assert.False(Need(p.Window, "DevDetail.Btn.ClearCache").IsEnabled);
            p.Devices.Detail!.BackgroundCommand.Execute(null);
            return true;
        });

        Assert.Equal(1, picks.Count);
    }

    [Theory]
    [InlineData(@"C:\x\a.png", false)]
    [InlineData(@"C:\x\clip.mp4", true)]
    public void RunningTheme_ButtonClick_HandsOffPickFromMainWindow(string path, bool isVideo)
    {
        using var ui = new UiSession();
        var p = Open(ui);
        SetRunning(ui, p, true);
        var picks = Arm(ui, p, path);

        Click(ui, p.Window, ButtonId);

        Assert.Equal(new[] { (path, isVideo) }, picks.Chosen);
        Assert.Empty(p.Notices.Requests);
    }

    [Fact]
    public void Cancel_Null_NoNoticeNoHandOff()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, null);

        Click(ui, p.Window, ButtonId);

        Assert.Equal(1, picks.Count);
        Assert.Empty(p.Notices.Requests);
        Assert.Empty(picks.Chosen);
    }

    [Fact]
    public void Cancel_EmptyString_NoNoticeNoHandOff()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, "");

        Click(ui, p.Window, ButtonId);

        Assert.Equal(1, picks.Count);
        Assert.Empty(p.Notices.Requests);
        Assert.Empty(picks.Chosen);
    }

    [Theory]
    [InlineData(@"C:\x\A.PNG", false)]
    [InlineData(@"C:\x\B.JPEG", false)]
    [InlineData(@"C:\x\C.BMP", false)]
    [InlineData(@"C:\x\B.MP4", true)]
    [InlineData(@"C:\x\anim.GIF", true)]
    public void UpperCaseExtensions_Accepted_IsVideoCorrect(string path, bool isVideo)
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, path);

        Click(ui, p.Window, ButtonId);

        Assert.Equal(new[] { (path, isVideo) }, picks.Chosen);
        Assert.Empty(p.Notices.Requests);
    }

    [Theory]
    [InlineData(@"C:\x\readme")]
    [InlineData(@"C:\x\a.txt")]
    [InlineData(@"C:\x\a.mp4.txt")]
    [InlineData(@"C:\x\clip.GIF.mp4x")]
    public void UnsupportedOrMissingExtension_ShowsFormatNotice_NoHandOff(string path)
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, path);

        Click(ui, p.Window, ButtonId);

        Assert.Equal(1, picks.Count);
        Assert.Empty(picks.Chosen);
        var n = Assert.Single(p.Notices.Requests);
        Assert.Equal(NoticeDialogId, n.DialogId);
        Assert.Equal(FormatKey, n.Message);
    }

    [Theory]
    [InlineData(@"C:\x\my clip.mp4")]
    [InlineData("C:\\x\\\u017elu\u0165ou\u010dk\u00fd.mp4")]
    public void Video_NameWithSpaceOrDiacritics_ShowsNameNotice_NoHandOff(string path)
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, path);

        Click(ui, p.Window, ButtonId);

        Assert.Empty(picks.Chosen);
        var n = Assert.Single(p.Notices.Requests);
        Assert.Equal(NoticeDialogId, n.DialogId);
        Assert.Equal(NameKey, n.Message);
    }

    [Fact]
    public void Video_AsciiNameWithDigitsUnderscoreDash_Accepted()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var picks = Arm(ui, p, @"C:\x\clip_01-a.mp4");

        Click(ui, p.Window, ButtonId);

        Assert.Equal(new[] { (@"C:\x\clip_01-a.mp4", true) }, picks.Chosen);
        Assert.Empty(p.Notices.Requests);
    }

    [Fact]
    public void Picture_NameWithSpaceAndDiacritics_Accepted_NameRuleIsVideoOnly()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var path = "C:\\x\\my \u017elu\u0165 pic.png";
        var picks = Arm(ui, p, path);

        Click(ui, p.Window, ButtonId);

        Assert.Equal(new[] { (path, false) }, picks.Chosen);
        Assert.Empty(p.Notices.Requests);
    }

    [Fact]
    public void TwoDevices_SelectAwayAndBack_OneClickCallsPickerOnce()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        ui.Invoke(() => { p.Devices.Select(1); Settle(p.Window); return true; });
        ui.Invoke(() => { p.Devices.Select(0); Settle(p.Window); return true; });
        var picks = Arm(ui, p, @"C:\x\a.png");

        Click(ui, p.Window, ButtonId);

        Assert.Equal(1, picks.Count);
        Assert.Equal(new[] { (@"C:\x\a.png", false) }, picks.Chosen);
    }

    [Fact]
    public void SelectionCleared_OldDetailCommand_DoesNotCallPicker()
    {
        using var ui = new UiSession();
        var p = Open(ui);
        var old = ui.Invoke(() => p.Devices.Detail!);
        ui.Invoke(() => { p.Devices.Select(-1); Settle(p.Window); return true; });
        var picks = Arm(ui, p, @"C:\x\a.png");

        ui.Invoke(() => { old.BackgroundCommand.Execute(null); return true; });

        Assert.Equal(0, picks.Count);
        Assert.Empty(picks.Chosen);
        Assert.Null(p.Devices.Detail);
    }
}
