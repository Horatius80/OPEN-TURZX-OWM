// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S25b layout contract (docs/specs/S25-sysinfo-page.md, section "S25b USER CHANGE 2026-11-19": layout A, bar UNDER each metric row,
// thicker rounded bars in Info.Track). RED on purpose: today SysInfoView has CPU/GPU/RAM left and STORAGE/NET right, no bars,
// one value TextBlock per row, and its first card starts at y=88.
// Contract tags the GREEN implementation must use (same convention as StripTitle): TextBlock Tag="Number" and Tag="Unit";
// bar track Border Tag="Bar" (Height 6, CornerRadius >= 4, Background Info.Track); fill Border Tag="BarFill" inside the track.
// S25b USER PICK 2026-11-19 (spec "USER PICK 2026-11-19: bar 6"): bar 6, row pitch 32, FINAL ORDER left CPU/GPU/FANS, right RAM/STORAGE/NETWORK.
// Off-screen 1140x800 MainWindow (UiSession.ShowOffscreen). Pixels come from RenderTargetBitmap only. No input APIs, no screen capture.
[Collection("Views")]
public class S25bSysInfoLayoutTests
{
    private const string CpuId = "SysInfo.Card.Cpu";
    private const string GpuId = "SysInfo.Card.Gpu";
    private const string RamId = "SysInfo.Card.Ram";
    private const string StorageId = "SysInfo.Card.Storage";
    private const string NetId = "SysInfo.Card.Net";
    private const string NumberTag = "Number";
    private const string UnitTag = "Unit";
    private const string BarTag = "Bar";
    private const string BarFillTag = "BarFill";

    // S25c v2: each column picks one pitch in [22, 32]; the bar is 6 px from pitch 27 up, 4 px below.
    private static double PitchOf(Window window, string cardId)
    {
        var tag = Descendants<FrameworkElement>(window)
            .Select(x => x.Tag as string ?? System.Windows.Automation.AutomationProperties.GetItemStatus(x))
            .First(t => t is not null && t.StartsWith("density:L", StringComparison.Ordinal))!;
        var parts = tag["density:L".Length..].Split("/R");
        var left = cardId is CpuId or GpuId or FansId;
        var pitch = double.Parse(parts[left ? 0 : 1], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(pitch, 22, 32);
        return pitch;
    }

    private static double BarHeightFor(double pitch) => pitch >= 27 ? 6 : 4;

    private static double GroupGapFor(double pitch) => pitch >= 28 ? 8 : pitch >= 24 ? 6 : 4;

    private static double LineFor(double pitch) => Math.Min(pitch >= 26 ? 22 : pitch >= 24 ? 20 : 18, pitch - BarHeightFor(pitch));

    // Free space above and below the centred bar: pitch - text line - bar, halved (S25c: line 22 px at font 15).
    private static double BarMarginFor(double pitch)
    {
        var line = Math.Min(pitch >= 26 ? 22 : pitch >= 24 ? 20 : 18, pitch - BarHeightFor(pitch));
        return (pitch - line - BarHeightFor(pitch)) / 2;
    }

    private const double FractionPxTolerance = 2;

    private static readonly (string Id, string GroupKey)[] CardGroups =
    {
        (CpuId, "sysinfo.group.cpu"),
        (GpuId, "sysinfo.group.gpu"),
        (RamId, "sysinfo.group.ram"),
        (StorageId, "sysinfo.group.storage"),
        (NetId, "sysinfo.group.network"),
    };

    // ---- 1. Card order ----

    [Theory]
    [InlineData("Light", ThemeMode.Light)]
    [InlineData("Dark", ThemeMode.Dark)]
    public void Order_LeftCpuGpuFans_RightRamStorageNetwork(string theme, ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), mode);

        var cpu = ui.Invoke(() => CardRect(window, CpuId));
        var gpu = ui.Invoke(() => CardRect(window, GpuId));
        var fans = ui.Invoke(() => CardRect(window, FansId));
        var ram = ui.Invoke(() => CardRect(window, RamId));
        var storage = ui.Invoke(() => CardRect(window, StorageId));
        var net = ui.Invoke(() => CardRect(window, NetId));

