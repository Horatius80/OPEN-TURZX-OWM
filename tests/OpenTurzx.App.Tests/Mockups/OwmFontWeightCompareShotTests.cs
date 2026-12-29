// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Windows;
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

// Approval preview (no product change): Roboto Condensed Regular vs Light vs Mixed, real window renders, 3 panels per page.
// Weights are applied to the live visual tree of the test window only. On demand: OPENTURZX_SCREENSHOT_DIR=<dir>, --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmFontWeightCompareShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private enum Variant { Regular, Light, Mixed }

    [Fact]
    public void Render_FontWeight_Info() => Compose("font-weight-info-v2.png", 0);

    [Fact]
    public void Render_FontWeight_Settings() => Compose("font-weight-settings-v2.png", 2);

    [Fact]
    public void Light_ink_stroke_is_thinner_than_Regular()
    {
        using var ui = UiSession.OnApplicationThread();
        var (reg, lig, uri, wt) = ui.Invoke(() =>
        {
            Assert.True(new Typeface(LightFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal).TryGetGlyphTypeface(out var gt));
            return (Stroke(null), Stroke(LightFamily), gt!.FontUri.ToString(), gt.Weight.ToOpenTypeWeight());
        });
        var outDir = Environment.GetEnvironmentVariable(EnvVar);
        if (!string.IsNullOrWhiteSpace(outDir)) File.WriteAllText(Path.Combine(outDir, "font-weight-stroke-v2.txt"), $"Regular={reg:F2}px Light={lig:F2}px (lll, 200px) LightFontUri={uri} weight={wt}");
        Assert.Contains("robotocondensed-light", uri, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(300, wt);
        Assert.True(reg > 0 && lig > 0);
        Assert.True(lig < reg, $"Light {lig} must be thinner than Regular {reg}");
    }

    private static FontFamily LightFamily => new(new Uri("pack://application:,,,/OpenTURZX;component/Assets/Fonts/"), "./#Roboto Condensed Light");

    private static double Stroke(FontFamily? ff)
    {
        var tb = new TextBlock { Text = "lll", FontSize = 200, Foreground = Brushes.Black, Background = Brushes.White };
        if (ff is null) tb.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont"); else tb.FontFamily = ff;
        tb.Measure(new Size(2000, 400));
        tb.Arrange(new Rect(tb.DesiredSize));
        tb.UpdateLayout();
        int bw = (int)Math.Ceiling(tb.DesiredSize.Width), bh = (int)Math.Ceiling(tb.DesiredSize.Height);
        var rtb = new RenderTargetBitmap(bw, bh, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(tb);
        var px = new byte[bw * bh * 4];
        rtb.CopyPixels(px, bw * 4, 0);
        double sum = 0;
        int rows = 0;
        for (int y = bh * 40 / 100; y < bh * 60 / 100; y += 3)
        {
            double cov = 0;
            for (int x = 0; x < bw; x++) cov += (255 - px[(((y * bw) + x) * 4) + 1]) / 255.0;
            sum += cov / 3.0; // three stems
            rows++;
        }
        return sum / rows;
    }

    private static string Dir()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        return dir!;
    }

    private static void Compose(string file, int page)
    {
        var path = Path.Combine(Dir(), file);
        using var ui = UiSession.OnApplicationThread();
        var panels = new[] { Variant.Regular, Variant.Light, Variant.Mixed }.Select(v => Render(ui, v, page)).ToArray();
        ui.Invoke(() =>
        {
            const int W = 1140, H = 800, Cap = 30, Gap = 16;
            string[] names = { "1  Regular (current)", "2  Light (Roboto Condensed Light)", "3  Mixed: Light text, Regular numbers/values" };
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, (3 * W) + (2 * Gap), Cap + H));
                for (int i = 0; i < 3; i++)
                {
                    double x = i * (W + Gap);
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x22, 0x22, 0x22)), null, new Rect(x, 0, W, Cap));
                    var ft = new FormattedText(names[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 15, Brushes.White, 1.0);
                    dc.DrawText(ft, new Point(x + 10, (Cap - ft.Height) / 2));
                    dc.DrawImage(panels[i], new Rect(x, Cap, W, H));
                }
            }
            var rtb = new RenderTargetBitmap((3 * W) + (2 * Gap), Cap + H, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using var fs = File.Create(path);
            enc.Save(fs);
            return true;
        });
        var decoded = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        Assert.Equal((3 * 1140) + 32, decoded.PixelWidth);
        Assert.Equal(830, decoded.PixelHeight);
    }

    private static BitmapSource Render(UiSession ui, Variant variant, int page)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);

        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc);
            w.Width = 1140;
            w.Height = 800;
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            w.AttachInfo(new ShotSource(), new NoTick());
            return w;
        });
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        if (page == 2)
        {
            ui.Invoke(() =>
            {
                typeof(MainWindow).GetMethod("ShowPage", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(window, new object[] { 2 });
                window.UpdateLayout();
                return true;
            });
        }

        ui.Invoke(() => { window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); window.UpdateLayout(); return true; });

        return ui.Invoke(() =>
        {
            if (variant != Variant.Regular) Apply(window, variant);
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var root = (FrameworkElement)window.Content;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            rtb.Freeze();
            return (BitmapSource)rtb;
        });
    }

    // Only elements that use Roboto Condensed (icon/Oxanium/Audiowide text is untouched).
    private static bool IsBody(FontFamily f) => f.Source.Contains("Roboto Condensed", StringComparison.OrdinalIgnoreCase);

    private static bool IsValue(string? t) => !string.IsNullOrEmpty(t) && t.Any(char.IsDigit);

    private static void Apply(DependencyObject o, Variant v)
    {
        if (o is TextBlock tb)
        {
            if (IsBody(tb.FontFamily))
            { if (!(v == Variant.Mixed && IsValue(tb.Text))) tb.FontFamily = LightFamily; }
        }
        else if (o is Control c && IsBody(c.FontFamily))
        {
            var val = c is TextBox tx ? tx.Text : (c as ContentControl)?.Content as string;
            { if (!(v == Variant.Mixed && IsValue(val))) c.FontFamily = LightFamily; }
        }

        if (o is Visual)
            for (int i = 0, n = VisualTreeHelper.GetChildrenCount(o); i < n; i++) Apply(VisualTreeHelper.GetChild(o, i), v);
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    private sealed class ShotSource : IInfoTelemetrySource
    {
        private static readonly Dictionary<string, object?> V = new()
        {
            ["cpu.model|"] = "AMD Ryzen 7 7700", ["cpu.load|"] = 3, ["cpu.temp|"] = 47, ["cpu.clock|"] = 4136, ["cpu.fan|"] = 1161,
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
            key == "ram.load" ? Enumerable.Range(0, 60).Select(i => (object?)(38 + (6 * Math.Sin(i / 5.0)) + (i % 7))).ToArray() :
            Enumerable.Range(0, 60).Select(i => (object?)(1 + (9 * Math.Exp(-Math.Pow((i - 38) / 5.0, 2))) + ((i * 7) % 5 * 0.3))).ToArray();
    }
}
