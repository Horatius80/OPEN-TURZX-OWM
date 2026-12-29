// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T985 (user decision 2026-12-25, approved sheet3.png): WeatherWindow uses the shared DialogFrame look.
// Off-screen, no OS input. Close must equal the old system close (no Closing handlers -> Close()).
[Collection("Views")]
public class T985WeatherFrameTests
{
    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return d.FullName;
        throw new FileNotFoundException("lang/en.json not found");
    }

    private static LocalizationService Loc() => new(new LocalizationOptions
    {
        ShippedDir = Path.Combine(RepoRoot(), "lang"),
        UserDir = Path.Combine(Path.GetTempPath(), "t985-" + Guid.NewGuid().ToString("N")),
        Setting = "en",
    });

    private static (Window W, UiSession Ui) Open(ThemeMode mode)
    {
        var ui = new UiSession();
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var w = ui.ShowOffscreen(() => new OpenTurzx.App.Views.WeatherWindow(vm, Loc()));
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        return (w, ui);
    }

    private static Button Btn(Window w, string id)
    {
        foreach (var b in All<Button>(w))
            if (AutomationProperties.GetAutomationId(b) == id) return b;
        throw new Xunit.Sdk.XunitException(id + " not found in visual tree.");
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var hit in All<T>(VisualTreeHelper.GetChild(root, i))) yield return hit;
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Weather_UsesSharedFrame_NoSystemTitleBar(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var s = ui.Invoke(() =>
            {
                var chrome = WindowChrome.GetWindowChrome(w);
                return (
                    WindowStyle: w.WindowStyle,
                    CaptionHeight: chrome?.CaptionHeight ?? -1,
                    HasClose: Btn(w, "Win.Close") is not null,
                    Width: w.Width,
                    InnerGridPresent: Descendants(w).OfType<FrameworkElement>().Any(e => e.Name == "TitleText"));
            });
            Assert.Equal(WindowStyle.None, s.WindowStyle);
            Assert.Equal(56, s.CaptionHeight);
            Assert.True(s.HasClose);
            // user decision 2026-12-25: DialogFrame adds rail (58+2) and header (56+2+2) to the old 540 width.
            Assert.Equal(600, s.Width, 1);
            Assert.True(s.InnerGridPresent, "Original content must stay inside the frame.");
        }
    }

    // T1009 (user decision 2026-12-26): the Weather rail shows the partly-cloudy glyph.
    [Fact]
    public void T1009_Weather_RailShowsWeatherGlyph()
    {
        var (w, ui) = Open(ThemeMode.Dark);
        using (ui)
        {
            var found = ui.Invoke(() => Descendants(w).OfType<TextBlock>()
                .Any(t => t.Text == "\uF881" && Equals(t.FontFamily, w.FindResource("IconFont"))));
            Assert.True(found, "Rail glyph F881 in IconFont expected.");
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var d in Descendants(VisualTreeHelper.GetChild(root, i))) yield return d;
    }

    [Fact]
    public void Weather_CloseButton_ClosesWindow_OldSystemCloseSemantics()
    {
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => new OpenTurzx.App.Views.WeatherWindow(
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()), Loc()));
        var closed = false;
        ui.Invoke(() => { w.Closed += (_, _) => closed = true; return 0; });
        // Capture button and name before raising Click to avoid visual tree lookup after window closes
        var capturedBtn = ui.Invoke(() => Btn(w, "Win.Close"));
        var capturedName = ui.Invoke(() => AutomationProperties.GetName(capturedBtn));
        ui.Invoke(() => { capturedBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, capturedBtn)); return 0; });
        Assert.True(ui.Invoke(() => closed));
        Assert.Equal(Loc().Get("common.close.btn"), capturedName);
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Weather_ButtonsUseSharedLook(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var s = ui.Invoke(() =>
            {
                var save = (Button)Descendants(w).First(e => e is FrameworkElement f && f.Name == "SaveButton");
                var test = (Button)Descendants(w).First(e => e is FrameworkElement f && f.Name == "TestButton");
                var clear = (Button)Descendants(w).First(e => e is FrameworkElement f && f.Name == "ClearButton");
                var refresh = (Button)Descendants(w).First(e => e is FrameworkElement f && f.Name == "RefreshButton");
                var cancel = (Button)Descendants(w).First(e => e is FrameworkElement f && f.Name == "CancelButton");
                return (
                    CancelLook: ReferenceEquals(cancel.Background, w.FindResource("S18.Br.BtnOffFill")) && ReferenceEquals(cancel.Foreground, w.FindResource("S18.Br.FF000000")),
                    SaveFill: ReferenceEquals(save.Background, w.FindResource("S18.Br.BtnFill")),
                    SaveStyle: ReferenceEquals(save.Style.BasedOn, save.FindResource("S20.Btn")),
                    TestFill: ReferenceEquals(test.Background, w.FindResource("S18.Br.BtnOffFill")),
                    ClearFill: ReferenceEquals(clear.Background, w.FindResource("S18.Br.BtnOffFill")),
                    RefreshFill: ReferenceEquals(refresh.Background, w.FindResource("S18.Br.BtnOffFill")),
                    TestInk: ReferenceEquals(test.Foreground, w.FindResource("S18.Br.FF000000")),
                    ClearInk: ReferenceEquals(clear.Foreground, w.FindResource("S18.Br.FF000000")),
                    RefreshInk: ReferenceEquals(refresh.Foreground, w.FindResource("S18.Br.FF000000")));
            });
            Assert.True(s.CancelLook, "CancelButton uses the secondary look.");
            Assert.True(s.SaveFill, "SaveButton uses the S20.Btn fill.");
            Assert.True(s.SaveStyle, "SaveButton style must derive from S20.Btn.");
            Assert.True(s.TestFill && s.ClearFill && s.RefreshFill, "Test/Clear/Refresh keep template with S18.Br.BtnOffFill.");
            Assert.True(s.TestInk && s.ClearInk && s.RefreshInk, "Test/Clear/Refresh ink = S18.Br.FF000000.");
        }
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void Weather_Renders_FramePng(ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(RepoRoot(), "work", "t985");
        Directory.CreateDirectory(dir);
        var (w, ui) = Open(mode);
        using (ui)
        {
            var file = Path.Combine(dir, $"weather-{name}.png");
            ui.Invoke(() =>
            {
                w.UpdateLayout();
                var root = (FrameworkElement)w.Content;
                var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                bmp.Render(root);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bmp));
                using var stream = File.Create(file);
                png.Save(stream);
                return 0;
            });
            Assert.True(new FileInfo(file).Length > 1000, file);
        }
    }
}
