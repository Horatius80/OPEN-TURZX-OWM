// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S25 SysInfo page (docs/specs/S25-sysinfo-page.md sections 3-5, Layout v3). RED: OpenTurzx.App.Views.SysInfoView,
// the Nav.SysInfo rail entry, its Ctrl+3 binding and the Ctrl+2 = Settings mapping are not implemented yet.
// The view type is reached by reflection so this file compiles on the current tree.
// Off-screen, non-activating windows (UiSession.ShowOffscreen). No input APIs, no screen capture: pixels come from RenderTargetBitmap.
[Collection("Views")]
public class S25SysInfoViewTests
{
    private const string PageId = "SysInfo.Page";
    private const string ViewTypeName = "OpenTurzx.App.Views.SysInfoView";
    private const string CpuId = "SysInfo.Card.Cpu";
    private const string GpuId = "SysInfo.Card.Gpu";
    private const string RamId = "SysInfo.Card.Ram";
    private const string StorageId = "SysInfo.Card.Storage";
    private const string NetId = "SysInfo.Card.Net";
    private const string FullCpuModel = "AMD Ryzen 9 9950X 16-Core Processor";
    private const string ShortCpuModel = "Ryzen 9 9950X";
    private const string FullGpuModel = "NVIDIA GeForce RTX 4080 SUPER";
    private const string GlyphDeveloperBoard = "";

    private const string FansId = "SysInfo.Card.Fans";
    private static readonly string[] CardIds = { CpuId, GpuId, RamId, StorageId, NetId };

    // Per-card strip hue = Info page colour for CPU/GPU/RAM; Storage/Network/Fans use Info.HdrSys.
    private static readonly (string Id, string Token)[] CardStripHueTokens =
    {
        (CpuId, "Info.HdrCpu"),
        (GpuId, "Info.HdrGpu"),
        (RamId, "Info.HdrRam"),
        (StorageId, "Info.HdrSys"),
        (NetId, "Info.HdrSys"),
        (FansId, "Info.HdrSys"),
    };

    // ---- Keyboard and rail (MainWindow seams) ----

    [Theory]
    [InlineData(Key.D1, "InfoView")]
    [InlineData(Key.D2, "SettingsView")]
    [InlineData(Key.D3, "SysInfoView")]
    public void CtrlDigit_ShowsRailLabelledPage(Key key, string pageTypeName)
    {
        using var ui = new UiSession();
        var window = ShowMainWindow(ui);
        // Start on a different page so every digit causes an observable switch (Device has no rail button, so start on Info or Settings).
        InvokeControl(ui, window, key == Key.D2 ? "Nav.Info" : "Nav.Settings");

        var binding = ui.Invoke(() => window.InputBindings
            .OfType<KeyBinding>()
            .FirstOrDefault(b => b.Key == key && b.Modifiers == ModifierKeys.Control));
        Assert.True(binding is not null, $"MainWindow must bind Ctrl+{DigitOf(key)} (S25 section 3, rail AcceleratorKey).");

        ui.Invoke(() =>
        {
            Assert.True(binding!.Command is not null && binding.Command.CanExecute(binding.CommandParameter));
            binding.Command!.Execute(binding.CommandParameter);
            return true;
        });

        Assert.True(VisibleByType(ui, window, pageTypeName), $"Ctrl+{DigitOf(key)} must show {pageTypeName} (rail label mapping: Ctrl+1 Info, Ctrl+2 Settings, Ctrl+3 SysInfo).");
        Assert.False(VisibleByType(ui, window, "GroupBox"), $"Ctrl+{DigitOf(key)} must not show the Device page (today Ctrl+2 opens Device, MainWindow.xaml.cs:252-258 bug).");
    }

