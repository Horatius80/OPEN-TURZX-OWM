// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 6.2 Imp window (F26) and Thm.Import seam, acceptance A20/A25 (RED). Tier-1 per R1: off-screen non-activating
// window on an STA dispatcher, read through WPF AutomationPeers. No input emulation, no screen capture, no ShowDialog.
[Collection("Views")]
public class ImportViewTests
{
    // S09 sec 6.2 Imp controls. Each must exist in the window tree, be registered in ui-ids.json and carry a Name.
    private static readonly string[] ImpIds =
    {
        "Imp.Source.File",
        "Imp.Source.Folder",
        "Imp.List",
        "Imp.Conflict",
        "Imp.Start",
        "Imp.Cancel",
        "Imp.Progress",
        "Imp.Summary",
    };

    [Fact]
    public void Sec62_ImpIdsPresentRegisteredAndNamed()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));

        var nodes = Walk(ui, window);
        var ids = nodes.Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        var missingInWindow = ImpIds.Where(id => !ids.Contains(id)).ToList();
        Assert.Empty(missingInWindow);

        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        var missingInRegistry = ImpIds.Where(id => !registry.Contains(id)).ToList();
        Assert.Empty(missingInRegistry);

        var unnamed = nodes
            .Where(n => ImpIds.Contains(n.AutomationId) && string.IsNullOrWhiteSpace(n.Name))
            .Select(n => n.AutomationId)
            .ToList();
        Assert.Empty(unnamed);
    }

    [Fact]
    public void A20_StartDisabledWithEmptyList_EnabledAfterAddFiles()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));

        var before = FindNode(Walk(ui, window), "Imp.Start");
        Assert.False(before.IsEnabled, "Imp.Start must be disabled while the pending list is empty (S09 6.2).");

        ui.Invoke(() =>
        {
            vm.AddFiles(new[] { "C:/in/good.turtheme" });
            return true;
        });

        var after = WaitForNode(ui, window, "Imp.Start", n => n.IsEnabled, TimeSpan.FromSeconds(5));
        Assert.True(after.IsEnabled, "Imp.Start must be enabled once a valid file is in the list (S09 6.2, A20).");
    }

    [Fact]
    public async Task Sec62_CancelEnabledWhileRunning()
    {
        using var ui = new UiSession();
        var library = new BlockingImportLibrary();
        var vm = new ImportViewModel(library);
        ui.Invoke(() =>
        {
            vm.AddFiles(new[] { "C:/in/first.turtheme", "C:/in/second.turtheme" });
            return true;
        });
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));

        var run = vm.StartAsync();
        try
        {
            Assert.True(library.Started.Wait(TimeSpan.FromSeconds(10)), "Fake library must receive the first item.");

            var cancel = WaitForNode(ui, window, "Imp.Cancel", n => n.IsEnabled, TimeSpan.FromSeconds(5));
            Assert.True(cancel.IsEnabled, "Imp.Cancel must be enabled while the import is running (S09 6.2).");
        }
        finally
        {
            library.Release.Set();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    // T026 RED: dialog conventions. Windows are built with ui.Invoke (not ShowOffscreen, which forces Manual startup).
    [Fact]
    public void T026_ImportWindow_CancelButtonIsCancel()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var isCancel = ui.Invoke(() =>
        {
            var window = new ImportWindow(vm, CreateLocalization());
            var button = Assert.IsType<System.Windows.Controls.Button>(window.FindName("CancelButton"));
            return button.IsCancel;
        });
        Assert.True(isCancel);
    }

    [Fact]
    public void T026_ImportWindow_StartsCenteredOnOwner()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var location = ui.Invoke(() => new ImportWindow(vm, CreateLocalization()).WindowStartupLocation);
        Assert.Equal(WindowStartupLocation.CenterOwner, location);
    }

    [Fact]
    public void T026_ImportWindow_NotInTaskbar()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var inTaskbar = ui.Invoke(() => new ImportWindow(vm, CreateLocalization()).ShowInTaskbar);
        Assert.False(inTaskbar);
    }

    // T055 RED: Esc on an idle window has no enabled IsCancel button to click, so it must close the window itself.
    [Fact]
    public void T055_Esc_ClosesIdleImportWindow()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));
        Assert.True(ui.Invoke(() => window.IsVisible), "Precondition: window is shown.");

        RaiseEscape(ui, window);

        var visible = ui.Invoke(() => window.IsVisible);
        Assert.False(visible, "Esc must close an idle ImportWindow (T055).");
    }

    // T055 guard: during a running import Esc only cancels the run; the window stays open (existing behaviour).
    [Fact]
    public async Task T055_Esc_DuringRunningImport_KeepsWindowOpen()
    {
        using var ui = new UiSession();
        var library = new BlockingImportLibrary();
        var vm = new ImportViewModel(library);
        ui.Invoke(() =>
        {
            vm.AddFiles(new[] { "C:/in/first.turtheme", "C:/in/second.turtheme" });
            return true;
        });
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));

        var run = vm.StartAsync();
        try
        {
            Assert.True(library.Started.Wait(TimeSpan.FromSeconds(10)), "Fake library must receive the first item.");
            WaitForNode(ui, window, "Imp.Cancel", n => n.IsEnabled, TimeSpan.FromSeconds(5));

            RaiseEscape(ui, window);

            var visible = ui.Invoke(() => window.IsVisible);
            Assert.True(visible, "Esc during a running import must not close the window (T055).");
        }
        finally
        {
            library.Release.Set();
            await run.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    // Raises a KeyDown(Escape) routed event on the window itself (no OS input).
    private static void RaiseEscape(UiSession ui, Window window) =>
        ui.Invoke(() =>
        {
            var source = PresentationSource.FromVisual(window);
            Assert.True(source is not null, "Window must have a PresentationSource after Show.");
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, Key.Escape)
            {
                RoutedEvent = Keyboard.KeyDownEvent,
            };
            window.RaiseEvent(args);
            return true;
        });

    private static IReadOnlyList<UiNode> Walk(UiSession ui, Window window) =>
        ui.Invoke(() => UiTree.Walk(window));

    private static UiNode FindNode(IReadOnlyList<UiNode> nodes, string id)
    {
        var node = nodes.FirstOrDefault(n => n.AutomationId == id);
        Assert.True(node is not null, $"{id} must exist in the Imp window tree (S09 6.2).");
        return node!;
    }

    // Polls on the test thread (no UI access) until the node satisfies the predicate or the timeout elapses.
    private static UiNode WaitForNode(UiSession ui, Window window, string id, Func<UiNode, bool> predicate, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var node = FindNode(Walk(ui, window), id);
            if (predicate(node) || clock.Elapsed >= timeout)
            {
                return node;
            }

            Thread.Sleep(20);
        }
    }

    private static LocalizationService CreateLocalization() =>
        new(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = "en" });

    private static string FindRepoLangDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "lang");
            }
        }

        throw new FileNotFoundException("Repo lang/en.json not found above the test output folder.");
    }

    // Fake library: first ImportFile call signals Started and blocks until Release, so the run stays in progress.
    private sealed class BlockingImportLibrary : IImportLibrary
    {
        public ManualResetEventSlim Started { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);

        public bool IsDuplicate(string path) => false;

        public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy)
        {
            Started.Set();
            Release.Wait(TimeSpan.FromSeconds(10));
            return new ThemeImportOutcome(ThemeImportStatus.Imported, null, null);
        }
    }

    // Fake picker: records direct-picker use; a non-empty answer would import through the old path.
    private sealed class RecordingImportPicker : IThemeFilePicker
    {
        public int PickCalls { get; private set; }

        public IReadOnlyList<string> PickImportFiles()
        {
            PickCalls++;
            return new[] { "C:/in/direct.turtheme" };
        }

        public string? PickImportFolder() => null;

        public ThemeExportTarget? PickExportTarget(string themeName) => null;
    }

    // Fake Imp opener: records every ShowImport call from Thm.Import.
    private sealed class RecordingImportWindowOpener : IImportWindowOpener
    {
        public int Calls { get; private set; }

        public void ShowImport() => Calls++;
    }

    // T984: shared DialogFrame look (user decision 2026-12-25, mock sheet3). Frame tests below.

    private static Button FrameBtn(Window w, string id)
    {
        var hit = Descendants<Button>(w).Single(b => AutomationProperties.GetAutomationId(b) == id);
        return hit;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var hit in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return hit;
        }
    }

    private static void FrameClick(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, b));

    // T984 RED: no system title bar, rail+header frame, grown sizes (+60 width / +60 height), resizable chrome kept.
    [Fact]
    public void T984_ImportWindow_HasDialogFrame_NoSystemTitleBar_GrownSizes()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));
        var s = ui.Invoke(() =>
        {
            var close = FrameBtn(window, "Win.Close");
            var chrome = WindowChrome.GetWindowChrome(window);
            return (
                WindowStyle: window.WindowStyle,
                Close: close is not null,
                CloseName: AutomationProperties.GetName(close),
                Width: window.Width,
                Height: window.Height,
                MinWidth: window.MinWidth,
                MinHeight: window.MinHeight,
                ResizeBorder: chrome.ResizeBorderThickness);
        });
        // ImportWindow.xaml:6 600x480 Min 480x360; DialogFrame.Apply adds 60/60 (rail 58 + 2x1 border, header 56 + line 2 + 2x1).
        Assert.Equal(WindowStyle.None, s.WindowStyle);
        Assert.True(s.Close);
        Assert.Equal(CreateLocalization().Get("common.close.btn"), s.CloseName);
        Assert.Equal((660d, 540d, 540d, 420d), (s.Width, s.Height, s.MinWidth, s.MinHeight));
        Assert.Equal(new Thickness(6), s.ResizeBorder);
    }

    // T984 RED: Win.Close click must equal the old system close: window closes, Closed handler runs _vm.Cancel().
    [Fact]
    public void T984_ImportWindow_WinClose_MatchesSystemClose_CancelRuns()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var closed = false;
        var window = ui.ShowOffscreen(() =>
        {
            var w = new ImportWindow(vm, CreateLocalization());
            w.Closed += (_, _) => closed = true;
            return w;
        });
        ui.Invoke(() => { FrameClick(FrameBtn(window, "Win.Close")); return true; });
        // The ctor wires Closed += _vm.Cancel (ImportWindow.xaml.cs:30); the frame close button calls window.Close,
        // so Closed firing here proves the same Cancel path the old system close button ran.
        Assert.True(ui.Invoke(() => closed), "Win.Close must close the window and run the Closed -> Cancel path.");
        Assert.False(ui.Invoke(() => window.IsVisible));
    }

    // T984 RED: secondary buttons use the shared off fill/ink via live resource references; main button uses S20.Btn.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T984_ImportWindow_SecondaryButtons_UseThemedOffFillAndInk(ThemeMode mode)
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() =>
        {
            var w = new ImportWindow(vm, CreateLocalization());
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        var s = ui.Invoke(() =>
        {
            var file = (Button)window.FindName("FileButton");
            var folder = (Button)window.FindName("FolderButton");
            var cancel = (Button)window.FindName("CancelButton");
            var start = (Button)window.FindName("StartButton");
            return (
                FileFill: ReferenceEquals(file.Background, window.FindResource("S18.Br.BtnOffFill")),
                FileInk: ReferenceEquals(file.Foreground, window.FindResource("S18.Br.FF000000")),
                FolderFill: ReferenceEquals(folder.Background, window.FindResource("S18.Br.BtnOffFill")),
                FolderInk: ReferenceEquals(folder.Foreground, window.FindResource("S18.Br.FF000000")),
                CancelFill: ReferenceEquals(cancel.Background, window.FindResource("S18.Br.BtnOffFill")),
                CancelInk: ReferenceEquals(cancel.Foreground, window.FindResource("S18.Br.FF000000")),
                StartStyle: ReferenceEquals(start.Style, window.FindResource("S20.Btn")));
        });
        Assert.True(s.FileFill && s.FileInk && s.FolderFill && s.FolderInk && s.CancelFill && s.CancelInk,
            "File/Folder/Cancel buttons must use S18.Br.BtnOffFill fill and S18.Br.FF000000 ink (T984).");
        Assert.True(s.StartStyle, "StartButton must use the shared S20.Btn style (T984).");
    }

    // T984: off-screen PNG of both themes for visual check against MOCK/out/sheet3.png.
    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void T984_ImportWindow_Renders_Png(ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(FindRepoRoot(), "work", "t984");
        Directory.CreateDirectory(dir);
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        ui.Invoke(() =>
        {
            vm.AddFiles(new[] { "C:/in/sample.turtheme" });
            return true;
        });
        var window = ui.ShowOffscreen(() =>
        {
            var w = new ImportWindow(vm, CreateLocalization());
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        var file = Path.Combine(dir, $"import-window-{name}.png");
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(file);
            png.Save(stream);
            return true;
        });
        Assert.True(new FileInfo(file).Length > 1000, file);
    }

    private static bool HasRailGlyph(Window window, string glyph) =>
        Descendants<TextBlock>(window).Any(t => t.Text == glyph && Equals(t.FontFamily, window.FindResource("IconFont")));

    // T1010: rail shows the arrow-import icon F15A.
    [Fact]
    public void T1010_ImportWindow_RailShowsImportGlyph()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));
        Assert.True(ui.Invoke(() => HasRailGlyph(window, "\uF15A")), "Rail glyph F15A in IconFont expected.");
    }

    // T1010: secondary buttons = DialogWindow secondary button (S20.Btn template: no border, radius 4; 19 px; 40 high).
    [Fact]
    public void T1010_ImportWindow_SecondaryButtons_MatchDialogShape()
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var window = ui.ShowOffscreen(() => new ImportWindow(vm, CreateLocalization()));
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var style = window.FindResource("S20.Btn");
            foreach (var name in new[] { "FileButton", "FolderButton", "CancelButton", "StartButton" })
            {
                var b = (Button)window.FindName(name);
                Assert.Same(style, b.Style);
                Assert.Equal((19d, 40d, 40d), (b.FontSize, b.Height, b.ActualHeight));
                Assert.True(b.ActualWidth >= 120d);
            }

            // Idle: Cancel is disabled and must still look disabled; File is enabled.
            Assert.True(((Button)window.FindName("CancelButton")).Opacity < 1d);
            Assert.Equal(1d, ((Button)window.FindName("FileButton")).Opacity);
            return true;
        });
    }

    // T1010: no button label is clipped in any language, at the minimum window width.
    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("sk")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void T1010_ImportWindow_ButtonLabelsNotClipped(string tag)
    {
        using var ui = new UiSession();
        var vm = new ImportViewModel(new BlockingImportLibrary());
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = tag });
        var window = ui.ShowOffscreen(() =>
        {
            var w = new ImportWindow(vm, loc);
            w.Width = w.MinWidth;
            return w;
        });
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            foreach (var name in new[] { "FileButton", "FolderButton", "CancelButton", "StartButton" })
            {
                var b = (Button)window.FindName(name);
                var text = new FormattedText((string)b.Content, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch), b.FontSize, Brushes.Black, 1d);
                Assert.True(b.ActualWidth >= text.Width + 32d, $"{tag} {name} label touches the button edges: {b.ActualWidth} vs {text.Width}, min {b.MinWidth}, font {b.FontFamily}");
                var right = b.TranslatePoint(new Point(b.ActualWidth, 0), window).X;
                Assert.True(right <= window.ActualWidth, $"{tag} {name} leaves the window.");
            }

            return true;
        });
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) return dir.FullName;
        }

        throw new FileNotFoundException("lang/en.json not found above the test output folder.");
    }
}
