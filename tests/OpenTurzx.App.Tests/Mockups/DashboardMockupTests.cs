// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// Mockups: Info dashboard COMPACT (current) vs FILL2 (extra page height split equally between both card rows, and
// inside each card spread evenly above/between/below the content groups). Layout tweak applied in this test only
// (visual-tree edits after layout); no product code change.
// On demand: dotnet test tests\OpenTurzx.App.Tests --filter FullyQualifiedName~DashboardMockup (writes work\mockups\dash-*.png).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class DashboardMockupTests
{
    [Theory]
    [InlineData("light", 640, "")]
    [InlineData("dark", 640, "")]
    public void Render_Dashboard_Mockups(string mode, int height, string tag)
    {
        var outDir = Path.Combine(RepoRoot(), "work", "mockups");
        Directory.CreateDirectory(outDir);
        var tm = mode == "dark" ? ThemeMode.Dark : ThemeMode.Light;
        var compact = Shoot(tm, height, false, Path.Combine(outDir, $"dash-compact{tag}-{mode}.png"));
        var fill = Shoot(tm, height, true, Path.Combine(outDir, $"dash-fill2{tag}-{mode}.png"));
        // FILL: grid reaches the viewport bottom; hero cards keep their height.
        Assert.True(fill.PageHeight >= fill.Viewport - 0.5, $"fill page {fill.PageHeight} viewport {fill.Viewport}");
        Assert.True(fill.PageHeight >= compact.PageHeight, "fill must not shrink");
        Assert.True(fill.HeroHeight >= compact.HeroHeight - 0.5, $"hero {compact.HeroHeight} vs {fill.HeroHeight}");
    }

    [Theory]
    [InlineData("dash-fill2-default-light.png", 1000, 640, false)]
    public void Render_Fill_RealWindowSizes(string file, int width, int height, bool client)
    {
        var outDir = Path.Combine(RepoRoot(), "work", "mockups");
        Directory.CreateDirectory(outDir);
        var r = Shoot(ThemeMode.Light, height, true, Path.Combine(outDir, file), width, client);
        File.WriteAllText(Path.Combine(outDir, file + ".txt"), $"page={r.PageHeight} viewport={r.Viewport} scrollable={r.Scrollable}");
        Assert.True(r.PageHeight > 0);
    }

    [Theory]
    [InlineData("dash-fill3-default-light.png", 1000, 640, false, "light")]
    [InlineData("dash-fill3-default-dark.png", 1000, 640, false, "dark")]
    public void Render_Fill3_NoScroll(string file, int width, int height, bool client, string mode)
    {
        var outDir = Path.Combine(RepoRoot(), "work", "mockups");
        Directory.CreateDirectory(outDir);
        var r = Shoot(mode == "dark" ? ThemeMode.Dark : ThemeMode.Light, height, true, Path.Combine(outDir, file), width, client, true);
        File.WriteAllText(Path.Combine(outDir, file + ".txt"), $"page={r.PageHeight} viewport={r.Viewport} scrollable={r.Scrollable} minFont={MinFont} hero={HeroFont}");
        Assert.True(r.Scrollable < 0.5, $"scrollable {r.Scrollable}");
    }

    private static double MinFont;
    private static double HeroFont;

    // 3 x 2 at any width: tight gaps, cards without minimum height, hero font scaled with the row height (S14 tokens
    // Hero 64 / Body 14 / Caption 12 stay the ceiling / floor; nothing below 12).
    private static void ApplyThreeByTwo(Window w, Grid page, ScrollViewer sv)
    {
        page.ColumnDefinitions.Clear();
        page.RowDefinitions.Clear();
        for (var c = 0; c < 3; c++)
        {
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < page.Children.Count; i++)
        {
            var card = (FrameworkElement)page.Children[i];
            Grid.SetRow(card, i / 3);
            Grid.SetColumn(card, i % 3);
            card.Margin = new Thickness(5);
            card.MinHeight = 0;
        }

        w.UpdateLayout();
        var rowH = (sv.ViewportHeight - 10) / 2;
        HeroFont = Math.Clamp(Math.Floor(rowH * 0.16), 32, 64);
        foreach (var id in new[] { "Info.Cpu.Load", "Info.Gpu.Load", "Info.Ram.Load" })
        {
            var t = (TextBlock)Find(w, d => AutomationProperties.GetAutomationId(d) == id)!;
            t.FontSize = HeroFont;
            t.LineHeight = Math.Round(HeroFont * 1.12);
            t.Margin = new Thickness(0, 2, 0, 0);
        }

        // System card: tighter body and bars; the three disk rings scale down (>= 0.88 keeps their 14 px text >= 12).
        var sysBody = (Grid)((Grid)((Border)Find(w, d => AutomationProperties.GetAutomationId(d) == "Info.Sys.Card")!).Child).Children[1];
        sysBody.Margin = new Thickness(12, 8, 12, 8);
        foreach (var pb in sysBody.Children.OfType<StackPanel>().SelectMany(sp => sp.Children.OfType<ProgressBar>()))
        {
            pb.Margin = new Thickness(0, 2, 0, pb.Margin.Bottom > 4 ? 4 : 0);
        }

        // Disk rings: only the circle graphics shrink (cell width follows); the % and drive letter keep their size.
        var ringHost = (Panel)Find(sysBody, d => d is System.Windows.Controls.Primitives.UniformGrid)!;
        var inner = ((FrameworkElement)sysBody.Parent).ActualWidth - 24 - 10;
        var k = Math.Clamp(inner / 236, 0.75, 1);
        foreach (var cell in ringHost.Children.OfType<Grid>())
        {
            cell.Width = 76 * k;
            foreach (var shape in cell.Children.OfType<System.Windows.Shapes.Shape>())
            {
                shape.LayoutTransform = new ScaleTransform(k, k);
            }
        }

        page.Height = sv.ViewportHeight;
    }

    private static void MeasureFonts(DependencyObject root)
    {
        MinFont = double.MaxValue;
        void Walk(DependencyObject d)
        {
            if (d is TextBlock t && !string.IsNullOrWhiteSpace(t.Text) && t.ActualWidth > 0)
            {
                MinFont = Math.Min(MinFont, t.FontSize);
            }

            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                Walk(VisualTreeHelper.GetChild(d, i));
            }
        }

        Walk(root);
    }

    private static (double PageHeight, double Viewport, double HeroHeight, double Scrollable) Shoot(ThemeMode mode, int height, bool fill, string path, int width = 1000, bool client = false, bool fit3 = false)
    {
        using var ui = new UiSession();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0));
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var dir = Path.Combine(Path.GetTempPath(), "otowm-dash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var store = new SettingsStoreAdapter(new OpenTurzx.Core.Settings.SettingsStore(dir));
        var settings = new SettingsViewModel(store, new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), store, dialogs);
        var w = ui.ShowOffscreen(() =>
        {
            var win = new MainWindow(list, themes, settings, weather, loc) { Width = width, Height = height };
            win.AttachInfo(new SampleTelemetry(), new NoTick());
            ThemeManager.Apply(mode, win.Resources);
            return win;
        });
        ui.Invoke(() => { w.UpdateLayout(); return true; });
        UiNavigation.InvokeControl(ui, w, "Nav.Info");
        return ui.Invoke(() =>
        {
            w.UpdateLayout();
            if (client)
            {
                var c = (FrameworkElement)w.Content;
                w.Width += width - c.ActualWidth;
                w.Height += height - c.ActualHeight;
                w.UpdateLayout();
            }

            var page = (Grid)Find(w, d => AutomationProperties.GetAutomationId(d) == "Info.Page")!;
            var hero = (FrameworkElement)Find(w, d => AutomationProperties.GetAutomationId(d) == "Info.Cpu.Card")!;
            var sv = (ScrollViewer)Find(w, d => d is ScrollViewer s && s.Content == page)!;
            if (fit3)
            {
                ApplyThreeByTwo(w, page, sv);
            }

            if (fill)
            {
                ApplySymmetricFill(w, page, sv);
            }

            w.UpdateLayout();
            w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            MeasureFonts(page);
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path))
            {
                enc.Save(fs);
            }

            Assert.True(new FileInfo(path).Length > 0, path);
            return (page.ActualHeight, sv.ViewportHeight, hero.ActualHeight, sv.ScrollableHeight);
        });
    }

    private static void ApplySymmetricFill(Window w, Grid page, ScrollViewer sv)
    {
        FrameworkElement Card(string id) => (FrameworkElement)Find(w, d => AutomationProperties.GetAutomationId(d) == id)!;
        page.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        page.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
        page.MinHeight = sv.ViewportHeight;
        w.UpdateLayout();

        foreach (var id in new[] { "Info.Cpu.Card", "Info.Gpu.Card", "Info.Ram.Card" })
        {
            var g = (Grid)((Border)Card(id)).Child;
            // header and body grow in a fixed 125:150 ratio (identical on all three); big % centred in the header.
            g.RowDefinitions[0].Height = new GridLength(125, GridUnitType.Star);
            g.RowDefinitions[1].Height = new GridLength(150, GridUnitType.Star);
            var head = (Border)g.Children[0];
            var hg = (Grid)head.Child;
            hg.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
            ((FrameworkElement)hg.Children[1]).VerticalAlignment = VerticalAlignment.Center;
            var panel = (StackPanel)g.Children[1];
            var groups = panel.Children.Cast<FrameworkElement>().ToList();
            panel.Children.Clear();
            g.Children.Remove(panel);
            g.Children.Add(Spread(groups.Select(x => (UIElement)x).ToList(), 1, new Thickness(16, 0, 16, 0)));
        }

        var sysBody = (Grid)((Grid)((Border)Card("Info.Sys.Card")).Child).Children[1];
        var ring = (FrameworkElement)sysBody.Children[0];
        var meters = (StackPanel)sysBody.Children[1];
        var m = meters.Children.Cast<FrameworkElement>().ToList();
        var pair1 = new StackPanel(); var pair2 = new StackPanel();
        meters.Children.Clear();
        sysBody.Children.Clear();
        sysBody.RowDefinitions.Clear();
        pair1.Children.Add(m[0]); pair1.Children.Add(m[1]);
        pair2.Children.Add(m[2]); pair2.Children.Add(m[3]);
        var sysHost = Spread(new List<UIElement> { ring, pair1, pair2 }, 1, new Thickness(0));
        ReplaceBody(sysBody, sysHost);

        var dataBody = (Grid)((Grid)((Border)Card("Info.Data.Card")).Child).Children[1];
        var rows = ((StackPanel)dataBody.Children[0]).Children.OfType<Grid>().ToList();
        ((StackPanel)dataBody.Children[0]).Children.Clear();
        dataBody.Children.Clear();
        foreach (var r in rows)
        {
            r.Margin = new Thickness(0);
        }

        ReplaceBody(dataBody, Spread(rows.Cast<UIElement>().ToList(), 1, new Thickness(0)));

        var netBody = (Grid)((Grid)((Border)Card("Info.Net.Card")).Child).Children[1];
        var box = (Border)netBody.Children[1];
        var graph = (Grid)Find(w, d => AutomationProperties.GetAutomationId(d) == "Info.Net.Graph")!;
        w.UpdateLayout();
        // natural vertical scale: height follows the width (aspect), capped at box height - 16, centered in the box.
        var avail = Math.Max(40, graph.ActualHeight - 16);
        graph.Height = Math.Min(avail, graph.ActualWidth * 0.6);
        graph.VerticalAlignment = VerticalAlignment.Center;
        _ = box;
    }

    // Body grid keeps its own margin; the evenly spread host replaces its content.
    private static void ReplaceBody(Grid body, Grid host)
    {
        body.Children.Clear();
        body.RowDefinitions.Clear();
        body.Children.Add(host);
    }

    // Rows: Star, group, Star, group, ..., Star => equal gaps above, between and below the groups.
    private static Grid Spread(List<UIElement> groups, int row, Thickness margin)
    {
        var host = new Grid { Margin = margin };
        Grid.SetRow(host, row);
        for (var i = 0; i < groups.Count; i++)
        {
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 3 });
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (groups[i] is FrameworkElement fe)
            {
                fe.Margin = new Thickness(0);
            }

            Grid.SetRow(groups[i], (i * 2) + 1);
            host.Children.Add(groups[i]);
        }

        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 3 });
        return host;
    }

    private static DependencyObject? Find(DependencyObject root, Func<DependencyObject, bool> pred)
    {
        if (pred(root))
        {
            return root;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = Find(VisualTreeHelper.GetChild(root, i), pred);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            {
                return dir.FullName;
            }
        }

        throw new FileNotFoundException("repo root not found");
    }

    private static string LangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("lang dir not found");
    }

    // Same sample values as the Info shots in ScreenshotTests (FullSampleTelemetry).
    private sealed class SampleTelemetry : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal)
        {
            ["cpu.model|"] = "Ryzen 7 5800X", ["cpu.load|"] = 35, ["cpu.temp|"] = 58, ["cpu.clock|"] = 4300,
            ["cpu.fan|"] = 1100, ["cpu.power|"] = 68, ["cpu.voltage|"] = 1.18,
            ["gpu.model|"] = "RTX 4070", ["gpu.load|"] = 20, ["gpu.temp|"] = 52, ["gpu.clock|"] = 1900,
            ["gpu.fan|"] = 1300, ["gpu.power|"] = 115, ["gpu.voltage|"] = 0.95,
            ["ram.total.gb|"] = 32, ["ram.total|"] = 32768, ["ram.load|"] = 45, ["ram.free|"] = 17920, ["ram.used|"] = 14848,
            ["net.up|"] = 150.0, ["net.down|"] = 2048.0,
            ["disk.temp|1"] = 38, ["disk.activity|1"] = 12,
            ["disk.volume.used|C"] = 45, ["disk.volume.used|D"] = 30, ["disk.volume.used|E"] = 10,
        };

        public IReadOnlyList<string> FixedDrives { get; } = new[] { "C", "D", "E" };
        public bool SafeMode => false;
        public bool Fahrenheit => false;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n)
        {
            if (key is not ("net.up" or "net.down"))
            {
                return Array.Empty<object?>();
            }

            var peak = key == "net.down" ? 2048.0 : 150.0;
            return Enumerable.Range(0, n)
                .Select(i => (object?)(peak * (0.55 + 0.45 * Math.Abs(Math.Sin(i / 4.0)))))
                .ToArray();
        }
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }
}
