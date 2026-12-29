// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S25c v2 density showcase sheet (light theme): row 1 data scenarios at 1140x800, row 2 heavy data at heights 800/900/1000.
// On demand only (Category=Screenshots, OPENTURZX_SCREENSHOT_DIR).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS25cDensityShowcaseShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const double Scale = 0.6;
    private const int LabelH = 44;

    [Fact]
    public void Render_Owm_S25c_Density_Showcase()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Set {EnvVar} to an output directory.");
        Directory.CreateDirectory(dir!);
        var row1 = new[]
        {
            Frame("normal 3 disks / 2 adapters", 3, 2, 800),
            Frame("4 disks / 2 adapters", 4, 2, 800),
            Frame("5 disks / 3 adapters", 5, 3, 800),
            Frame("10 disks / 5 adapters", 10, 5, 800),
        };
        var row2 = new[]
        {
            Frame("heavy 5/3 @ h800", 5, 3, 800),
            Frame("heavy 5/3 @ h900", 5, 3, 900),
            Frame("heavy 5/3 @ h1000", 5, 3, 1000),
        };
        var rows = new[] { row1, row2 };
        var gap = 12;
        var width = rows.Max(r => r.Sum(f => f.PixelWidth) + gap * (r.Length + 1));
        var height = rows.Sum(r => r.Max(f => f.PixelHeight) + gap) + gap;
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
            var y = gap;
            foreach (var r in rows)
            {
                var x = gap;
                foreach (var f in r)
                {
                    dc.DrawImage(f, new Rect(x, y, f.PixelWidth, f.PixelHeight));
                    x += f.PixelWidth + gap;
                }
                y += r.Max(f => f.PixelHeight) + gap;
            }
        }
        rtb.Render(dv);
        var path = Path.Combine(dir!, "density-showcase.png");
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.True(width <= 3000, $"Sheet width {width} must be <= 3000.");
        Assert.True(new FileInfo(path).Length > 0);
    }

    // Animated frames (Category=Screenshots): 1140 px wide light-theme window, Czech UI, one PNG per frame.
    [Fact]
    public void Render_Owm_S25c_Density_Frames()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Set {EnvVar} to an output directory.");
        var framesDir = Path.Combine(dir!, "frames");
        Directory.CreateDirectory(framesDir);
        foreach (var old in Directory.GetFiles(framesDir, "frame-*.png")) File.Delete(old);

        var specs = new List<(string Scenario, int Disks, int Adapters, int Height)>();
        for (var d = 3; d <= 10; d++) specs.Add(($"{d} disks / 2 adapters", d, 2, 800));
        foreach (var a in new[] { 3, 4, 5 }) specs.Add(($"10 disks / {a} adapters", 10, a, 800));
        for (var h = 700; h <= 1100; h += 50) specs.Add(($"5 disks / 3 adapters, h{h}", 5, 3, h));
        specs.Add(("5 disks / 3 adapters, h700 (back)", 5, 3, 700));
        Assert.Equal(21, specs.Count);

        for (var i = 0; i < specs.Count; i++)
        {
            var s = specs[i];
            var frame = Frame(s.Scenario, s.Disks, s.Adapters, s.Height, scale: 1.0, labelH: 60, fontPx: 20, czech: true);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(frame));
            using (var fs = File.Create(Path.Combine(framesDir, $"frame-{i + 1:D2}.png"))) enc.Save(fs);
        }

        var written = Directory.GetFiles(framesDir, "frame-*.png");
        Assert.Equal(specs.Count, written.Length);
        Assert.All(written, p => Assert.True(new FileInfo(p).Length > 0, p));
    }

    private static OpenTurzx.Core.Localization.LocalizationService CsLocalization()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new OpenTurzx.Core.Localization.LocalizationService(
            new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
    }

    private static BitmapSource Frame(string scenario, int disks, int adapters, int windowHeight,
        double scale = Scale, int labelH = LabelH, double fontPx = 15, bool czech = false)
    {
        using var ui = new UiSession();
        var src = Fixture(disks, adapters);
        var loc = czech ? CsLocalization() : null;
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        var tick = new FakeTick();
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()))
            { Width = 1140, Height = windowHeight };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            if (loc is not null) OpenTurzx.App.Views.InfoLoc.Shared = loc;
            w.AttachInfo(src, tick);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.SysInfo");
        return ui.Invoke(() =>
        {
            tick.Fire();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var page = Walk(window).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "SysInfo.Page");
            var tag = (string)page.Tag;
            Assert.False(string.IsNullOrWhiteSpace(tag), "SysInfo.Page Tag must carry the density tag.");
            string Info(string id)
            {
                var card = Walk(window).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == id);
                var f = Walk(card).OfType<TextBlock>().First(t => (t.Tag as string) == "Number").FontSize;
                var b = Walk(card).OfType<Border>().First(x => (x.Tag as string) == "Bar").Height;
                return f.ToString("0.#", CultureInfo.InvariantCulture) + "/" + b.ToString("0.#", CultureInfo.InvariantCulture);
            }
            var fl = Info("SysInfo.Card.Cpu").Split('/');
            var fr = Info("SysInfo.Card.Ram").Split('/');
            var label = scenario + "  " + tag.Replace("density:", "") + ", font " + fl[0] + "/" + fr[0] + ", bar " + fl[1] + "/" + fr[1];
            var root = (FrameworkElement)window.Content;
            var full = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            full.Render(root);
            var w2 = (int)Math.Round(full.PixelWidth * scale);
            var h2 = (int)Math.Round(full.PixelHeight * scale);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w2, h2 + labelH));
                dc.DrawText(new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), fontPx, Brushes.Black, 1.0) { MaxTextWidth = w2 - 8, MaxLineCount = 2 }, new Point(4, 3));
                dc.DrawImage(new TransformedBitmap(full, new ScaleTransform(scale, scale)), new Rect(0, labelH, w2, h2));
            }
            var rtb = new RenderTargetBitmap(w2, h2 + labelH, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return (BitmapSource)rtb;
        });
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

    // Base telemetry shared by all fixtures (CPU, GPU, RAM, 6 fans); disks and adapters are injected by Fixture().
    private static FakeSysInfoSource Fixture(int disks, int adapters)
    {
        var s = new FakeSysInfoSource();
        s.Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
        s.Set("cpu.model", "Ryzen 9 9950X");
        s.Set("cpu.load", 3);
        s.Set("cpu.clock", 4136);
        s.Set("cpu.temp", 47);

        s.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        s.Set("gpu.load", 0);
        s.Set("gpu.clock", 2595);
        s.Set("gpu.temp", 31);
        s.Set("gpu.power", 58);
        s.Set("gpu.mem.used", 2048);
        s.Set("gpu.mem.free", 14336);

        s.Set("ram.total.gb", 16);
        s.Set("ram.used.gb", 24.8);
        s.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

        s.Set("cpu.fan", 1180);
        s.Set("gpu.fan", 1100);
        s.Set("fan.cpuopt", 1250);
        s.Set("fan.pump", 2650);
        s.Set("fan.case1", 820);
        s.Set("fan.case2", 815);

        for (int i = 0; i < disks; i++)
        {
            var letter = ((char)('C' + i)).ToString();
            s.Drives.Add(letter);
            s.Set("disk.info", $"Test SSD {letter} 1TB|NVMe|1000204886016|{i + 1}", letter);
            s.Set("disk.temp", 35 + i, (i + 1).ToString());
            s.Set("disk.volume.used", 40 + i, letter);
        }

        var names = Enumerable.Range(1, adapters).Select(n => $"Adapter {n}").ToArray();
        s.Set("net.adapters", string.Join("\n", names.Select(n => $"{n}|Ethernet|2500000000")));
        for (int i = 0; i < names.Length; i++)
        {
            s.Set("net.down", 100 + i * 10, names[i]);
            s.Set("net.up", 10 + i, names[i]);
        }
        return s;
    }

    private sealed class FakeSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }
}
