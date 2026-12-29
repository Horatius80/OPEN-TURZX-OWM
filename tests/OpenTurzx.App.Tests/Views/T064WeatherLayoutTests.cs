// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using ThemeManager = OpenTurzx.App.Shell.ThemeManager;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T064/T081 RED: Weather window = old card layout (S2 visual spec), dark + light. Off-screen, no input emulation.
[Collection("Views")]
public class T064WeatherLayoutTests
{
    private const string WindowTypeName = "OpenTurzx.App.Views.WeatherWindow";
    private const double Tol = 1.0;

    private static (Window W, UiSession Ui) Open(ThemeMode mode)
    {
        var ui = new UiSession();
        var type = typeof(MainWindow).Assembly.GetType(WindowTypeName);
        Assert.True(type is not null, WindowTypeName + " must exist.");
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        var w = ui.ShowOffscreen(() => (Window)Activator.CreateInstance(type!, vm, loc)!);
        ui.Invoke(() => { ThemeManager.Apply(mode, w.Resources); w.UpdateLayout(); return 0; });
        return (w, ui);
    }

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new FileNotFoundException("lang/en.json");
    }

    private static FrameworkElement? ById(DependencyObject root, string id)
    {
        if (System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return root as FrameworkElement;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (ById(VisualTreeHelper.GetChild(root, i), id) is { } hit) return hit;
        return null;
    }

    private static FrameworkElement Named(Window w, string name)
    {
        var e = w.FindName(name) as FrameworkElement;
        Assert.True(e is not null, name + " must exist (T064 S2).");
        return e!;
    }

    private static FrameworkElement Id(Window w, string id)
    {
        var e = ById(w, id);
        Assert.True(e is not null, id + " must exist.");
        return e!;
    }

    private static Rect Box(Window w, FrameworkElement e) =>
        e.TransformToAncestor(w).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    public static TheoryData<ThemeMode> Modes => new() { ThemeMode.Dark, ThemeMode.Light };

    [Theory, MemberData(nameof(Modes))]
    public void Window_SizeAndNoCityElements(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var r = ui.Invoke(() => (w.Width, w.ResizeMode, w.SizeToContent,
                City: new[] { "Wx.City.Search", "Wx.City.Go", "Wx.City.Results", "Wx.City.Select" }.Count(i => ById(w, i) is not null),
                Boxes: Count<TextBox>(w)));
            // user decision 2026-12-25: DialogFrame adds rail+header (540 + 60 = 600).
            Assert.Equal(600, r.Width, 1);
            // user decision 2026-12-26: weatherK-B, window 600x548.
            Assert.Equal(506, ui.Invoke(() => w.ActualHeight), 2.0);
            Assert.Equal(ResizeMode.NoResize, r.ResizeMode);
            Assert.Equal(SizeToContent.Height, r.SizeToContent);
            Assert.Equal(0, r.City);
            Assert.Equal(0, r.Boxes);
        }
    }

    private static int Count<T>(DependencyObject root)
    {
        var n = root is T ? 1 : 0;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) n += Count<T>(VisualTreeHelper.GetChild(root, i));
        return n;
    }

    [Theory, MemberData(nameof(Modes))]
    public void Window_TitleDividerAndSectionHeaders(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var r = ui.Invoke(() =>
            {
                var title = Box(w, Named(w, "TitleText"));
                var div = Box(w, Named(w, "TitleDivider"));
                var key = Box(w, Id(w, "Wx.Key"));
                var gone = new[] { "LanguageHeader", "WeatherHeader", "AppLanguageLabel", "AppLanguageBox", "LanguageLabel", "LanguageBox" }
                    .Count(n => w.FindName(n) is not null);
                return (title, div, key, gone);
            });
            Assert.True(r.title.Bottom <= r.div.Top + Tol, "title above divider");
            Assert.InRange(r.div.Height, 1 - Tol, 1 + Tol);
            // user decision 2026-12-26: weatherK-B has no section headers and no language controls.
            Assert.Equal(0, r.gone);
            Assert.Equal(18, r.key.Top - r.div.Bottom, 1.0);
        }
    }

    [Theory, MemberData(nameof(Modes))]
    public void Window_ColumnsAndRowOrder(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var r = ui.Invoke(() => (
                Labels: new[] { "KeyLabel", "RefreshEveryLabel" }.Select(n => Box(w, Named(w, n))).ToArray(),
                Key: Box(w, Id(w, "Wx.Key")), Show: Box(w, Id(w, "Wx.Key.Reveal")),
                Test: Box(w, Id(w, "Wx.Key.Test")), Every: Box(w, Id(w, "Wx.Refresh.Every")),
                Save: Box(w, Id(w, "Wx.Save")), Cancel: Box(w, Id(w, "Wx.Cancel"))));
            var lx = r.Labels[0].Left;
            Assert.All(r.Labels, l => Assert.Equal(lx, l.Left, Tol));
            foreach (var v in new[] { r.Key, r.Every })
            {
                Assert.Equal(lx + 200, v.Left, Tol);
                Assert.Equal(268, v.Width, Tol);
            }
            Assert.True(r.Key.Bottom <= r.Show.Top + Tol, "key -> Show");
            Assert.True(r.Show.Bottom <= r.Test.Top + Tol && r.Test.Bottom <= r.Every.Top + Tol, "Show -> Test -> Refresh every");
            Assert.True(r.Every.Bottom <= r.Save.Top + Tol, "Refresh every -> Save");
            Assert.Equal(r.Cancel.Left - 12, r.Save.Right, Tol);
            Assert.Equal(r.Key.Right, r.Cancel.Right, Tol);
        }
    }

    [Theory, MemberData(nameof(Modes))]
    public void Window_StylesBrushesAndCardBackground(ThemeMode mode)
    {
        var (w, ui) = Open(mode);
        using (ui)
        {
            var r = ui.Invoke(() =>
            {
                static Color C(object? o) => ((SolidColorBrush)o!).Color;
                return (
                    Combo: Id(w, "Wx.Refresh.Every") is ComboBox c ? c.Style : null, Save: ((Button)Id(w, "Wx.Save")).Style,
                    SaveRes: w.TryFindResource("S21.BtnBlue"), ComboRes: w.TryFindResource("S20.Combo"),
                    CancelBg: C(((Button)Id(w, "Wx.Cancel")).Background), TestBg: C(((Button)Id(w, "Wx.Key.Test")).Background),
                    // user decision 2026-12-25: secondary buttons = S18.Br.BtnOffFill with ink S18.Br.FF000000 (replaces T088 grey).
                    SecRes: C(w.TryFindResource("S18.Br.BtnOffFill")), InkRes: C(w.TryFindResource("S18.Br.FF000000")),
                    CancelInk: C(((Button)Id(w, "Wx.Cancel")).Foreground), TestInk: C(((Button)Id(w, "Wx.Key.Test")).Foreground), Bg: C(w.Background), BgRes: C(w.TryFindResource("Brush.Window.Bg")),
                    Lbl: C(((TextBlock)Named(w, "KeyLabel")).Foreground), LblRes: C(w.TryFindResource("S18.Br.FF000000")));
            });
            Assert.Same(r.ComboRes, r.Combo);
            Assert.Same(r.SaveRes, r.Save);
            Assert.Equal(r.SecRes, r.CancelBg);
            Assert.Equal(r.SecRes, r.TestBg);
            Assert.Equal(r.InkRes, r.CancelInk);
            Assert.Equal(r.InkRes, r.TestInk);
            Assert.Equal(r.BgRes, r.Bg);
            Assert.Equal(r.LblRes, r.Lbl);
            if (mode == ThemeMode.Dark)
                Assert.NotEqual(Colors.White, r.Bg);
        }
    }
}