    [Fact]
    public void RailSysInfo_ExistsBelowSettings_WithCtrl3Accelerator()
    {
        using var ui = new UiSession();
        var window = ShowMainWindow(ui);

        var sys = ui.Invoke(() => FindVisual(window, "Nav.SysInfo") as FrameworkElement);
        var settings = ui.Invoke(() => FindVisual(window, "Nav.Settings") as FrameworkElement);
        Assert.True(sys is not null, "Rail must expose Nav.SysInfo (S25 section 3).");
        Assert.True(settings is not null, "Rail must keep Nav.Settings.");

        var accelerator = ui.Invoke(() => AutomationProperties.GetAcceleratorKey(sys!));
        Assert.Equal("Ctrl+3", accelerator);

        var (sysY, settingsY) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (sys!.TransformToAncestor(window).Transform(new Point(0, 0)).Y,
                    settings!.TransformToAncestor(window).Transform(new Point(0, 0)).Y);
        });
        Assert.True(sysY > settingsY, $"Nav.SysInfo must sit below Nav.Settings (y {sysY} vs {settingsY}).");
    }

    [Fact]
    public void RailSysInfo_HasDeveloperBoardGlyphInIconFontAndLabel()
    {
        using var ui = new UiSession();
        var window = ShowMainWindow(ui);
        var sys = ui.Invoke(() => FindVisual(window, "Nav.SysInfo"));
        Assert.True(sys is not null, "Rail must expose Nav.SysInfo before its glyph can be checked.");

        var iconFont = ui.Invoke(() => window.TryFindResource("IconFont") as FontFamily);
        Assert.True(iconFont is not null, "IconFont resource must exist (RailIcon style).");

        var texts = ui.Invoke(() => Descendants<TextBlock>(sys!)
            .Select(t => (Text: t.Text, Source: t.FontFamily?.Source))
            .ToArray());
        Assert.Contains(texts, t => t.Text == GlyphDeveloperBoard && t.Source == iconFont!.Source);

        var label = texts.Select(t => t.Text).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t) && t != GlyphDeveloperBoard);
        Assert.False(string.IsNullOrWhiteSpace(label), "Nav.SysInfo must carry a localized label (lang key sysinfo.nav).");
        Assert.NotEqual("sysinfo.nav", label);
    }

    [Fact]
    public void RailSysInfo_Invoke_ShowsSysInfoPage()
    {
        using var ui = new UiSession();
        var window = ShowMainWindow(ui);

        InvokeControl(ui, window, "Nav.SysInfo");

        Assert.True(VisibleByType(ui, window, "SysInfoView"), "Nav.SysInfo must show the SysInfo page (NavIds append, S25 section 3).");
        var root = ui.Invoke(() => FindVisual(window, PageId) as UIElement);
        Assert.True(root is not null && ui.Invoke(() => root.IsVisible), $"{PageId} must be visible after Nav.SysInfo is invoked.");
    }

    [Fact]
    public void UiIdRegistry_ListsSysInfoRailAndPageIds()
    {
        var ids = UiIdRegistry.LoadAll();

        Assert.Contains("Nav.SysInfo", ids);
        Assert.Contains(PageId, ids);
        foreach (var card in CardIds)
        {
            Assert.Contains(card, ids);
        }
    }

    // ---- Page content (SysInfoView + SysInfoViewModel with a fake telemetry source) ----

    [Fact]
    public void Page_HasRootAndFiveCardAutomationIds()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Light);

        var rootId = ui.Invoke(() => AutomationProperties.GetAutomationId(page.Root));
        Assert.Equal(PageId, rootId);
        foreach (var id in CardIds)
        {
            var found = ui.Invoke(() => FindVisual(page.Root, id) is not null);
            Assert.True(found, $"{id} must exist on {PageId} (S25 section 5 groups CPU, GPU, RAM, Storage, Network).");
        }
    }

    [Fact]
    public void Page_TwoColumns_LeftCpuGpuFans_RightRamStorageNet_TopAligned()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Light);

        var cpu = RectOf(ui, page, CpuId);
        var gpu = RectOf(ui, page, GpuId);
        var fans = RectOf(ui, page, FansId);
        var ram = RectOf(ui, page, RamId);
        var storage = RectOf(ui, page, StorageId);
        var net = RectOf(ui, page, NetId);

        Assert.True(Math.Abs(cpu.X - gpu.X) < 1 && Math.Abs(gpu.X - fans.X) < 1, "CPU, GPU and FANS must share the left column.");
        Assert.True(Math.Abs(ram.X - storage.X) < 1 && Math.Abs(storage.X - net.X) < 1, "RAM, STORAGE and NETWORK must share the right column.");
        Assert.True(ram.X > cpu.X + cpu.Width / 2, "RAM must sit in the right column.");
        Assert.True(cpu.Y < gpu.Y && gpu.Y < fans.Y, "Left column order must be CPU, GPU, FANS.");
        Assert.True(Math.Abs(ram.Y - cpu.Y) < 1, "Both columns must start at the same top edge (Layout v3).");
        Assert.True(ram.Y < storage.Y && storage.Y < net.Y, "Right column order must be RAM, STORAGE, NETWORK.");
        Assert.True(Math.Abs((gpu.Y - (cpu.Y + cpu.Height)) - 10) < 1, "Card gap must be 10 px (Info card gap, Layout v3).");
        Assert.True(Math.Abs((storage.Y - (ram.Y + ram.Height)) - 10) < 1, "Right column card gap must be 10 px.");
    }

    [Fact]
    public void Page_HidesGroupsWithoutRows_KeepsCpuWhenSupported()
    {
        using var ui = new UiSession();
        var src = new FakeSysInfoSource();
        src.Set("cpu.model.full", FullCpuModel);
        src.Set("cpu.load", 3);
        var page = BuildPage(ui, src, ThemeMode.Light);

        Assert.Equal(Visibility.Visible, VisibilityOf(ui, page, CpuId));
        Assert.Equal(Visibility.Collapsed, VisibilityOf(ui, page, GpuId));
        Assert.Equal(Visibility.Collapsed, VisibilityOf(ui, page, RamId));
        Assert.Equal(Visibility.Collapsed, VisibilityOf(ui, page, StorageId));
        Assert.Equal(Visibility.Collapsed, VisibilityOf(ui, page, NetId));
    }

    [Fact]
    public void Page_AllKeysNull_CollapsesEveryCard()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, new FakeSysInfoSource(), ThemeMode.Light);

        foreach (var id in CardIds)
        {
            Assert.Equal(Visibility.Collapsed, VisibilityOf(ui, page, id));
        }
    }

    [Fact]
    public void Page_ModelNames_AreFullNotShortened()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Light);

        var cpuTexts = ui.Invoke(() => Descendants<TextBlock>(FindVisual(page.Root, CpuId)!).Select(t => t.Text).ToArray());
        var gpuTexts = ui.Invoke(() => Descendants<TextBlock>(FindVisual(page.Root, GpuId)!).Select(t => t.Text).ToArray());

        Assert.NotEmpty(cpuTexts);
        Assert.NotEmpty(gpuTexts);
        Assert.Contains(FullCpuModel, cpuTexts);
        Assert.DoesNotContain(ShortCpuModel, cpuTexts);
        Assert.Contains(gpuTexts, t => t.StartsWith(FullGpuModel, StringComparison.Ordinal)); // S25b: name row carries " · N GB"
    }

    // ---- Theme (S25 section 5.4, S28 palette A; expected card and strip values resolved from Info.* theme keys) ----

    [Fact]
    public void Dark_PageBackground_Is202020()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Dark);

        var c = ui.Invoke(() => SampleAt(page.Root, new Point(4, 4)));
        AssertNear(new Color { R = 0x20, G = 0x20, B = 0x20, A = 255 }, c, 3, "Dark page background");
    }

    [Fact]
    public void Dark_CardBody_MatchesInfoBodyToken()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Dark);

        var c = ui.Invoke(() => SampleCardBody(page, CpuId));
        AssertNear(ThemeColor("Dark", "Info.Body"), c, 3, "Dark card body (Info.Body)");
    }

    [Fact]
    public void Dark_CardStrip_MatchesPerCardInfoHue()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Dark);

        foreach (var (cardId, token) in CardStripHueTokens)
        {
            var c = ui.Invoke(() => SampleStrip(page, cardId));
            AssertNear(ThemeColor("Dark", token), c, 3, $"Dark {cardId} strip ({token})");
        }
    }

    [Fact]
    public void Dark_ValueInk_IsSoftGreyD6D6D6()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Dark);

        var c = ui.Invoke(() => BrightestInk(page, CpuId, FullCpuModel));
        AssertNear(new Color { R = 0xD6, G = 0xD6, B = 0xD6, A = 255 }, c, 8, "Dark value ink (CPU model)");
    }

    [Fact]
    public void Light_CardBody_MatchesInfoBodyToken()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Light);

        var c = ui.Invoke(() => SampleCardBody(page, CpuId));
        AssertNear(ThemeColor("Light", "Info.Body"), c, 3, "Light card body (Info.Body)");
    }

    [Fact]
    public void Light_CardStrip_MatchesPerCardInfoHue()
    {
        using var ui = new UiSession();
        var page = BuildPage(ui, FullSet(), ThemeMode.Light);

        foreach (var (cardId, token) in CardStripHueTokens)
        {
            var c = ui.Invoke(() => SampleStrip(page, cardId));
            AssertNear(ThemeColor("Light", token), c, 3, $"Light {cardId} strip ({token})");
        }
    }

    // ---- Helpers ----

    private sealed record Page(Window Window, FrameworkElement Root);

    // ---- S25 rail fit + uppercase strip titles (spec last line, user 2026-11-19) ----

    // Pre-S25 reference (spec: step5-light-device-v1.png): separator top y=323, first device row top y=351 (sep top + 1 + 26).
    // Nav.Info top derived from the ORIGINAL 2-row block: NavPanel = 2 x 87 (RailNavButton Height), separator Margin top 22
    // -> Info top = 323 - 22 - 174 = 127. Tolerance +-1 px.
    private const double PreS25SeparatorTop = 323;
    private const double PreS25DeviceRowTop = 351;
    private const double PreS25NavInfoTop = 127;
    private const double SeparatorMarginTop = 22;
    private const double RailTolerance = 1;

    [Fact]
    public void Rail_ThreeNavRows_FitOriginalTwoRowBlock_SeparatorAndDeviceRowKeepPreS25Y()
    {
        using var ui = new UiSession();
        var window = ShowMainWindow(ui);
        var root = ui.Invoke(() => { window.UpdateLayout(); return (FrameworkElement)window.Content; });

        var separator = ui.Invoke(() => Descendants<Border>(window)
            .FirstOrDefault(b => b.Height == 1 && b.Margin == new Thickness(23, 22, 23, 26)));
        Assert.True(separator is not null, "Rail separator (Height 1, Margin 23,22,23,26) must exist.");
        var sepTop = ui.Invoke(() => separator!.TransformToAncestor(root).TransformBounds(new Rect(0, 0, separator.ActualWidth, separator.ActualHeight)).Top);

        var list = ui.Invoke(() => FindVisual(window, "Rail.DeviceList") as ListBox);
        Assert.True(list is not null, "Rail.DeviceList must exist.");
        var row = ui.Invoke(() => { list!.UpdateLayout(); return list.ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement; });
        Assert.True(row is not null, "First device row container must exist in Rail.DeviceList.");
        var rowTop = ui.Invoke(() => row!.TransformToAncestor(root).TransformBounds(new Rect(0, 0, row.ActualWidth, row.ActualHeight)).Top);

        Assert.True(Math.Abs(sepTop - PreS25SeparatorTop) <= RailTolerance,
            $"Rail separator top must stay at pre-S25 y={PreS25SeparatorTop} (+-1); got {sepTop:F1}.");
        Assert.True(Math.Abs(rowTop - PreS25DeviceRowTop) <= RailTolerance,
            $"First device row top must stay at pre-S25 y={PreS25DeviceRowTop} (+-1); got {rowTop:F1}.");
    }

    [Fact]
    public void Rail_NavRows_EqualPitch_InfoTopUnchanged_AllFitBlockAboveSeparator()
    {
        using var ui = new UiSession();
        var window = ShowMainWindow(ui);
        var root = ui.Invoke(() => { window.UpdateLayout(); return (FrameworkElement)window.Content; });

        var info = RailRectOf(ui, window, root, "Nav.Info");
        var settings = RailRectOf(ui, window, root, "Nav.Settings");
        var sysInfo = RailRectOf(ui, window, root, "Nav.SysInfo");
        var separator = ui.Invoke(() => Descendants<Border>(window)
            .FirstOrDefault(b => b.Height == 1 && b.Margin == new Thickness(23, 22, 23, 26)));
        Assert.True(separator is not null, "Rail separator must exist before the nav block can be checked.");
        var sepTop = ui.Invoke(() => separator!.TransformToAncestor(root).TransformBounds(new Rect(0, 0, separator.ActualWidth, separator.ActualHeight)).Top);

        Assert.True(Math.Abs(info.Top - PreS25NavInfoTop) <= RailTolerance,
            $"Nav.Info top must stay at pre-S25 y={PreS25NavInfoTop} (+-1); got {info.Top:F1}.");
        var pitchA = settings.Top - info.Top;
        var pitchB = sysInfo.Top - settings.Top;
        Assert.True(Math.Abs(pitchA - pitchB) <= RailTolerance,
            $"Nav rows must have equal pitch (+-1); Info->Settings {pitchA:F1}, Settings->SysInfo {pitchB:F1}.");
        Assert.True(sysInfo.Bottom <= sepTop - SeparatorMarginTop + RailTolerance,
            $"Nav.SysInfo must fit above the separator inside the original block (bottom <= {sepTop - SeparatorMarginTop:F1}); got {sysInfo.Bottom:F1}.");
    }

    [Fact]
    public void SysInfoStripTitles_AreUppercase_CultureToUpper_WithDiacritics()
    {
        using var ui = new UiSession();
        // Titles come from the view's own localizer (real lang table), so the test asserts the rule, not a literal:
        // every StripTitle text must equal its ToUpper(CurrentCulture). cs run: ÚLOŽIŠTĚ / SÍŤ (spec S25 Layout v3).
        var page = BuildPage(ui, FullSet(), ThemeMode.Light);

        var titles = ui.Invoke(() => CardIds.ToDictionary(id => id, id =>
        {
            var card = FindVisual(page.Root, id);
            var tb = card is null ? null : Descendants<TextBlock>(card).FirstOrDefault(t => Equals(t.Tag, "StripTitle"));
            return tb?.Text;
        }));

        foreach (var id in CardIds)
        {
            Assert.True(!string.IsNullOrEmpty(titles[id]), $"{id} needs a non-empty StripTitle text.");
            Assert.Equal(titles[id]!.ToUpper(CultureInfo.CurrentCulture), titles[id]);
        }
    }

    private static Rect RailRectOf(UiSession ui, Window window, FrameworkElement root, string id) =>
        ui.Invoke(() =>
        {
            var el = FindVisual(window, id) as FrameworkElement;
            Assert.True(el is not null, $"{id} must exist in the MainWindow rail.");
            return el!.TransformToAncestor(root).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        });

    private static int DigitOf(Key key) => (int)key - (int)Key.D0;

    private static Window ShowMainWindow(UiSession ui)
    {
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService())));
    }

    // Seam under test: OpenTurzx.App.Views.SysInfoView (UserControl, root AutomationId SysInfo.Page, Attach(SysInfoViewModel)).
    private static Page BuildPage(UiSession ui, FakeSysInfoSource src, ThemeMode mode, Func<string, string>? loc = null)
    {
        var viewType = typeof(MainWindow).Assembly.GetType(ViewTypeName);
        Assert.True(viewType is not null, $"{ViewTypeName} must exist (S25 seam: UserControl, root AutomationId {PageId}, Attach(SysInfoViewModel)).");
        var attach = viewType!.GetMethod("Attach", new[] { typeof(SysInfoViewModel) });
        Assert.True(attach is not null, "S25 seam: SysInfoView.Attach(SysInfoViewModel) must exist (same shape as InfoView.Attach).");

        var tick = new FakeTick();
        var vm = new SysInfoViewModel(src, tick, loc ?? Text);
        var window = ui.ShowOffscreen(() =>
        {
            var view = (FrameworkElement)Activator.CreateInstance(viewType!)!;
            attach!.Invoke(view, new object[] { vm });
            tick.Fire();
            var w = new Window
            {
                Width = 1200,
                Height = 900,
                ShowActivated = false,
                WindowStyle = WindowStyle.None,
                Left = -32000,
                Top = -32000,
                Content = view,
            };
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        var root = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (FrameworkElement)window.Content;
        });
        return new Page(window, root);
    }

    private static string Text(string key) => key == "info.ram.rated" ? "(jmenovitě {mts})" : key;

    private static Visibility VisibilityOf(UiSession ui, Page page, string id) =>
        ui.Invoke(() =>
        {
            var el = FindVisual(page.Root, id) as UIElement;
            Assert.True(el is not null, $"{id} must exist on {PageId}.");
            return el!.Visibility;
        });

    private static Rect RectOf(UiSession ui, Page page, string id) =>
        ui.Invoke(() =>
        {
            page.Window.UpdateLayout();
            var el = FindVisual(page.Root, id) as FrameworkElement;
            Assert.True(el is not null, $"{id} must exist on {PageId}.");
            return el!.TransformToAncestor(page.Root).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        });

    private static Color SampleCardBody(Page page, string cardId)
    {
        var card = (FrameworkElement)FindVisual(page.Root, cardId)!;
        Assert.True(card is not null, $"{cardId} must exist on {PageId}.");
        var p = card.TransformToAncestor(page.Root).Transform(new Point(card.ActualWidth - 6, card.ActualHeight - 6));
        return SampleAt(page.Root, p);
    }

    // Strip = the Border of height 34 that holds the Tag="StripTitle" TextBlock (Info.Strip / Info.StripTitle contract).
    private static Color SampleStrip(Page page, string cardId)
    {
        var card = FindVisual(page.Root, cardId);
        Assert.True(card is not null, $"{cardId} must exist on {PageId}.");
        var title = Descendants<TextBlock>(card!).FirstOrDefault(t => Equals(t.Tag, "StripTitle"));
        Assert.True(title is not null, $"{cardId} needs a StripTitle TextBlock (Info.StripTitle contract).");
        Border? strip = null;
        for (DependencyObject? d = VisualTreeHelper.GetParent(title!); d is not null && strip is null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is Border b && b.Height == 34) strip = b;
        }
        Assert.True(strip is not null, $"{cardId}: header Border (Height 34, Info.Strip) not found above StripTitle.");
        var p = strip!.TransformToAncestor(page.Root).Transform(new Point(strip.ActualWidth - 4, strip.ActualHeight / 2));
        return SampleAt(page.Root, p);
    }

    private static Color BrightestInk(Page page, string cardId, string text)
    {
        var card = FindVisual(page.Root, cardId);
        Assert.True(card is not null, $"{cardId} must exist on {PageId}.");
        var tb = Descendants<TextBlock>(card!).FirstOrDefault(t => t.Text == text);
        Assert.True(tb is not null, $"{cardId} must show '{text}' as a TextBlock.");
        var r = tb!.TransformToAncestor(page.Root).TransformBounds(new Rect(0, 0, tb.ActualWidth, tb.ActualHeight));
        int w = (int)Math.Ceiling(page.Root.ActualWidth), h = (int)Math.Ceiling(page.Root.ActualHeight);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(page.Root);
        int stride = w * 4;
        var buf = new byte[stride * h];
        bmp.CopyPixels(buf, stride, 0);
        int x0 = Math.Max(0, (int)Math.Floor(r.Left)), x1 = Math.Min(w, (int)Math.Ceiling(r.Right));
        int y0 = Math.Max(0, (int)Math.Floor(r.Top)), y1 = Math.Min(h, (int)Math.Ceiling(r.Bottom));
        Color best = default;
        int bestSum = -1;
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++)
            {
                int i = y * stride + x * 4;
                int sum = buf[i] + buf[i + 1] + buf[i + 2];
                if (sum > bestSum)
                {
                    bestSum = sum;
                    best = Color.FromArgb(buf[i + 3], buf[i + 2], buf[i + 1], buf[i]);
                }
            }
        }
        Assert.True(bestSum > 0, $"No ink pixels found under '{text}'.");
        return best;
    }

    private static Color SampleAt(FrameworkElement root, Point p)
    {
        int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
        int x = (int)Math.Floor(p.X), y = (int)Math.Floor(p.Y);
        Assert.True(x >= 0 && y >= 0 && x < w && y < h, $"sample ({x},{y}) outside {w}x{h}");
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var px = new byte[4];
        bmp.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        // Pbgra32 byte order: B, G, R, A.
        return Color.FromArgb(px[3], px[2], px[1], px[0]);
    }

    private static void AssertNear(Color expected, Color actual, int tolerance, string what)
    {
        Assert.True(actual.A == 255, $"{what}: sampled surface is transparent (A={actual.A}); nothing was painted there.");
        Assert.True(
            Math.Abs(expected.R - actual.R) <= tolerance &&
            Math.Abs(expected.G - actual.G) <= tolerance &&
            Math.Abs(expected.B - actual.B) <= tolerance,
            $"{what}: expected #{Hex(expected)} +-{tolerance}, got #{Hex(actual)}.");
    }

    private static string Hex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

    // Resolves a colour from the shipped theme dictionary (src/OpenTurzx.App/Themes/<theme>.xaml) by x:Key.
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

    // Pages are direct children of the MainWindow content Grid's first inner Grid (MainWindow.xaml.cs ShowPage); matched by type name.
    private static bool VisibleByType(UiSession ui, Window window, string typeName) =>
        ui.Invoke(() =>
        {
            var pages = ((Grid)window.Content).Children.OfType<Grid>().First().Children.OfType<UIElement>();
            return pages.Any(p => p.GetType().Name == typeName && p.IsVisible);
        });

    private static void InvokeControl(UiSession ui, Window window, string id)
    {
        var invoke = ui.Invoke(() =>
        {
            var element = FindVisual(window, id) as UIElement;
            Assert.True(element is not null, $"{id} must exist in the MainWindow visual tree.");
            return UIElementAutomationPeer.CreatePeerForElement(element!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        });
        Assert.True(invoke is not null, $"{id} must expose the UIA Invoke pattern (S09 R1).");
        ui.Invoke(() =>
        {
            invoke!.Invoke();
            return true;
        });
    }

    private static DependencyObject? FindVisual(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id) return root;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindVisual(VisualTreeHelper.GetChild(root, i), id);
            if (found is not null) return found;
        }
        return null;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static IReadOnlyList<string> Lines(string s) => s.Split('\n');

    private static Dictionary<string, object?> Unused() => new();

    private static FakeSysInfoSource FullSet()
    {
        var s = new FakeSysInfoSource();
        s.Set("cpu.model.full", FullCpuModel);
        s.Set("cpu.model", ShortCpuModel);
        s.Set("cpu.load", 3);
        s.Set("cpu.clock", 4136);
        s.Set("cpu.temp", 47);

        s.Set("gpu.model.full", FullGpuModel);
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

        s.Set("net.adapters", "Intel I226-V|Ethernet|2500000000\nRealtek RTL8852BE|Wi-Fi|1200000000");
        return s;
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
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
}
