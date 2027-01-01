// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S17 "Disk row overflow" (docs/specs/S17-info-metrics.md). Headless: UiSession.ShowOffscreen, fake telemetry only.
// Row contract (AutomationIds, Info page SYSTEM card): Info.Sys.Card, Info.Sys.DiskRow.Label (TextBlock),
// Info.Sys.DiskRow.Icon, Info.Sys.DiskRow.Bar, Info.Sys.DiskRow.Value (TextBlock). Label text = lang key ui.info.disk.
[Collection("Views")]
public class InfoDiskRowOverflowS17Tests
{
    private const string LabelKey = "ui.info.disk";
    private const string Latin14 = "ABCDEFGHIJKLMN";
    private const string Cjk14 = "磁盘温度磁盘温度磁盘温度磁盘";
    private const double Pt9 = 9.0 * 96.0 / 72.0; // 9 pt floor in DIP
    private const double MinBar = 20.0;
    private const double NormalBar = 60.0;
    private const double MarginLo = 6.0;
    private const double MarginHi = 14.0;

    private static readonly string[] Packs = { "en", "cs", "sk", "de", "fr", "hu", "zh-Hans", "zh-Hant", "ja", "ko", "it", "pl", "ua" };
    private static readonly string[] Synthetic = { "synthetic-latin14", "synthetic-cjk14" };
    private static readonly string[] Values = { "--", "8°", "88°", "100°", "-5°" };
    private static readonly int[] DiskCounts = { 0, 1, 3, 4 }; // 4 = max theme slots (InfoViewModel MaxRings)
    private static readonly string[] Drives = { "C", "D", "X", "E" };

    // T72: one STA session for the whole class (thread start per case was pure overhead); Measure closes its window.
    private static readonly Lazy<UiSession> SharedUi = new(() => new UiSession());

    private sealed record Shot(int W, int H, byte[] Px);

    private sealed record Pack(string Setting, string Dir, string? Expected, string? Synthetic);

    private sealed record Geo(
        string LabelText,
        string ValueText,
        double LabelFont,
        Rect Card,
        Rect? LabelInk,
        Rect? IconInk,
        Rect? Bar,
        Rect? ValueInk,
        Rect? ValueBox);

    public static IEnumerable<object[]> LabelValueDisks() =>
        from label in Packs.Concat(Synthetic)
        from value in Values
        from disks in DiskCounts
        select new object[] { label, value, disks };