        Assert.True(Math.Abs(cpu.X - gpu.X) < 1 && Math.Abs(gpu.X - fans.X) < 1,
            $"[{theme}] CPU, GPU and FANS must share the left column (x {cpu.X:F0}/{gpu.X:F0}/{fans.X:F0}).");
        Assert.True(Math.Abs(ram.X - storage.X) < 1 && Math.Abs(storage.X - net.X) < 1 && ram.X > cpu.X + cpu.Width / 2,
            $"[{theme}] RAM, STORAGE and NETWORK must share the right column (x {ram.X:F0}/{storage.X:F0}/{net.X:F0}).");
        Assert.True(cpu.Y < gpu.Y && gpu.Y < fans.Y,
            $"[{theme}] Left column top-to-bottom must be CPU, GPU, FANS (y {cpu.Y:F0}/{gpu.Y:F0}/{fans.Y:F0}).");
        Assert.True(ram.Y < storage.Y && storage.Y < net.Y,
            $"[{theme}] Right column top-to-bottom must be RAM, STORAGE, NETWORK (y {ram.Y:F0}/{storage.Y:F0}/{net.Y:F0}).");
        Assert.True(Math.Abs(cpu.Y - ram.Y) < 1, $"[{theme}] Both columns must start at the same top edge (y {cpu.Y:F0}/{ram.Y:F0}).");
    }

    // ---- 1b. Strip + bar fill colours (S25b USER 2026-11-19 after v3, spec "Card colours = Info page") ----
    // CPU/GPU/RAM = Info.HdrCpu / Info.HdrGpu / Info.HdrRam (InfoView.xaml); STORAGE/NETWORK/FANS = Info.HdrSys. Light and dark.
    private static readonly (string Id, string Token)[] CardHueTokens =
    {
        (CpuId, "Info.HdrCpu"),
        (GpuId, "Info.HdrGpu"),
        (RamId, "Info.HdrRam"),
        (StorageId, "Info.HdrSys"),
        (NetId, "Info.HdrSys"),
        (FansId, "Info.HdrSys"),
    };

    [Theory]
    [InlineData("Light", ThemeMode.Light)]
    [InlineData("Dark", ThemeMode.Dark)]
    public void CardStripAndBarFill_UseInfoPageHue_PerCard(string theme, ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), mode);

        foreach (var (cardId, token) in CardHueTokens)
        {
            var expected = ThemeColor(theme, token);
            var (stripColor, fillColors) = ui.Invoke(() =>
            {
                var strip = StripOf(window, cardId);
                var fills = Descendants<Border>(CardOf(window, cardId))
                    .Where(b => (b.Tag as string) == BarFillTag)
                    .Select(b => BrushColor(b.Background)).ToList();
                return (BrushColor(strip.Background), fills);
            });
            Assert.True(ColorsEqual(stripColor, expected, 2),
                $"[{theme}] {cardId} strip must use {token} #{Hex(expected)}; got #{Hex(stripColor)}.");
            Assert.True(fillColors.Count > 0, $"[{theme}] {cardId} needs at least one BarFill to check its hue.");
            for (int i = 0; i < fillColors.Count; i++)
            {
                Assert.True(ColorsEqual(fillColors[i], expected, 2),
                    $"[{theme}] {cardId} bar {i} fill must use {token} #{Hex(expected)} (card hue); got #{Hex(fillColors[i])}.");
            }
        }
    }

    private static Color BrushColor(Brush? brush) => (brush as SolidColorBrush)?.Color ?? Colors.Transparent;

    // ---- 2. Bars under every Fraction row ----

    [Theory]
    [InlineData("Light", ThemeMode.Light)]
    [InlineData("Dark", ThemeMode.Dark)]
    public void EveryFractionRow_HasBarUnderItsLine_Height8_TrackBrush_FillMatchesFraction(string theme, ThemeMode mode)
    {
        using var ui = new UiSession();
        var src = FullSet();
        var expected = ExpectedFractions(src);
        Assert.True(expected.Values.Sum(v => v.Length) >= 3, "Oracle sanity: FullSet must yield at least 3 Fraction rows.");

        var window = ShowPage(ui, src, mode);
        var trackColor = ThemeColor(theme, "SysInfo.Track");

        foreach (var (cardId, _) in CardGroups)
        {
            var fractions = expected[cardId];
            var bars = ui.Invoke(() => ProbeBars(window, cardId));
            var barHeight = BarHeightFor(ui.Invoke(() => PitchOf(window, cardId)));
            Assert.True(bars.Count == fractions.Length,
                $"[{theme}] {cardId}: expected {fractions.Length} bar(s), one per Fraction row; found {bars.Count}.");

            for (int i = 0; i < bars.Count; i++)
            {
                var b = bars[i];
                Assert.True(!b.InlineWithValue, $"[{theme}] {cardId} bar {i} must sit UNDER its label/value line, not inline with it.");
                Assert.True(b.NumberBottomAbove is not null, $"[{theme}] {cardId} bar {i} needs a value line above it.");
                Assert.True(Math.Abs(b.Height - barHeight) <= 0.5, $"[{theme}] {cardId} bar {i} height must be {barHeight} px (was {b.Height:F1}).");
                Assert.True(b.Radius >= 4, $"[{theme}] {cardId} bar {i} must be rounded (CornerRadius >= 4; was {b.Radius:F1}).");
                Assert.True(ColorsEqual(b.Track, trackColor, 2),
                    $"[{theme}] {cardId} bar {i} track must use SysInfo.Track #{Hex(trackColor)}; got #{Hex(b.Track)}.");
                Assert.True(b.FillWidth is not null, $"[{theme}] {cardId} bar {i} needs a BarFill child inside the track.");

                var expectedFill = fractions[i] * b.TrackWidth;
                Assert.True(Math.Abs(b.FillWidth!.Value - expectedFill) <= FractionPxTolerance,
                    $"[{theme}] {cardId} bar {i}: fill {b.FillWidth.Value:F1} px, expected {expectedFill:F1} px (fraction {fractions[i]:F3} x track {b.TrackWidth:F1}).");
            }
        }
    }

    // ---- 3. Fixed value column ----

    [Theory]
    [InlineData("Light", ThemeMode.Light)]
    [InlineData("Dark", ThemeMode.Dark)]
    public void ValueColumn_NumbersShareRightEdge_UnitsShareLeftEdge_PerCard(string theme, ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), mode);
        int totalNumbers = 0;
        int totalUnits = 0;

        foreach (var (cardId, _) in CardGroups)
        {
            var (numbers, units) = ui.Invoke(() =>
            {
                var card = FindVisual(window, cardId);
                Assert.True(card is not null, $"{cardId} must exist on the MainWindow SysInfo page.");
                var texts = Descendants<TextBlock>(card!).ToList();
                var nums = texts.Where(t => (t.Tag as string) == NumberTag).Select(t => RectIn(window, t)).ToList();
                var uns = texts.Where(t => (t.Tag as string) == UnitTag && !string.IsNullOrEmpty(t.Text)).Select(t => RectIn(window, t)).ToList();
                return (nums, uns);
            });

            totalNumbers += numbers.Count;
            totalUnits += units.Count;
            if (numbers.Count >= 2)
            {
                var spread = numbers.Max(r => r.Right) - numbers.Min(r => r.Right);
                Assert.True(spread <= 1, $"[{theme}] {cardId}: Number right edges must align within 1 px (spread {spread:F1}).");
            }
            if (units.Count >= 2)
            {
                var spread = units.Max(r => r.Left) - units.Min(r => r.Left);
                Assert.True(spread <= 1, $"[{theme}] {cardId}: Unit left edges must align within 1 px (spread {spread:F1}).");
            }
        }

        Assert.True(totalNumbers >= 5, $"[{theme}] Oracle sanity: FullSet must render at least 5 Number cells; found {totalNumbers}.");
        Assert.True(totalUnits >= 3, $"[{theme}] Oracle sanity: FullSet must render at least 3 non-empty Unit cells; found {totalUnits}.");
    }

    // ---- 4. Page top (S25b USER 2026-11-19 review of f254af5 shot: cards top y64; supersedes y88) ----

    [Theory]
    [InlineData("Light", ThemeMode.Light)]
    [InlineData("Dark", ThemeMode.Dark)]
    public void FirstCard_TopAt64pxFromWindowTop(string theme, ThemeMode mode)
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), mode);

        var top = ui.Invoke(() => CardRect(window, CpuId).Y);
        Assert.True(Math.Abs(top - 64) <= 1, $"[{theme}] First card top must be 64 px +-1 from window top (was {top:F1}).");
    }

    // ---- 4b. Track tokens (S25b USER 2026-11-19 review): light track = D6D6D6, dark track unchanged 3A3A3A ----

    [Fact]
    public void BarTrackTokens_LightIsD6D6D6_DarkStays3A3A3A()
    {
        var light = ThemeColor("Light", "SysInfo.Track");
        var dark = ThemeColor("Dark", "SysInfo.Track");
        Assert.Equal("D6D6D6", Hex(light));
        Assert.Equal("3A3A3A", Hex(dark));
    }

    // ---- 4c. Uniform vertical rhythm in EVERY card (S25b USER 2026-11-19 review of f254af5 shot) ----
    // Supersedes the mockup-A storage block margins (Margin 0,3,0,4; gap ~7 / pitch >= 27): now one pitch per column (S25c v2),
    // plus ONE fixed extra group gap before each disk / adapter block start (the first block of a card is not preceded by a group gap).
    // Gap value is not fixed by the spec; the test only requires it to be identical in Storage and Network and > 1 px.
    // Card gap: identical between all vertically adjacent cards.
    private const double UniformTol = 1;

    [Fact]
    public void AllCards_UniformLinePitchPerColumn_GroupGapOnlyAtBlockStarts_SameInStorageAndNetwork()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, ShotFixture(), ThemeMode.Light, cs: true);
        string[] cards = { CpuId, GpuId, FansId, RamId, StorageId, NetId };

        // user decision 2027-01-01: RAM keeps the group gap between list and usage row, disk blocks sit gap/2 apart.
        var storageBlocks = 0;
        var netBlocks = 0;
        foreach (var id in cards)
        {
            var lines = ui.Invoke(() => TextLines(window, id));
            var columnPitch = ui.Invoke(() => PitchOf(window, id));
            Assert.True(lines.Count >= 2, $"{id} needs at least 2 text lines; found {lines.Count}.");
            for (int i = 1; i < lines.Count; i++)
            {
                var delta = lines[i].Top - lines[i - 1].Top;
                var gap = GroupGapFor(columnPitch);
                if (id == RamId && i == 1)
                {
                    // Single module line, then the usage row.
                    var expected = columnPitch + gap + 1;
                    Assert.True(Math.Abs(delta - expected) <= UniformTol,
                        $"{id} usage row below the module list must be {expected} px +-1 under the module line; was {delta:F1}.");
                    continue;
                }
                if (IsBlockStart(id, lines[i].Texts))
                {
                    var expected = id == StorageId ? LineFor(columnPitch) + gap / 2 : columnPitch + gap + 1;
                    Assert.True(Math.Abs(delta - expected) <= UniformTol,
                        $"{id} block start (line {i}, \"{lines[i].Texts[0]}\") must be {expected} px +-1 below the previous line; delta {delta:F1}.");
                    if (id == StorageId) storageBlocks++; else netBlocks++;
                }
                else
                {
                    Assert.True(Math.Abs(delta - columnPitch) <= UniformTol,
                        $"{id} line {i} (\"{lines[i].Texts[0]}\") pitch must be {columnPitch} px +-1 (bar or no bar); was {delta:F1}.");
                }
            }
        }

        Assert.Equal(2, storageBlocks);
        Assert.Equal(1, netBlocks);
    }

    // user decision 2027-01-01: modules one text line + half the group gap apart (26 px at pitch 28), usage row clearly below.
    [Fact]
    public void RamCard_FourDifferentModules_TighterModulePitch_WiderGapUnderList()
    {
        using var ui = new UiSession();
        var src = ShotFixture();
        src.Set("ram.modules", string.Join("\n",
            "G.SKILL 16 GB DDR5 6000", "Kingston 16 GB DDR5 5600", "Corsair 8 GB DDR5 5200", "Crucial 8 GB DDR5 4800"));
        var window = ShowPage(ui, src, ThemeMode.Light, cs: true);

        var (pitch, modules, usageTop) = ui.Invoke(() =>
        {
            var card = CardOf(window, RamId);
            var names = Descendants<TextBlock>(card).Where(t => t.Text.Contains(" DDR5 ", StringComparison.Ordinal))
                .Select(t => RectIn(window, t)).OrderBy(r => r.Top).ToList();
            var number = Descendants<TextBlock>(card).First(t => (t.Tag as string) == NumberTag);
            return (PitchOf(window, RamId), names, RectIn(window, (FrameworkElement)VisualTreeHelper.GetParent(number)).Top);
        });

        Assert.Equal(4, modules.Count);
        var gap = GroupGapFor(pitch);
        for (int i = 1; i < modules.Count; i++)
        {
            var delta = modules[i].Top - modules[i - 1].Top;
            var expected = LineFor(pitch) + gap / 2;
            Assert.True(Math.Abs(delta - expected) <= 0.5,
                $"Module pitch must be {expected} px at row pitch {pitch}; was {delta:F1}.");
        }

        var below = usageTop - modules[^1].Bottom;
        var expectedBelow = pitch - LineFor(pitch) + gap + 1;
        Assert.True(Math.Abs(below - expectedBelow) <= 0.5,
            $"Gap under the module list must be {expectedBelow} px at row pitch {pitch}; was {below:F1}.");
    }

    [Fact]
    public void AllCards_CardGapIdenticalBetweenAdjacentCards()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, ShotFixture(), ThemeMode.Light, cs: true);

        var gaps = ui.Invoke(() => new[]
        {
            CardRect(window, GpuId).Top - CardRect(window, CpuId).Bottom,
            CardRect(window, FansId).Top - CardRect(window, GpuId).Bottom,
            CardRect(window, StorageId).Top - CardRect(window, RamId).Bottom,
            CardRect(window, NetId).Top - CardRect(window, StorageId).Bottom,
        });

        Assert.True(gaps[0] > 1, $"Card gap must be positive; CPU->GPU was {gaps[0]:F1}.");
        for (int i = 1; i < gaps.Length; i++)
        {
            Assert.True(Math.Abs(gaps[i] - gaps[0]) <= UniformTol,
                $"Card gap must be identical between all vertically adjacent cards; gaps: {string.Join(", ", gaps.Select(g => g.ToString("F1")))}.");
        }
    }

    // Text lines of one card below its header strip: TextBlock tops clustered (Number/Unit/label of one line share a line top).
    private static List<(double Top, List<string> Texts)> TextLines(Window window, string cardId)
    {
        var card = CardOf(window, cardId);
        var stripBottom = RectIn(window, StripOf(window, cardId)).Bottom;
        var items = Descendants<TextBlock>(card)
            .Where(t => !string.IsNullOrWhiteSpace(t.Text) && t.ActualHeight > 0)
            .Select(t => (Rect: RectIn(window, t), Text: t.Text!))
            .Where(x => x.Rect.Top >= stripBottom - 0.5)
            .OrderBy(x => x.Rect.Top)
            .ToList();

        var lines = new List<(double Top, List<string> Texts)>();
        foreach (var it in items)
        {
            if (lines.Count == 0 || it.Rect.Top - lines[^1].Top > 8)
            {
                lines.Add((it.Rect.Top, new List<string> { it.Text }));
            }
            else
            {
                lines[^1].Texts.Add(it.Text);
            }
        }
        return lines;
    }

    private static bool IsBlockStart(string cardId, List<string> lineTexts) => cardId switch
    {
        StorageId => lineTexts.Any(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Z]: ")),
        NetId => lineTexts.Any(t => t.Contains('·')),
        _ => false,
    };

    // Shot fixture (f254af5 review): 3 fixed disks, 2 adapters, 6 fans (CPU FAN, GPU FAN, CPU OPT, PUMPA, CASE 1, CASE 2).
    private static FakeSysInfoSource ShotFixture()
    {
        var src = FullSet();
        src.Drives.Add("D");
        src.Set("disk.info", "WD_BLACK SN850X 4000GB|NVMe|4000787030016|2", "D");
        src.Set("disk.volume.used", 38, "D");
        src.Set("disk.temp", 39, "2");
        src.Drives.Add("E");
        src.Set("disk.info", "Crucial MX500 500GB|SATA|500107862016|3", "E");
        src.Set("disk.volume.used", 72, "E");
        src.Set("disk.temp", 35, "3");
        src.Set("cpu.fan", 1180);
        src.Set("gpu.fan", 1100);
        src.Set("fan.cpuopt", 1250);
        src.Set("fan.pump", 2650);
        src.Set("fan.case1", 820);
        src.Set("fan.case2", 815);
        return src;
    }

    // ---- 5. Light track contrast ----

    [Fact]
    public void LightTheme_BarTrack_ContrastVsCardBody_AtLeast1_3()
    {
        var track = ThemeColor("Light", "SysInfo.Track");
        var body = ThemeColor("Light", "Info.Body");
        var tokenRatio = Contrast(track, body);
        Assert.True(tokenRatio >= 1.3,
            $"Light SysInfo.Track #{Hex(track)} vs Info.Body #{Hex(body)}: contrast {tokenRatio:F2} must be >= 1.3 (track visible on light card).");

        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light);
        var (trackPx, bodyPx) = ui.Invoke(() =>
        {
            var root = (FrameworkElement)window.Content;
            var card = FindVisual(window, CpuId) as FrameworkElement;
            Assert.True(card is not null, $"{CpuId} must exist on the MainWindow SysInfo page.");
            var bar = Descendants<Border>(card!).FirstOrDefault(b => (b.Tag as string) == BarTag);
            Assert.True(bar is not null, "Light page needs a Bar-tagged track in the CPU card (S25b).");
            var fill = Descendants<Border>(bar!).FirstOrDefault(b => (b.Tag as string) == BarFillTag);
            Assert.True(fill is not null && fill!.ActualWidth < bar!.ActualWidth - 3,
                "CPU bar must leave free track at its right end so the track colour can be sampled.");

            var tp = bar!.TransformToAncestor(root).Transform(new Point(bar.ActualWidth - 2, bar.ActualHeight / 2));
            var bp = card!.TransformToAncestor(root).Transform(new Point(card.ActualWidth - 6, card.ActualHeight - 6));
            return (PixelAt(root, tp), PixelAt(root, bp));
        });

        var pixelRatio = Contrast(trackPx, bodyPx);
        Assert.True(pixelRatio >= 1.3,
            $"Rendered bar track #{Hex(trackPx)} vs card body #{Hex(bodyPx)}: contrast {pixelRatio:F2} must be >= 1.3.");
    }

    // ---- Page host (MainWindow 1140x800, SysInfo rail page, both themes) ----

    // ---- 4. S25b user correction (cs): storage literal "C: <model>" + "<free> zbývá", no placeholder leaks ----

    [Fact]
    public void Storage_ShowsLiteralModelLine_AndNamedFreeSpaceLine_NoPlaceholderLeaks()
    {
        using var ui = new UiSession();
        var src = FullSet();
        src.Set("disk.volume.used", 40.0, "C");
        var window = ShowPage(ui, src, ThemeMode.Light, cs: true);

        var storageTexts = ui.Invoke(() => TextsOf(CardOf(window, StorageId)));
        var pageTexts = ui.Invoke(() => TextsOf(window));

        var leaks = pageTexts.Where(t => t.Contains("{size}", StringComparison.OrdinalIgnoreCase) || t.Contains("{0}", StringComparison.Ordinal)).ToList();
        Assert.True(leaks.Count == 0, $"Page must not show raw placeholders; found: {string.Join(" | ", leaks)}.");
        Assert.True(storageTexts.Contains("C: Samsung SSD 990 PRO 2TB"),
            $"Storage card must show the literal TextBlock \"C: <model>\"; texts: {string.Join(" | ", storageTexts)}.");
        Assert.True(storageTexts.Any(t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^\d[\d.,]*\s(TiB|GiB) zbývá$")),
            $"Storage card must show \"<free> zbývá\" (e.g. \"1.09 TiB zbývá\"); texts: {string.Join(" | ", storageTexts)}.");
    }

    // ---- 5. S25b user correction (cs): network rows STAŽENO + ODESLÁNO per adapter, each with a Bar; no RYCHLOST ----

    [Fact]
    public void Network_PerAdapter_DownloadAndUploadRows_EachHasBar_NoRychlostHeading()
    {
        using var ui = new UiSession();
        var src = FullSet();
        src.Set("net.down", 1200.0, "Intel I226-V");
        src.Set("net.up", 300.0, "Intel I226-V");
        src.Set("net.down", 900.0, "Realtek RTL8852BE");
        src.Set("net.up", 150.0, "Realtek RTL8852BE");
        const int adapters = 2;
        var window = ShowPage(ui, src, ThemeMode.Light, cs: true);

        var netTexts = ui.Invoke(() => TextsOf(CardOf(window, NetId)));
        var bars = ui.Invoke(() => BarCount(CardOf(window, NetId)));
        var pageTexts = ui.Invoke(() => TextsOf(window));

        int down = netTexts.Count(t => string.Equals(t, "STAŽENO", StringComparison.OrdinalIgnoreCase));
        int up = netTexts.Count(t => string.Equals(t, "ODESLÁNO", StringComparison.OrdinalIgnoreCase));
        Assert.True(down == adapters, $"Network card must show STAŽENO once per adapter ({adapters}); found {down}.");
        Assert.True(up == adapters, $"Network card must show ODESLÁNO once per adapter ({adapters}); found {up}.");
        Assert.True(bars == 2 * adapters, $"Each STAŽENO/ODESLÁNO row needs a Tag=\"Bar\" track; expected {2 * adapters}, found {bars}.");
        var rychlost = pageTexts.Where(t => t.Contains("rychlost", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(rychlost.Count == 0, $"Page must not show a RYCHLOST heading; found: {string.Join(" | ", rychlost)}.");
    }

    // ---- 6. S25b mockup label (GPU): "Využitá paměť" (rendered uppercase by the metric label) ----

    [Fact]
    public void Gpu_ShowsVyuzitaPamet_MemoryUsedRow()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light, cs: true);

        var gpuTexts = ui.Invoke(() => TextsOf(CardOf(window, GpuId)));

        Assert.True(gpuTexts.Any(t => string.Equals(t, "Využitá paměť", StringComparison.OrdinalIgnoreCase)),
            $"GPU card must show \"Využitá paměť\"; texts: {string.Join(" | ", gpuTexts)}.");
    }

    private static void UseCsLanguage()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        InfoLoc.Shared = new OpenTurzx.Core.Localization.LocalizationService(
            new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
    }

    private static DependencyObject CardOf(Window window, string id) =>
        FindVisual(window, id) ?? throw new InvalidOperationException($"Card {id} not found on SysInfo page.");

    private static List<string> TextsOf(DependencyObject root) =>
        Descendants<TextBlock>(root).Select(t => t.Text ?? string.Empty).ToList();

    private static int BarCount(DependencyObject root) =>
        Descendants<Border>(root).Count(b => b.Tag as string == BarTag);

    private static Window ShowPage(UiSession ui, FakeSysInfoSource src, ThemeMode mode, bool cs = false)
    {
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        var tick = new FakeTick();
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()))
            { Width = 1140, Height = 800 };
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, w.Resources);
            // MainWindow's constructor installs its own InfoLoc.Shared (settings language); the cs override must follow it and precede AttachInfo.
            if (cs) UseCsLanguage();
            w.AttachInfo(src, tick);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.SysInfo");
        ui.Invoke(() =>
        {
            tick.Fire();
            window.UpdateLayout();
            return true;
        });
        return window;
    }

    private static List<double> ExpectedFractionList(SysInfoViewModel vm, string groupKey) =>
        vm.Groups.FirstOrDefault(g => g.TitleKey == groupKey)?.Rows
            .Where(r => r.Fraction is not null)
            .Select(r => r.Fraction!.Value)
            .ToList() ?? new List<double>();

    // Oracle = the view model's own Fraction rows (not hand-typed numbers).
    private static Dictionary<string, double[]> ExpectedFractions(FakeSysInfoSource src)
    {
        var tick = new FakeTick();
        var vm = new SysInfoViewModel(src, tick, k => k);
        tick.Fire();
        var result = new Dictionary<string, double[]>();
        foreach (var (id, key) in CardGroups)
        {
            result[id] = ExpectedFractionList(vm, key).ToArray();
        }
        return result;
    }

    private sealed record BarProbe(double Top, double Height, double Radius, Color Track, double TrackWidth,
        double? FillWidth, bool InlineWithValue, double? NumberBottomAbove);

    private static List<BarProbe> ProbeBars(Window window, string cardId)
    {
        var card = FindVisual(window, cardId);
        Assert.True(card is not null, $"{cardId} must exist on the MainWindow SysInfo page.");
        var numbers = Descendants<TextBlock>(card!).Where(t => (t.Tag as string) == NumberTag)
            .Select(t => RectIn(window, t)).ToList();

        var probes = new List<BarProbe>();
        foreach (var track in Descendants<Border>(card!).Where(b => (b.Tag as string) == BarTag))
        {
            var r = RectIn(window, track);
            var fill = Descendants<Border>(track).FirstOrDefault(b => (b.Tag as string) == BarFillTag);
            var brush = track.Background as SolidColorBrush;
            var above = numbers.Where(n => n.Bottom <= r.Top + 0.5).Select(n => n.Bottom).ToList();
            double? nearest = above.Count == 0 ? null : above.Max();
            bool inline = numbers.Any(n => n.Top < r.Bottom - 0.5 && n.Bottom > r.Top + 0.5);
            probes.Add(new BarProbe(r.Top, r.Height, track.CornerRadius.TopLeft,
                brush?.Color ?? Colors.Transparent, r.Width,
                fill is null ? null : fill.ActualWidth, inline, nearest));
        }
        return probes.OrderBy(p => p.Top).ToList();
    }

    private static Rect CardRect(Window window, string id)
    {
        var el = FindVisual(window, id) as FrameworkElement;
        Assert.True(el is not null, $"{id} must exist on the MainWindow SysInfo page.");
        return el!.TransformToAncestor(window).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
    }

    private static Rect RectIn(Window window, DependencyObject d)
    {
        var fe = (FrameworkElement)d;
        return fe.TransformToAncestor(window).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
    }

    private static DependencyObject? FindVisual(DependencyObject root, string automationId)
    {
        if (AutomationProperties.GetAutomationId(root) == automationId) return root;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindVisual(VisualTreeHelper.GetChild(root, i), automationId);
            if (found is not null) return found;
        }
        return null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static Color PixelAt(FrameworkElement root, Point p)
    {
        int w = (int)Math.Ceiling(root.ActualWidth);
        int h = (int)Math.Ceiling(root.ActualHeight);
        Assert.True(p.X >= 0 && p.Y >= 0 && p.X < w && p.Y < h, $"sample ({p.X:F0},{p.Y:F0}) outside {w}x{h}.");
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var px = new byte[4];
        rtb.CopyPixels(new Int32Rect((int)p.X, (int)p.Y, 1, 1), px, 4, 0);
        Assert.True(px[3] == 255, "Sampled pixel is transparent; nothing was painted there.");
        return Color.FromArgb(255, px[2], px[1], px[0]);
    }

    private static double Luma(Color c)
    {
        static double Lin(double v)
        {
            v /= 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var la = Luma(a);
        var lb = Luma(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static bool ColorsEqual(Color a, Color b, int tol) =>
        Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol;

    private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Color ThemeColor(string theme, string key)
    {
        var file = FindThemeFile(theme);
        Assert.True(file is not null, $"Themes\\{theme}.xaml not found above {AppContext.BaseDirectory}.");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var el = XDocument.Load(file!).Descendants().FirstOrDefault(e => (string?)e.Attribute(x + "Key") == key);
        Assert.True(el is not null, $"{theme}.xaml must define {key}.");
        return (Color)ColorConverter.ConvertFromString(el!.Attribute("Color")!.Value)!;
    }

    private static string? FindThemeFile(string theme)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "OpenTurzx.App", "Themes", theme + ".xaml");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    // ---- 6. Vertical rhythm = mockup A (measured from Mockups/OwmS25bSysInfoMockupShotTests.cs, Mock.Build option A) ----
    // Strip 34 and card gap 10 as in mockup A. Row values follow the column pitch (S25c v2): at pitch 32 the bar is 6 px,
    // bar -> next label 3 and last bar -> card bottom 10; a denser column loses only the free space around the bar (all +-1).
    private const double A_StripHeight = 34;
    private const double LabelInkInset = 1;
    private const double CardPadBottom = 8;
    private const double A_CardGap = 10;
    private const double MetricTol = 1;
    private const string FansId = "SysInfo.Card.Fans";

    [Fact]
    public void Strip_Height_MatchesMockupA_34()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light);

        var stripHeight = ui.Invoke(() => StripOf(window, CpuId).Height);
        Assert.True(Math.Abs(stripHeight - A_StripHeight) <= MetricTol,
            $"Card strip height must equal mockup A ({A_StripHeight} px +-{MetricTol}); was {stripHeight:F1} px.");
    }

    [Fact]
    public void MetricRow_LabelToLabelPitch_MatchesColumnPitch()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light);

        var tops = ui.Invoke(() => NumberTops(window, CpuId));
        Assert.True(tops.Count >= 3, $"CPU card needs 3 metric value rows; found {tops.Count}.");
        var pitch = (tops[2] - tops[0]) / 2;
        var expected = ui.Invoke(() => PitchOf(window, CpuId));
        Assert.True(Math.Abs(pitch - expected) <= MetricTol,
            $"Metric row label-to-label pitch must be {expected} px (column pitch) +-{MetricTol}; was {pitch:F1} px.");
    }

    [Fact]
    public void MetricRow_BarToNextLabelGap_MatchesColumnPitch()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light);

        var (bars, tops) = ui.Invoke(() => (ProbeBars(window, CpuId), NumberTops(window, CpuId)));
        Assert.True(bars.Count >= 2 && tops.Count >= 3, $"CPU card needs 2 bars and 3 value rows; found {bars.Count} bars, {tops.Count} rows.");
        var gap = tops[1] - (bars[0].Top + bars[0].Height);
        var expected = LabelInkInset + BarMarginFor(ui.Invoke(() => PitchOf(window, CpuId)));
        Assert.True(Math.Abs(gap - expected) <= MetricTol,
            $"Bar bottom to next label top must be {expected} px +-{MetricTol}; was {gap:F1} px.");
    }

    [Fact]
    public void Card_LastBarToCardBottom_MatchesColumnPitch()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light);

        var (bars, card) = ui.Invoke(() => (ProbeBars(window, CpuId), CardRect(window, CpuId)));
        Assert.True(bars.Count >= 1, "CPU card needs at least one bar.");
        var last = bars[^1];
        var gap = card.Bottom - (last.Top + last.Height);
        var expected = CardPadBottom + BarMarginFor(ui.Invoke(() => PitchOf(window, CpuId)));
        Assert.True(Math.Abs(gap - expected) <= MetricTol,
            $"Last bar bottom to card bottom must be {expected} px +-{MetricTol}; was {gap:F1} px.");
    }

    [Fact]
    public void Cards_VerticalGap_CpuToGpu_MatchesMockupA_10()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, FullSet(), ThemeMode.Light);

        // S25b final order: GPU sits directly below CPU in the left column (RAM is now top of the right column).
        var (cpu, gpu) = ui.Invoke(() => (CardRect(window, CpuId), CardRect(window, GpuId)));
        var gap = gpu.Top - cpu.Bottom;
        Assert.True(Math.Abs(gap - A_CardGap) <= MetricTol,
            $"Gap between CPU and GPU cards must equal mockup A ({A_CardGap} px +-{MetricTol}); was {gap:F1} px.");
    }

    [Fact]
    public void ShotFixture_TwoAdapters_ThreeDisks_FiveFans_FansCard_FitsWindow_NoScroll()
    {
        using var ui = new UiSession();
        var window = ShowPage(ui, ShotFixture(), ThemeMode.Light, cs: true);

        var (fans, fanRows, height) = ui.Invoke(() =>
            (CardRect(window, FansId), Descendants<TextBlock>(CardOf(window, FansId)).Count(t => (t.Tag as string) == NumberTag), window.ActualHeight));
        Assert.True(fanRows == 5, $"Fans card must render 5 RPM rows (CPU FAN, CPU OPT, PUMPA, CASE 1, CASE 2) from the shot fixture; found {fanRows}.");
        Assert.True(fans.Bottom <= height + 0.5,
            $"FANS card bottom must fit the 1140x800 window without scrolling (bottom {fans.Bottom:F1} px, window {height:F1} px).");
        // Extent <= viewport: no vertical scrollbar. Page ScrollViewer (ancestor of the FANS card) must not have overflow.
        var (extent, viewport) = ui.Invoke(() =>
        {
            var sv = AncestorScrollViewer(CardOf(window, FansId));
            return sv is null ? (0.0, 0.0) : (sv.ExtentHeight, sv.ViewportHeight);
        });
        Assert.True(extent <= viewport + 0.5,
            $"Page must not scroll at 1140x800: ScrollViewer extent {extent:F1} px > viewport {viewport:F1} px.");
    }

    private static ScrollViewer? AncestorScrollViewer(DependencyObject from)
    {
        for (var d = VisualTreeHelper.GetParent(from); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer sv) return sv;
        }
        return null;
    }

    private static Border StripOf(Window window, string cardId)
    {
        var card = CardOf(window, cardId);
        var strip = Descendants<Border>(card).FirstOrDefault(b => b.CornerRadius.TopLeft == 10 && b.CornerRadius.BottomLeft == 0);
        Assert.True(strip is not null, $"{cardId} must have a header strip Border (CornerRadius 10,10,0,0).");
        return strip!;
    }

    private static List<double> NumberTops(Window window, string cardId)
    {
        var card = CardOf(window, cardId);
        return Descendants<TextBlock>(card).Where(t => (t.Tag as string) == NumberTag)
            .Select(t => RectIn(window, t).Top).ToList();
    }

    private static FakeSysInfoSource FullSet()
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
        s.Set("gpu.mem.free", 6144);

        s.Set("ram.total.gb", 16);
        s.Set("ram.used.gb", 24.8);
        s.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

        s.Drives.Add("C");
        s.Set("disk.info", "Samsung SSD 990 PRO 2TB|NVMe|2000398934016|1", "C");
        s.Set("disk.temp", 38, "1");
        s.Set("disk.volume.used", 61, "C");

        s.Set("net.adapters", "Intel I226-V|Ethernet|2500000000\nRealtek RTL8852BE|Wi-Fi|1200000000");
        s.Set("net.down", 4800, "Intel I226-V");
        s.Set("net.up", 520, "Intel I226-V");
        s.Set("net.down", 320, "Realtek RTL8852BE");
        s.Set("net.up", 120, "Realtek RTL8852BE");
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
