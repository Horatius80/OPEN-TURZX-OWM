// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Tests.Mockups;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T072 RED: Info page layout parity (manifest T072-manifest.md). Real MainWindow 1140x800, Nav.Info, off-screen.
[Collection("Views")]
public class T072InfoLayoutTests
{
    private static readonly string[] Cards = { "Info.Cpu.Card", "Info.Gpu.Card", "Info.Ram.Card" };

    internal static Window Open(UiSession ui, ThemeMode mode, double w = 1140, double h = 800, IInfoTelemetrySource? src = null, string lang = "cs")
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var window = ui.ShowOffscreen(() =>
        {
            var win = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs, null, null, null, new NoFans()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = w, Height = h };
            ThemeManager.Apply(mode, win.Resources);
            if (src is not null) win.AttachInfo(src, new SeedTick());
            return win;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Info");
        ui.Invoke(() => Settle(window));
        return window;
    }

    internal static void Settle(Window w)
    {
        w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        w.UpdateLayout();
    }

    internal static FrameworkElement? FindId(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var f = FindId(VisualTreeHelper.GetChild(root, i), id);
            if (f is not null) return f;
        }
        return null;
    }

    internal static List<TextBlock> ByTag(DependencyObject root, string tag)
    {
        var r = new List<TextBlock>();
        void Walk(DependencyObject o)
        {
            if (o is TextBlock t && Equals(t.Tag, tag)) r.Add(t);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Walk(VisualTreeHelper.GetChild(o, i));
        }
        Walk(root);
        return r;
    }

    // bounds of e in the coordinate space of ancestor
    internal static Rect Box(FrameworkElement e, Visual ancestor) =>
        e.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    internal static double Baseline(TextBlock t, Visual ancestor) => Box(t, ancestor).Top + t.BaselineOffset;

    internal sealed class NoFans : ISensorOptionsSource
    {
        public IReadOnlyList<string> Entries(string controlId) => Array.Empty<string>();
    }

    private static void ForEachCard(ThemeMode mode, Action<string, FrameworkElement, TextBlock, TextBlock, TextBlock, TextBlock> check, string? longName = null)
    {
        using var ui = new UiSession();
        var win = Open(ui, mode);
        ui.Invoke(() =>
        {
            foreach (var id in Cards)
            {
                var card = FindId(win, id) ?? throw new InvalidOperationException(id);
                var model = ByTag(card, "Model").First();
                if (longName is not null) { model.Text = longName; Settle(win); }
                check(id, card, model, ByTag(card, "Hero").First(), ByTag(card, "HeroUnit").First(), ByTag(card, "TypeLabel").First());
            }
        });
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Name_And_Hero_DoNotOverlap(ThemeMode mode) => ForEachCard(mode, (id, card, model, hero, unit, tag) =>
    {
        var m = Box(model, card); var h = Box(hero, card);
        Assert.True(m.Bottom + 4 <= h.Top, $"{id} name.Bottom {m.Bottom} + 4 > hero.Top {h.Top}");
    });

    [Theory]
    [InlineData(ThemeMode.Dark, 1140, 800)]
    [InlineData(ThemeMode.Light, 1140, 800)]
    [InlineData(ThemeMode.Dark, 1200, 900)]
    public void StripTitle_NotClipped(ThemeMode mode, double w, double h)
    {
        using var ui = new UiSession();
        var win = Open(ui, mode, w, h);
        ui.Invoke(() =>
        {
            foreach (var id in new[] { "Info.Net.Card", "Info.Sys.Card", "Info.Data.Card" })
            {
                var card = FindId(win, id)!;
                var title = ByTag(card, "StripTitle").First();
                DependencyObject? p = title; Border? strip = null;
                while (p is not null && strip is null) { p = VisualTreeHelper.GetParent(p); if (p is Border b && !double.IsNaN(b.Height)) strip = b; }
                Assert.NotNull(strip);
                var inner = strip!.ActualHeight - strip.Padding.Top - strip.Padding.Bottom;
                Assert.True(title.DesiredSize.Height <= inner + 0.5, $"{id} title h {title.DesiredSize.Height} > strip inner {inner}");
                var tb = Box(title, strip); var sb = new Rect(0, 0, strip.ActualWidth, strip.ActualHeight);
                Assert.True(sb.Contains(tb.TopLeft) && sb.Contains(tb.BottomRight), $"{id} title {tb} outside strip {sb}");
                Assert.True(title.FontSize <= 30, $"{id} title FontSize {title.FontSize} > 30");
            }
        });
    }

    [Fact]
    public void Scale_Stable_NoFeedback()
    {
        using var ui = new UiSession();
        var win = Open(ui, ThemeMode.Dark);
        double Hero() => ByTag(FindId(win, "Info.Cpu.Card")!, "Hero").First().FontSize;
        var first = ui.Invoke(Hero);
        ui.Invoke(() => { win.Width = 1200; Settle(win); win.Width = 1140; Settle(win); });
        var again = ui.Invoke(Hero);
        Assert.Equal(first, again, 0.5);
        Assert.True(first < 100, $"hero FontSize {first} suggests scale feedback (s~2.2)");
    }
}