    [Fact]
    public void EveryLangPack_HasDiskRowLabelKey()
    {
        var files = Directory.GetFiles(LangDir(), "*.json");
        Assert.Equal(Packs.Length, files.Length);
        foreach (var f in files)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(f));
            Assert.True(doc.RootElement.TryGetProperty(LabelKey, out var v) && v.ValueKind == JsonValueKind.String,
                $"{Path.GetFileName(f)} lacks key {LabelKey}");
            Assert.False(string.IsNullOrWhiteSpace(v.GetString()));
        }
    }

    [Theory]
    [MemberData(nameof(LabelValueDisks))]
    public void DiskRow_NoOverlap_BarFloor_Margins_ValueInCard_LabelFontFloor(string caseId, string value, int disks)
    {
        Assert.Equal(14, Cjk14.Length);
        Assert.Equal(14, Latin14.Length);
        var ui = SharedUi.Value;
        var tmp = caseId.StartsWith("synthetic-", StringComparison.Ordinal) ? Directory.CreateTempSubdirectory("ares-s17-") : null;
        try
        {
            var pack = ResolvePack(caseId, tmp);
            var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = pack.Dir, Setting = pack.Setting });
            var g = Measure(ui, loc, Drives.Take(disks).ToArray(), TempOf(value));

            if (pack.Expected is not null) Assert.Equal(pack.Expected, g.LabelText);
            else Assert.StartsWith(pack.Synthetic!.Substring(0, 1), g.LabelText, StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(g.ValueText), "value text empty");

            Assert.True(g.LabelInk is not null, "no label ink");
            Assert.True(g.IconInk is not null, "no icon ink");
            Assert.True(g.ValueInk is not null, "no value ink");
            Assert.True(g.Bar is not null, "no bar rect");
            Assert.True(g.ValueBox is not null, "no value box");

            var parts = new (string Name, Rect R)[] { ("label", g.LabelInk!.Value), ("icon", g.IconInk!.Value), ("bar", g.Bar!.Value), ("value", g.ValueInk!.Value) };
            for (var i = 0; i < parts.Length; i++)
            for (var j = i + 1; j < parts.Length; j++)
                Assert.False(Overlaps(parts[i].R, parts[j].R), $"{parts[i].Name} {parts[i].R} overlaps {parts[j].Name} {parts[j].R}");

            Assert.True(g.Bar!.Value.Width >= MinBar, $"bar width {g.Bar.Value.Width} < {MinBar}");
            if (pack.Expected is not null)
                Assert.True(g.Bar.Value.Width >= NormalBar, $"normal label bar width {g.Bar.Value.Width} < {NormalBar}");

            var left = g.LabelInk!.Value.Left - g.Card.Left;
            var right = g.Card.Right - g.ValueBox!.Value.Right;
            Assert.InRange(left, MarginLo - 1, MarginHi + 1);
            Assert.InRange(right, MarginLo - 1, MarginHi + 1);
            Assert.True(Math.Abs(left - right) <= 1.0, $"margins differ: left {left} right {right}");

            Assert.True(g.ValueInk!.Value.Right <= g.Card.Right, "value ink right edge outside card");
            Assert.True(g.ValueBox!.Value.Right <= g.Card.Right, "value box right edge outside card");
            Assert.True(g.ValueInk!.Value.Left >= g.Card.Left, "value ink left edge outside card");
            Assert.True(g.LabelInk!.Value.Left >= g.Card.Left + MarginLo, "label left of card left + 6");

            Assert.True(g.LabelFont >= Pt9 - 0.01, $"label font {g.LabelFont} DIP < 9 pt floor {Pt9}");
        }
        finally
        {
            tmp?.Delete(true);
        }
    }

    // Layout must be a fixed point: a second pass changes no child FontSize / bar width and leaves nothing invalid.
    [Theory]
    [InlineData("ko", 88)]
    [InlineData("de", 100)]
    [InlineData("synthetic-cjk14", 88)]
    public void DiskRow_SecondLayoutPass_IsIdempotent(string caseId, int value)
    {
        var ui = SharedUi.Value;
        var tmp = caseId.StartsWith("synthetic-", StringComparison.Ordinal) ? Directory.CreateTempSubdirectory("ares-s17-") : null;
        try
        {
            var pack = ResolvePack(caseId, tmp);
            var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = pack.Dir, Setting = pack.Setting });
            Measure(ui, loc, Drives, value, (root, window) =>
            {
                var panel = (Panel)Req<TextBlock>(root, "Info.Sys.DiskRow.Label").Parent;
                double[] Snap() => new[]
                {
                    Req<TextBlock>(root, "Info.Sys.DiskRow.Label").FontSize, Req<TextBlock>(root, "Info.Sys.DiskRow.Value").FontSize,
                    Req<TextBlock>(root, "Info.Sys.DiskRow.Icon").FontSize, Req<FrameworkElement>(root, "Info.Sys.DiskRow.Bar").ActualWidth,
                };
                var first = Snap();
                window.UpdateLayout();
                Assert.True(panel.IsMeasureValid && panel.IsArrangeValid, "panel invalid after settled layout");
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                Assert.Equal(first, Snap());
                Assert.True(panel.IsMeasureValid && panel.IsArrangeValid, "panel re-invalidated by second pass");
            });
        }
        finally
        {
            tmp?.Delete(true);
        }
    }

    [Fact]
    public void DiskCount_0_1_3_Max_RowGeometryIdentical()
    {
        var ui = SharedUi.Value;
        var loc = EnLoc();
        var baseline = Measure(ui, loc, Array.Empty<string>(), 88);
        foreach (var n in new[] { 1, 3, 4 })
        {
            var g = Measure(ui, loc, Drives.Take(n).ToArray(), 88);
            AssertSame($"label ink (disks {n})", baseline.LabelInk, g.LabelInk);
            AssertSame($"icon ink (disks {n})", baseline.IconInk, g.IconInk);
            AssertSame($"bar (disks {n})", baseline.Bar, g.Bar);
            AssertSame($"value box (disks {n})", baseline.ValueBox, g.ValueBox);
        }
    }

    [Fact]
    public void ValueChange_DoesNotMoveLabelOrBar()
    {
        var ui = SharedUi.Value;
        var loc = EnLoc();
        var a = Measure(ui, loc, Drives.Take(3).ToArray(), TempOf("--"));
        var b = Measure(ui, loc, Drives.Take(3).ToArray(), TempOf("100°"));
        AssertSame("label ink", a.LabelInk, b.LabelInk);
        AssertSame("icon ink", a.IconInk, b.IconInk);
        AssertSame("bar", a.Bar, b.Bar);
    }

    [Fact]
    public void LanguageRoundTrip_En_De_Ja_En_GeometryIdentical()
    {
        var ui = SharedUi.Value;
        var first = Measure(ui, PackLoc("en"), Drives.Take(3).ToArray(), 88);
        _ = Measure(ui, PackLoc("de"), Drives.Take(3).ToArray(), 88);
        _ = Measure(ui, PackLoc("ja"), Drives.Take(3).ToArray(), 88);
        var last = Measure(ui, PackLoc("en"), Drives.Take(3).ToArray(), 88);
        Assert.Equal(first.LabelText, last.LabelText);
        AssertSame("label ink", first.LabelInk, last.LabelInk);
        AssertSame("icon ink", first.IconInk, last.IconInk);
        AssertSame("bar", first.Bar, last.Bar);
        AssertSame("value box", first.ValueBox, last.ValueBox);
        AssertSame("value ink", first.ValueInk, last.ValueInk);
    }

    // ---- helpers ----

    private static string LangDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return Path.Combine(d!.FullName, "lang");
    }

    private static string PackLabel(string tag)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(LangDir(), tag + ".json")));
        Assert.True(doc.RootElement.TryGetProperty(LabelKey, out var v) && v.ValueKind == JsonValueKind.String,
            $"lang/{tag}.json lacks key {LabelKey}");
        return v.GetString()!;
    }

    private static Pack ResolvePack(string caseId, DirectoryInfo? tmp)
    {
        if (tmp is null) return new Pack(caseId, LangDir(), PackLabel(caseId), null);
        var synthetic = caseId == "synthetic-cjk14" ? Cjk14 : Latin14;
        var en = JsonNode.Parse(File.ReadAllText(Path.Combine(LangDir(), "en.json")))!.AsObject();
        en[LabelKey] = synthetic;
        File.WriteAllText(Path.Combine(tmp.FullName, "en.json"), en.ToJsonString());
        return new Pack("en", tmp.FullName, null, synthetic);
    }

    private static OpenTurzx.Core.Localization.LocalizationService PackLoc(string tag)
    {
        var p = new Pack(tag, LangDir(), PackLabel(tag), null);
        return new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = p.Dir, Setting = p.Setting });
    }

    private static OpenTurzx.Core.Localization.LocalizationService EnLoc() => PackLoc("en");

    private static int? TempOf(string v) => v == "--" ? null : int.Parse(v.TrimEnd('°'), System.Globalization.CultureInfo.InvariantCulture);

    private static Geo Measure(UiSession ui, OpenTurzx.Core.Localization.LocalizationService loc, string[] drives, int? temp, Action<FrameworkElement, Window>? probe = null)
    {
        InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var devices = new FakeDeviceSource(new[] { new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0) });
        var list = new DeviceListViewModel(devices, dialogs);
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary(), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var src = new DiskSrc(drives, temp);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            w.AttachInfo(src, new NoTick());
            return w;
        });
        ui.Invoke(() => { list.Select(0); window.UpdateLayout(); return true; });
        return ui.Invoke(() =>
        {
            try
            {
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var w = (int)Math.Ceiling(root.ActualWidth);
            var h = (int)Math.Ceiling(root.ActualHeight);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var px = new byte[w * h * 4];
            rtb.CopyPixels(px, w * 4, 0);
            var shot = new Shot(w, h, px);
            var card = Req<FrameworkElement>(root, "Info.Sys.Card");
            var label = Req<TextBlock>(root, "Info.Sys.DiskRow.Label");
            var icon = Req<FrameworkElement>(root, "Info.Sys.DiskRow.Icon");
            var bar = Req<FrameworkElement>(root, "Info.Sys.DiskRow.Bar");
            var value = Req<TextBlock>(root, "Info.Sys.DiskRow.Value");
            var labelBox = Bounds(label, window);
            var valueBox = Bounds(value, window);
            probe?.Invoke(root, window);
            return new Geo(
                label.Text ?? string.Empty,
                value.Text ?? string.Empty,
                label.FontSize,
                Bounds(card, window),
                Ink(shot, labelBox),
                Ink(shot, Bounds(icon, window)),
                Bounds(bar, window),
                Ink(shot, valueBox),
                valueBox);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void AssertSame(string what, Rect? a, Rect? b)
    {
        Assert.True(a is not null && b is not null, $"{what}: missing rect");
        Assert.True(Math.Abs(a!.Value.Left - b!.Value.Left) <= 0.5 && Math.Abs(a.Value.Top - b.Value.Top) <= 0.5
            && Math.Abs(a.Value.Width - b.Value.Width) <= 0.5 && Math.Abs(a.Value.Height - b.Value.Height) <= 0.5,
            $"{what} differs: {a.Value} vs {b.Value}");
    }

    private static bool Overlaps(Rect a, Rect b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            yield return c;
            foreach (var x in Walk(c)) yield return x;
        }
    }

    private static T? Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Walk(root).OfType<T>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    private static T Req<T>(DependencyObject root, string id) where T : FrameworkElement
    {
        var e = Find<T>(root, id);
        Assert.True(e is not null, $"missing AutomationId '{id}' (S17 disk row contract)");
        return e!;
    }

    private static Rect Bounds(FrameworkElement e, Window w) =>
        e.TransformToAncestor((Visual)w.Content).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    // Ink bounding box of light pixels (all channels > 225) inside r; null when none.
    private static Rect? Ink(Shot s, Rect r)
    {
        int x0 = Math.Max(0, (int)Math.Floor(r.Left)), x1 = Math.Min(s.W - 1, (int)Math.Ceiling(r.Right) - 1);
        int y0 = Math.Max(0, (int)Math.Floor(r.Top)), y1 = Math.Min(s.H - 1, (int)Math.Ceiling(r.Bottom) - 1);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                var o = ((y * s.W) + x) * 4;
                if (s.Px[o] > 225 && s.Px[o + 1] > 225 && s.Px[o + 2] > 225)
                {
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            }
        }

        return maxX < 0 ? null : new Rect(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    // Telemetry fake: fixed drive letters, one disk temperature (null = "--"), fixed CPU/GPU/RAM values.
    private sealed class DiskSrc : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _o;

        public DiskSrc(string[] drives, int? temp)
        {
            FixedDrives = drives;
            _o = new Dictionary<string, object?>
            {
                ["cpu.model|"] = "AMD Ryzen 7 7700", ["cpu.load|"] = 47, ["cpu.temp|"] = 47, ["cpu.clock|"] = 4136, ["cpu.fan|"] = 1161,
                ["gpu.model|"] = "NVIDIA GeForce RTX 4080 SUPER", ["gpu.load|"] = 12, ["gpu.temp|"] = 31, ["gpu.clock|"] = 2595, ["gpu.fan|"] = 1301,
                ["ram.total|"] = 63122, ["ram.total.gb|"] = 64, ["ram.load|"] = 40, ["ram.free|"] = 37687, ["ram.used|"] = 25435,
                ["net.up|"] = 4, ["net.down|"] = 10,
                ["disk.volume.used|C"] = 46, ["disk.volume.used|D"] = 52, ["disk.volume.used|X"] = 76,
                ["disk.temp|1"] = temp, ["disk.activity|1"] = 5,
            };
        }

        public IReadOnlyList<string> FixedDrives { get; }
        public bool SafeMode => false;
        public bool Fahrenheit => false;
        public object? Get(string key, string sub = "") => _o.TryGetValue(key + "|" + sub, out var o) ? o : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) =>
            Enumerable.Range(0, 60).Select(i => (object?)(1.0 + ((i % 5) * 0.3))).ToArray();
    }
}
