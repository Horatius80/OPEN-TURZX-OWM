// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S25d device-picker mockup sheet (MOCKUP ONLY, no product code): option A "+" vs option B funnel glyph, Fans popup open, light|dark.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS25dPickerOptionsShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string DeviceId = "dev-1";
    private const long Mb = 1024 * 1024;

    // state 0 = auto-shown, 1 = auto-hidden, 2 = manually shown
    private static readonly (string Name, string Val, int State)[] FanRows =
    {
        ("CPU ventilátor", "1 450 RPM", 0), ("GPU ventilátor", "1 120 RPM", 0), ("CPU OPT", "1 300 RPM", 0),
        ("Pumpa", "2 650 RPM", 0), ("Skříň 1", "980 RPM", 2), ("Skříň 2", "0 RPM", 1), ("Skříň 3", "0 RPM", 1),
    };

    [Fact]
    public void Render_Owm_S25d_Picker_Options_Sheet()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory and run with --filter Category=Screenshots.");
        Directory.CreateDirectory(dir!);
        var path = Path.Combine(dir!, "picker-options.png");
        var cells = new[]
        {
            Render(ThemeMode.Light, ""), Render(ThemeMode.Dark, ""),
            Render(ThemeMode.Light, ""), Render(ThemeMode.Dark, ""),
        };
        var w = cells[0].PixelWidth; var h = cells[0].PixelHeight;
        var sheet = new RenderTargetBitmap(w * 2, h * 2, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            for (var i = 0; i < 4; i++) dc.DrawImage(cells[i], new Rect((i % 2) * w, (i / 2) * h, w, h));
        }
        sheet.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(sheet));
        using (var fs = File.Create(path)) enc.Save(fs);
        Assert.Equal(2280, sheet.PixelWidth);
        Assert.Equal(1600, sheet.PixelHeight);
        Assert.True(new FileInfo(path).Length > 0, "Sheet PNG must be written and non-empty.");
    }

    private static BitmapSource Render(ThemeMode mode, string glyph)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var storage = new DeviceStorage((long)(66.43 * Mb), (long)(29.72 * Mb), 0, 0, "chs_88inch.dev1_rom1.90");
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0, storage) });
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, "1.2_ENGv309", Array.Empty<ScheduleRowDto>()));
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            w.AttachInfo(new SampleSysInfoSource(), new NoTick());
            return w;
        });
        UiNavigation.InvokeControl(ui, win, "Nav.SysInfo");
        ui.Invoke(() => { Pump(win); return true; });
        return ui.Invoke(() =>
        {
            var page = Walk(win).OfType<FrameworkElement>().FirstOrDefault(e =>
                System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SysInfo.Page");
            Assert.True(page is not null && page.IsVisible, "SysInfo.Page must be visible before the shot is taken.");
            // The page always lists 6 fans; the mockup collapses "Skříň 2" (0 RPM, auto-hidden) to match the popup state.
            var hidden = Walk(win).OfType<TextBlock>().FirstOrDefault(t => t.Text == "SKŘÍŇ 2");
            if (hidden is not null)
            {
                DependencyObject row = hidden;
                while (VisualTreeHelper.GetParent(row) is DependencyObject p && !(p is StackPanel sp && sp.Margin.Left == 20 && sp.Margin.Top == 8)) row = p;
                ((UIElement)row).Visibility = Visibility.Collapsed;
            }
            Border? fansBtn = null;
            foreach (var strip in Walk(win).OfType<Border>().Where(b => b.Child is TextBlock { Tag: "StripTitle" }).ToList())
            {
                var title = (TextBlock)strip.Child;
                var isFans = title.Text.StartsWith("VENTIL", StringComparison.Ordinal);
                var isTarget = isFans || title.Text.StartsWith("ÚLOŽ", StringComparison.Ordinal) || title.Text.StartsWith("SÍŤ", StringComparison.Ordinal);
                if (!isTarget) continue;
                strip.Child = null;
                var grid = new Grid();
                grid.Children.Add(title);
                var btn = Glyph(glyph, isFans);
                var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                if (isFans) right.Children.Add(Badge("+2"));
                right.Children.Add(btn);
                grid.Children.Add(right);
                strip.Child = grid;
                if (isFans) fansBtn = btn;
            }
            Assert.NotNull(fansBtn);
            var root = (FrameworkElement)win.Content;
            root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var pop = BuildPopup(win.Resources);
            pop.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            pop.Arrange(new Rect(pop.DesiredSize));
            pop.UpdateLayout();
            var at = fansBtn!.TransformToAncestor(root).Transform(new Point(fansBtn.ActualWidth, fansBtn.ActualHeight));
            var pb = new RenderTargetBitmap((int)Math.Ceiling(pop.DesiredSize.Width), (int)Math.Ceiling(pop.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
            pb.Render(pop);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(bmp, new Rect(0, 0, bmp.PixelWidth, bmp.PixelHeight));
                // No room below inside the 800 px window: flip above the button, like a real popup would.
                var top = at.Y + 6 + pb.PixelHeight <= bmp.PixelHeight ? at.Y + 6 : at.Y - fansBtn.ActualHeight - 6 - pb.PixelHeight;
                dc.DrawImage(pb, new Rect(at.X - pb.PixelWidth + 4, top, pb.PixelWidth, pb.PixelHeight));
            }
            var outBmp = new RenderTargetBitmap(bmp.PixelWidth, bmp.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            outBmp.Render(dv);
            outBmp.Freeze();
            return (BitmapSource)outBmp;
        });
    }

    private static Border Glyph(string glyph, bool open)
    {
        var t = new TextBlock { Text = glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "Font.SystemIcons");
        t.SetResourceReference(TextBlock.ForegroundProperty, "Info.OnHueText");
        return new Border
        {
            Width = 26, Height = 26, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, -6, 0), Child = t,
            Background = new SolidColorBrush(Color.FromArgb(open ? (byte)0x44 : (byte)0x1F, 255, 255, 255)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(open ? (byte)0x88 : (byte)0x44, 255, 255, 255)),
            BorderThickness = new Thickness(1),
        };
    }

    private static Border Badge(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        t.SetResourceReference(TextBlock.ForegroundProperty, "Info.HdrSys");
        var b = new Border { CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(0, 0, 8, 0), Height = 18, Child = t };
        b.SetResourceReference(Border.BackgroundProperty, "Info.OnHueText");
        return b;
    }

    private static FrameworkElement BuildPopup(ResourceDictionary res)
    {
        static TextBlock Tx(string s, string font, double size, string brush)
        {
            var t = new TextBlock { Text = s, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.FontFamilyProperty, font);
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }
        var list = new StackPanel();
        var title = Tx("VIDITELNÉ VENTILÁTORY", "BodyFont", 12, "Brush.Muted.Fg");
        title.Margin = new Thickness(12, 10, 12, 6);
        list.Children.Add(title);
        foreach (var (name, val, state) in FanRows)
        {
            var g = new Grid { Height = 30, Margin = new Thickness(4, 0, 4, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var on = state != 1;
            var box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Margin = new Thickness(8, 0, 10, 0), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center };
            box.SetResourceReference(Border.BorderBrushProperty, on ? "Brush.Accent" : "Brush.Control.Border");
            if (on)
            {
                box.SetResourceReference(Border.BackgroundProperty, "Brush.Accent");
                var ck = Tx("", "Font.SystemIcons", 12, "Brush.Window.Bg");
                ck.HorizontalAlignment = HorizontalAlignment.Center;
                box.Child = ck;
            }
            g.Children.Add(box);
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(Tx(name, "BodyFontRegular", 14, on ? "Brush.Window.Fg" : "Brush.Muted.Fg"));
            var capB = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(8, 1, 0, 0), BorderThickness = new Thickness(1), Child = Tx(state == 2 ? "ručně" : "auto", "BodyFontRegular", 11, "Brush.Muted.Fg") };
            capB.SetResourceReference(Border.BorderBrushProperty, "Brush.Control.Border");
            left.Children.Add(capB);
            Grid.SetColumn(left, 1);
            g.Children.Add(left);
            var v = Tx(val, "BodyFontRegular", 13, "Brush.Muted.Fg");
            v.Margin = new Thickness(16, 0, 10, 0);
            Grid.SetColumn(v, 2);
            g.Children.Add(v);
            list.Children.Add(g);
        }
        var sep = new Border { Height = 1, Margin = new Thickness(0, 8, 0, 0) };
        sep.SetResourceReference(Border.BackgroundProperty, "Brush.Panel.Border");
        list.Children.Add(sep);
        var reset = Tx("Obnovit automatiku", "BodyFont", 13, "Brush.Accent");
        reset.TextDecorations = TextDecorations.Underline;
        reset.Margin = new Thickness(12, 9, 12, 10);
        list.Children.Add(reset);
        var card = new Border { Width = 330, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = list };
        card.SetResourceReference(Border.BackgroundProperty, "Brush.Popup.Bg");
        card.SetResourceReference(Border.BorderBrushProperty, "Brush.Popup.Border");
        return new Border { Child = card, Resources = res };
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

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        win.UpdateLayout();
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    // Realistic sample telemetry: Ryzen 9 9950X, RTX 4080 SUPER 16 GB, 4x 16 GB DDR5, 3 disks, 2 NICs.
    private sealed class SampleSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new() { "C", "D", "E", "F", "G" };
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public SampleSysInfoSource()
        {
            Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
            Set("cpu.model", "Ryzen 9 9950X");
            Set("cpu.load", 3);
            Set("cpu.clock", 4136);
            Set("cpu.temp", 47);

            Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
            Set("gpu.load", 0);
            Set("gpu.clock", 2595);
            Set("gpu.temp", 31);
            Set("gpu.power", 58);
            Set("gpu.mem.used", 2048);
            Set("gpu.mem.free", 6144);

            Set("ram.total.gb", 64);
            Set("ram.used.gb", 24.8);
            Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

            Set("disk.info", "Samsung SSD 990 PRO 2TB|NVMe|2000398934016|1", "C");
            Set("disk.info", "WD_BLACK SN850X 4000GB|NVMe|4000787030016|2", "D");
            Set("disk.info", "Crucial MX500 500GB|SATA|536870912000|3", "E");
            Set("disk.volume.used", 61, "C");
            Set("disk.volume.used", 38, "D");
            Set("disk.volume.used", 72, "E");
            Set("disk.temp", 41, "1");
            Set("disk.temp", 39, "2");
            Set("disk.temp", 35, "3");
            Set("disk.info", "Seagate IronWolf 8TB|SATA|8001563222016|4", "F");
            Set("disk.info", "Kingston KC3000 1TB|NVMe|1000204886016|5", "G");
            Set("disk.volume.used", 55, "F");
            Set("disk.volume.used", 20, "G");
            Set("disk.temp", 33, "4");
            Set("disk.temp", 44, "5");

            Set("net.down", 5120);
            Set("net.up", 640);
            Set("net.down", 4800, "Ethernet");
            Set("net.up", 520, "Ethernet");
            Set("net.down", 320, "Wi-Fi");
            Set("net.up", 120, "Wi-Fi");
            Set("cpu.fan", 1450);
            Set("gpu.fan", 1120);
            Set("fan.cpuopt", 1300);
            Set("fan.pump", 2650);
            Set("fan.case1", 980);
            Set("fan.case2", 0);
            Set("net.adapters",
                "Ethernet|Intel(R) Ethernet Controller I225-V|2500000000\n" +
                "Wi-Fi|Intel(R) Wi-Fi 6E AX211 160MHz|1200000000\n" +
                "Ethernet 2|Realtek PCIe 2.5GbE Family Controller|2500000000");
            Set("net.down", 100, "Ethernet 2");
            Set("net.up", 10, "Ethernet 2");
        }

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