// Real-app capture for the CEO old|new sheet. On demand: tools\test.ps1 -Screenshots (env OPENTURZX_SCREENSHOT_DIR).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class T072InfoRealShot
{
    [Fact] public void Shot_Dark() => Run(ThemeMode.Dark, "T072-new-dark.png");
    [Fact] public void Shot_Light() => Run(ThemeMode.Light, "T072-new-light.png");

    private static void Run(ThemeMode mode, string file)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir), "Set OPENTURZX_SCREENSHOT_DIR.");
        Directory.CreateDirectory(dir!);
        using var ui = new UiSession();
        var win = T072InfoLayoutTests.Open(ui, mode, src: new SeedSource());
        var bmp = ui.Invoke(() =>
        {
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(win.ActualWidth), (int)Math.Ceiling(win.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(win);
            rtb.Freeze();
            return (BitmapSource)rtb;
        });
        Assert.True(bmp.PixelWidth >= 1100 && bmp.PixelHeight >= 780, $"size {bmp.PixelWidth}x{bmp.PixelHeight}");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(Path.Combine(dir!, file));
        enc.Save(fs);
    }
}

internal sealed class SeedTick : IUiTick
{
    public event EventHandler? Tick { add { } remove { } }
}

internal sealed class SeedSource : IInfoTelemetrySource
{
    private static readonly Dictionary<string, object?> V = new()
    {
        ["cpu.model|"] = "AMD Ryzen 7 7700", ["cpu.load|"] = 2, ["cpu.temp|"] = 47, ["cpu.clock|"] = 4136, ["cpu.fan|"] = 1161,
        ["gpu.model|"] = "NVIDIA GeForce RTX 4080 SUPER", ["gpu.load|"] = 0, ["gpu.temp|"] = 31, ["gpu.clock|"] = 2595, ["gpu.fan|"] = 1301,
        ["ram.total|"] = 63122, ["ram.total.gb|"] = 64, ["ram.load|"] = 40, ["ram.free|"] = 37687, ["ram.used|"] = 25435,
        ["net.up|"] = 4, ["net.down|"] = 10,
        ["disk.volume.used|C"] = 46, ["disk.volume.used|D"] = 52, ["disk.volume.used|X"] = 76, ["disk.temp|1"] = 37, ["disk.activity|1"] = 5,
        ["cpu.power|"] = 27, ["cpu.voltage|"] = 1.21, ["gpu.power|"] = 58, ["gpu.voltage|"] = 1.01,
    };

    public IReadOnlyList<string> FixedDrives => new[] { "C", "D", "X" };
    public bool SafeMode => false;
    public bool Fahrenheit => false;
    public object? Get(string key, string sub = "") => V.TryGetValue(key + "|" + sub, out var v) ? v : null;

    public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
        Enumerable.Range(0, 60).Select(i => (object?)((key == "ram.load" ? 6 : 1) * (1 + (9 * Math.Exp(-Math.Pow((i - 38) / 5.0, 2))) + ((i * 7) % 5 * 0.3)))).ToArray();
}

internal static class T072UiExt
{
    public static void Invoke(this UiSession ui, Action a) => ui.Invoke<object?>(() => { a(); return null; });
}
