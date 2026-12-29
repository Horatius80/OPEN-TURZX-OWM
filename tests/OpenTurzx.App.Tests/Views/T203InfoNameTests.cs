// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Tests.Mockups;
using OpenTurzx.Core.Telemetry;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T203 RED: Info header long/short model names (S22 short mode, S23 layout 4-5, S24). Real MainWindow 1140x800, off-screen.
// Cap-top and line metrics are computed from FontFamily.CapsHeight * FontSize (em metrics), not pixel ink.
[Collection("Views")]
public class T203InfoNameTests
{
    internal const string CpuName = "12th Gen Intel(R) Core(TM) i9-12900KS";
    internal const string GpuName = "NVIDIA GeForce RTX 4090 Laptop GPU";

    internal static string FullName(string kind) => kind == "cpu" ? CpuName : GpuName;

    // 150-char synthetic name: forces shrink to the 0.7x floor and then ellipsis (S23#5)
    internal static readonly string LongName =
        "Vendor Processor Series Alpha Beta Gamma Delta Epsilon Zeta Eta Theta Iota Kappa Lambda Mu Nu Xi Omicron Pi Rho Sigma Tau Upsilon Phi Chi Psi Omega 0123456789 ABCDEF";

    // S23#3: name cap top stays at the old tag spot, 120 px at 1140 wide (s = width/1140)
    internal static double Anchor(Window win) => 120.0 * win.ActualWidth / 1140.0;

    internal static (FrameworkElement Card, TextBlock Model, TextBlock Hero, TextBlock Tag) Parts(Window win, string kind)
    {
        var p = kind == "cpu" ? "Info.Cpu" : "Info.Gpu";
        var card = T072InfoLayoutTests.FindId(win, p + ".Card") ?? throw new InvalidOperationException(p + ".Card");
        var model = T072InfoLayoutTests.FindId(win, p + ".Model") as TextBlock ?? throw new InvalidOperationException(p + ".Model");
        var hero = T072InfoLayoutTests.ByTag(card, "Hero").First();
        var tag = T072InfoLayoutTests.ByTag(card, "TypeLabel").First();
        return (card, model, hero, tag);
    }

    // cap top in the coordinate space of ancestor: first baseline minus cap height
    // BaselineOffset is the LAST line's baseline for 2-line names (InfoView.xaml.cs ApplyName); line 1 = last - LineHeight
    internal static double CapTop(TextBlock t, Visual ancestor)
    {
        var last = T072InfoLayoutTests.Baseline(t, ancestor);
        var first = double.IsNaN(t.LineHeight) ? last : last - t.LineHeight;
        return first - CapsHeightEm(t) * t.FontSize;
    }

    internal static double CapsHeightEm(TextBlock t)
    {
        var tf = new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch);
        Assert.True(tf.TryGetGlyphTypeface(out var gt) && gt is not null, "no glyph typeface for " + t.FontFamily.Source);
        return gt!.CapsHeight;
    }

    // Runtime full size: InfoView.ApplyS17Metrics Reset(model, 15 * s / 0.65), s = min(cardW/264, cardH/426). XAML 16.5 is overridden.
    internal static double FullSize(FrameworkElement card)
    {
        var s = Math.Min(card.ActualWidth / 264.0, card.ActualHeight / 426.0);
        return 15.0 * s / 0.65;
    }

    internal static string? TipText(TextBlock t) => (t.ToolTip is ToolTip tt ? tt.Content : t.ToolTip) as string;

    internal static InfoViewModel Vm(Window win) =>
        (InfoViewModel)(T072InfoLayoutTests.FindId(win, "Info.Cpu.Model")!.DataContext);

    // long mode: raw names reach the VM unchanged. short mode: resolver output (shortened upstream) + ShortNames on.
    internal static Window OpenCase(UiSession ui, ThemeMode mode, bool shortMode, string? cpuName = null, string? gpuName = null)
    {
        var cpu = shortMode ? ModelNameShortener.Shorten(cpuName ?? CpuName) : cpuName ?? CpuName;
        var gpu = shortMode ? ModelNameShortener.Shorten(gpuName ?? GpuName) : gpuName ?? GpuName;
        var win = T072InfoLayoutTests.Open(ui, mode, src: new NameSource(cpu, gpu, cpuName ?? CpuName, gpuName ?? GpuName));
        if (shortMode) ui.Invoke(() => { Vm(win).ShortNames = true; T072InfoLayoutTests.Settle(win); });
        return win;
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "cpu")]
    [InlineData(ThemeMode.Light, "cpu")]
    [InlineData(ThemeMode.Dark, "gpu")]
    [InlineData(ThemeMode.Light, "gpu")]
    public void Long_MaxTwoLines_CapTopAlignsTag_NoClip(ThemeMode mode, string kind)
    {
        using var ui = new UiSession();
        var win = OpenCase(ui, mode, false);
        ui.Invoke(() =>
        {
            var (card, model, hero, _) = Parts(win, kind);
            var lineH = model.FontSize * model.FontFamily.LineSpacing;
            Assert.True(model.ActualHeight <= 2 * lineH + 1, $"{kind} name height {model.ActualHeight} > 2 lines {2 * lineH}");
            Assert.True(model.FontSize >= 0.7 * FullSize(card) - 0.01, $"{kind} name FontSize {model.FontSize} < 0.7 x {FullSize(card)}");
            Assert.Equal(TextTrimming.CharacterEllipsis, model.TextTrimming);
            // 2-line: product uses cap ratio 0.65 (InfoView.ApplyS17Metrics), font CapsHeight differs ~1.35 px at 1140x800
            Assert.Equal(Anchor(win), CapTop(model, win), 1.5);
            var mb = T072InfoLayoutTests.Box(model, card);
            Assert.True(mb.Bottom + 4 <= CapTop(hero, win), $"{kind} name.Bottom {mb.Bottom} + 4 > hero cap top {CapTop(hero, win)}");
            Assert.True(mb.Right <= card.ActualWidth + 0.5 && mb.Left >= -0.5, $"{kind} name {mb} clipped by card width {card.ActualWidth}");
        });
    }

    // S23#5: tooltip is required only where ellipsis is really applied (floor 0.7x reached, text still trimmed)
    [Theory]
    [InlineData(ThemeMode.Dark, "cpu")]
    [InlineData(ThemeMode.Light, "gpu")]
    public void Forced_Ellipsis_Tooltip_IsFullName(ThemeMode mode, string kind)
    {
        using var ui = new UiSession();
        var win = OpenCase(ui, mode, false, kind == "cpu" ? LongName : null, kind == "gpu" ? LongName : null);
        ui.Invoke(() =>
        {
            var (card, model, _, _) = Parts(win, kind);
            Assert.Equal(TextTrimming.CharacterEllipsis, model.TextTrimming);
            Assert.Equal(0.7 * FullSize(card), model.FontSize, 0.05);
            var lineH = model.FontSize * model.FontFamily.LineSpacing;
            Assert.True(model.ActualHeight <= 2 * lineH + 1, $"{kind} forced name height {model.ActualHeight} > 2 lines {2 * lineH}");
            Assert.Equal(LongName, TipText(model));
        });
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "cpu")]
    [InlineData(ThemeMode.Light, "cpu")]
    [InlineData(ThemeMode.Dark, "gpu")]
    [InlineData(ThemeMode.Light, "gpu")]
    public void Short_OneLine_CapTopAlignsTag(ThemeMode mode, string kind)
    {
        using var ui = new UiSession();
        var win = OpenCase(ui, mode, true);
        ui.Invoke(() =>
        {
            var (card, model, _, _) = Parts(win, kind);
            Assert.Equal(ModelNameShortener.Shorten(FullName(kind)), model.Text);
            var lineH = model.FontSize * model.FontFamily.LineSpacing;
            Assert.True(model.ActualHeight <= lineH + 1, $"{kind} short name height {model.ActualHeight} > 1 line {lineH}");
            Assert.True(model.FontSize >= 0.7 * FullSize(card) - 0.01, $"{kind} short FontSize {model.FontSize} < 0.7 x {FullSize(card)}");
            Assert.Equal(Anchor(win), CapTop(model, win), 1.0);
            var mb = T072InfoLayoutTests.Box(model, card);
            Assert.True(mb.Right <= card.ActualWidth + 0.5 && mb.Left >= -0.5, $"{kind} short name {mb} clipped by card width {card.ActualWidth}");
        });
    }
}

// Real-app capture for T203 long/short header. On demand: tools\test.ps1 -Screenshots (env OPENTURZX_SCREENSHOT_DIR).
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class T203InfoNameShot
{
    [Fact] public void Shot_Long_Dark() => Run(ThemeMode.Dark, false, "T203-long-dark.png");
    [Fact] public void Shot_Long_Light() => Run(ThemeMode.Light, false, "T203-long-light.png");
    [Fact] public void Shot_Short_Dark() => Run(ThemeMode.Dark, true, "T203-short-dark.png");
    [Fact] public void Shot_Short_Light() => Run(ThemeMode.Light, true, "T203-short-light.png");

    private static void Run(ThemeMode mode, bool shortMode, string file)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir), "Set OPENTURZX_SCREENSHOT_DIR.");
        Directory.CreateDirectory(dir!);
        using var ui = new UiSession();
        var win = T203InfoNameTests.OpenCase(ui, mode, shortMode);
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

// Same telemetry as SeedSource, with the CPU/GPU model names overridden.
internal sealed class NameSource : IInfoTelemetrySource
{
    private readonly SeedSource _base = new();
    private readonly string _cpu;
    private readonly string _gpu;

    private readonly string _cpuFull;
    private readonly string _gpuFull;

    // cpuFull/gpuFull = unshortened names served as "*.model.full" (tooltip source, InfoViewModel CpuTipText/GpuTipText)
    public NameSource(string cpu, string gpu, string? cpuFull = null, string? gpuFull = null)
    {
        _cpu = cpu; _gpu = gpu;
        _cpuFull = cpuFull ?? cpu; _gpuFull = gpuFull ?? gpu;
    }

    public IReadOnlyList<string> FixedDrives => _base.FixedDrives;
    public bool SafeMode => _base.SafeMode;
    public bool Fahrenheit => _base.Fahrenheit;
    public object? Get(string key, string sub = "") =>
        key == "cpu.model" ? _cpu : key == "gpu.model" ? _gpu
        : key == "cpu.model.full" ? _cpuFull : key == "gpu.model.full" ? _gpuFull
        : _base.Get(key, sub);
    public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => _base.GetHistory(key, sub, n);
}
