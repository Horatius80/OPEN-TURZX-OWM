// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S09 sec 7.1 (SImp, F29), acceptance A21/A25. Tier-1 harness: off-screen non-activating window,
// UIA patterns only (Invoke/Toggle/Name). No input emulation, no screen capture, no ShowDialog.
[Collection("Views")]
public class SettingsImportViewTests
{
    private const string FileId = "SImp.File";
    private const string PreviewId = "SImp.Preview";
    private const string ConfirmId = "SImp.Confirm";
    private const string CancelId = "SImp.Cancel";
    private const string ErrorText = "could not import";

    [Fact]
    public void SImp_IdsPresentRegisteredNamed_PreviewListsOneItemPerRow_WithToggle()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow("brightness", "80", "60"),
            new SettingsImportRow("rotation", "0", "90")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));

        var nodes = ui.Invoke(() => UiTree.Walk(window));
        var ids = nodes.Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal);
        var required = new[] { FileId, PreviewId, ConfirmId, CancelId };
        Assert.Empty(required.Where(id => !ids.Contains(id)).ToList());

        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        Assert.Empty(required.Where(id => !registry.Contains(id)).ToList());

        var unnamed = nodes.Where(n => required.Contains(n.AutomationId) && string.IsNullOrWhiteSpace(n.Name)).ToList();
        Assert.Empty(unnamed);

        var preview = ui.Invoke(() =>
        {
            var all = Descendants(FindPeerOrFail(window, PreviewId));
            var items = all.Count(p => p.GetAutomationControlType() == AutomationControlType.ListItem);
            var checkBoxes = all.Where(p => p.GetAutomationControlType() == AutomationControlType.CheckBox).ToList();
            var toggles = checkBoxes.Count(p => p.GetPattern(PatternInterface.Toggle) is IToggleProvider);
            var text = string.Join("\n", all.Select(p => p.GetName() ?? string.Empty));
            return (Items: items, CheckBoxes: checkBoxes.Count, Toggles: toggles, Text: text);
        });

        Assert.Equal(2, preview.Items);
        Assert.Equal(2, preview.CheckBoxes);
        Assert.Equal(2, preview.Toggles);
        Assert.Contains("brightness", preview.Text);
        Assert.Contains("80", preview.Text);
        Assert.Contains("60", preview.Text);
        Assert.Contains("rotation", preview.Text);
        Assert.Contains("90", preview.Text);
    }

    [Fact]
    public void SImp_UnreadableFile_ShowsInlineError_AndConfirmDisabled()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(new SettingsImportPreview(false, ErrorText, new List<SettingsImportRow>()));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-garbage.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));

        var nodes = ui.Invoke(() => UiTree.Walk(window));
        var errorNodes = nodes.Where(n => n.Name.Contains(ErrorText, StringComparison.OrdinalIgnoreCase) && !n.IsOffscreen).ToList();
        Assert.NotEmpty(errorNodes);

        var confirm = nodes.SingleOrDefault(n => n.AutomationId == ConfirmId);
        Assert.True(confirm is not null, $"{ConfirmId} must be present (S09 sec 7.1).");
        Assert.False(confirm!.IsEnabled);
        Assert.Equal(0, source.ApplyCount);
    }

    [Fact]
    public void SImp_CancelInvoked_AppliesNothing()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));

        UiNavigation.InvokeControl(ui, window, CancelId);

        Assert.Equal(0, source.ApplyCount);
        Assert.Empty(source.AppliedRows);
    }

    [Fact]
    public void SImp_UntickRowTwo_ThenConfirm_AppliesOnceWithoutThatField()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow("brightness", "80", "60"),
            new SettingsImportRow("rotation", "0", "90"),
            new SettingsImportRow("flip", "0", "2")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));

        var toggleState = ui.Invoke(() =>
        {
            var checkBoxes = Descendants(FindPeerOrFail(window, PreviewId))
                .Where(p => p.GetAutomationControlType() == AutomationControlType.CheckBox)
                .ToList();
            Assert.Equal(3, checkBoxes.Count);
            var toggle = checkBoxes[1].GetPattern(PatternInterface.Toggle) as IToggleProvider;
            Assert.True(toggle is not null, "Preview row checkbox must expose the UIA Toggle pattern (S09 R1).");
            toggle!.Toggle();
            return toggle.ToggleState;
        });
        Assert.Equal(ToggleState.Off, toggleState);

        UiNavigation.InvokeControl(ui, window, ConfirmId);

        Assert.Equal(1, source.ApplyCount);
        Assert.Equal(new[] { "brightness", "flip" }, source.AppliedRows.Select(r => r.Field).ToArray());
    }

    // T026 RED: dialog conventions. Windows are built with ui.Invoke (not ShowOffscreen, which forces Manual startup).
    [Fact]
    public void T026_SettingsImportWindow_CancelButtonIsCancel()
    {
        using var ui = new UiSession();
        var vm = new SettingsImportViewModel(new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60"))));
        var isCancel = ui.Invoke(() =>
        {
            var window = new SettingsImportWindow(vm, CreateLocalization());
            var button = Assert.IsType<System.Windows.Controls.Button>(window.FindName("CancelButton"));
            return button.IsCancel;
        });
        Assert.True(isCancel);
    }

    [Fact]
    public void T026_SettingsImportWindow_StartsCenteredOnOwner()
    {
        using var ui = new UiSession();
        var vm = new SettingsImportViewModel(new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60"))));
        var location = ui.Invoke(() => new SettingsImportWindow(vm, CreateLocalization()).WindowStartupLocation);
        Assert.Equal(WindowStartupLocation.CenterOwner, location);
    }

    [Fact]
    public void T026_SettingsImportWindow_NotInTaskbar()
    {
        using var ui = new UiSession();
        var vm = new SettingsImportViewModel(new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60"))));
        var inTaskbar = ui.Invoke(() => new SettingsImportWindow(vm, CreateLocalization()).ShowInTaskbar);
        Assert.False(inTaskbar);
    }

    private static SettingsImportPreview Readable(params SettingsImportRow[] rows) =>
        new(true, string.Empty, rows);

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

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) return dir.FullName;
        }

        throw new FileNotFoundException("lang/en.json not found above the test output folder.");
    }

    // Must run on the STA thread.
    private static AutomationPeer FindPeerOrFail(Window window, string id)
    {
        window.UpdateLayout();
        var root = UIElementAutomationPeer.CreatePeerForElement(window);
        var peer = root is null ? null : FindPeer(root, id);
        Assert.True(peer is not null, $"{id} must be present on the SImp window (S09 sec 7.1).");
        return peer!;
    }

    private static AutomationPeer? FindPeer(AutomationPeer peer, string id)
    {
        if (peer.GetAutomationId() == id)
        {
            return peer;
        }

        peer.ResetChildrenCache();
        var children = peer.GetChildren();
        if (children is null)
        {
            return null;
        }

        foreach (var child in children)
        {
            var hit = FindPeer(child, id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }

    // Must run on the STA thread. Returns every peer below root (root excluded).
    private static List<AutomationPeer> Descendants(AutomationPeer root)
    {
        var result = new List<AutomationPeer>();
        root.ResetChildrenCache();
        var children = root.GetChildren();
        if (children is null)
        {
            return result;
        }

        foreach (var child in children)
        {
            result.Add(child);
            result.AddRange(Descendants(child));
        }

        return result;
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
    public void T984_SettingsImportWindow_HasDialogFrame_NoSystemTitleBar_GrownSizes()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));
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
        // SettingsImportWindow.xaml:6 560x460 Min 480x360; DialogFrame.Apply adds 60/60.
        Assert.Equal(WindowStyle.None, s.WindowStyle);
        Assert.True(s.Close);
        Assert.Equal(CreateLocalization().Get("common.close.btn"), s.CloseName);
        Assert.Equal((620d, 520d, 540d, 420d), (s.Width, s.Height, s.MinWidth, s.MinHeight));
        Assert.Equal(new Thickness(6), s.ResizeBorder);
    }

    // T984 RED: Win.Close click just closes (no apply); equals the old system close behaviour for this window.
    [Fact]
    public void T984_SettingsImportWindow_WinClose_ClosesWithoutApplying()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));
        ui.Invoke(() => { FrameClick(FrameBtn(window, "Win.Close")); return true; });
        Assert.False(ui.Invoke(() => window.IsVisible));
        Assert.Equal(0, source.ApplyCount);
        Assert.Empty(source.AppliedRows);
    }

    // T984 RED: secondary buttons use the shared off fill/ink via live resource references; main button uses S20.Btn.
    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void T984_SettingsImportWindow_SecondaryButtons_UseThemedOffFillAndInk(ThemeMode mode)
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() =>
        {
            var w = new SettingsImportWindow(vm, CreateLocalization());
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        var s = ui.Invoke(() =>
        {
            var cancel = (Button)window.FindName("CancelButton");
            var confirm = (Button)window.FindName("ConfirmButton");
            return (
                CancelFill: ReferenceEquals(cancel.Background, window.FindResource("S18.Br.BtnOffFill")),
                CancelInk: ReferenceEquals(cancel.Foreground, window.FindResource("S18.Br.FF000000")),
                ConfirmStyle: ReferenceEquals(confirm.Style, window.FindResource("S20.Btn")));
        });
        Assert.True(s.CancelFill && s.CancelInk,
            "CancelButton must use S18.Br.BtnOffFill fill and S18.Br.FF000000 ink (T984).");
        Assert.True(s.ConfirmStyle, "ConfirmButton must use the shared S20.Btn style (T984).");
    }

    // T984: off-screen PNG of both themes for visual check against MOCK/out/sheet3.png.
    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void T984_SettingsImportWindow_Renders_Png(ThemeMode mode, string name)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(FindRepoRoot(), "work", "t984");
        Directory.CreateDirectory(dir);
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow("brightness", "80", "60"),
            new SettingsImportRow("rotation", "0", "90")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() =>
        {
            var w = new SettingsImportWindow(vm, CreateLocalization());
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        var file = Path.Combine(dir, $"settings-import-window-{name}.png");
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

    // T1046: row checkbox uses the shared S21.Check style (CheckS21.xaml) so the tick is visible in dark; include state still follows.
    [Fact]
    public void T1046_SettingsImportWindow_RowCheckBoxes_UseS21CheckStyle()
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(
            new SettingsImportRow("brightness", "80", "60"),
            new SettingsImportRow("rotation", "0", "90")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var window = ui.ShowOffscreen(() => new SettingsImportWindow(vm, CreateLocalization()));
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var style = window.FindResource("S21.Check");
            var boxes = Descendants<CheckBox>(window).ToList();
            Assert.Equal(2, boxes.Count);
            foreach (var b in boxes)
            {
                Assert.Same(style, b.Style);
                Assert.NotNull(b.IsChecked);
            }
            return true;
        });
    }

    // T1010: rail shows the arrow-import icon F15A; Cancel = DialogWindow secondary button, same height as Confirm.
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
    public void T1010_SettingsImportWindow_ImportGlyph_DialogShapeButtons_NotClipped(string tag)
    {
        using var ui = new UiSession();
        var source = new FakeSettingsImportSource(Readable(new SettingsImportRow("brightness", "80", "60")));
        var vm = new SettingsImportViewModel(source);
        vm.Load("fake-legacy.bin");
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = FindRepoLangDir(), Setting = tag });
        var window = ui.ShowOffscreen(() =>
        {
            var w = new SettingsImportWindow(vm, loc);
            w.Width = w.MinWidth;
            return w;
        });
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            Assert.True(
                Descendants<TextBlock>(window).Any(t => t.Text == "\uF15A" && Equals(t.FontFamily, window.FindResource("IconFont"))),
                "Rail glyph F15A in IconFont expected.");
            var style = window.FindResource("S20.Btn");
            foreach (var name in new[] { "ConfirmButton", "CancelButton" })
            {
                var b = (Button)window.FindName(name);
                Assert.Same(style, b.Style);
                Assert.Equal((19d, 40d, 40d), (b.FontSize, b.Height, b.ActualHeight));
                Assert.True(b.ActualWidth >= 120d);
                var text = new FormattedText((string)b.Content, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch), b.FontSize, Brushes.Black, 1d);
                Assert.True(b.ActualWidth >= text.Width + 32d, $"{tag} {name} label touches the button edges: {b.ActualWidth} vs {text.Width}, min {b.MinWidth}, font {b.FontFamily}");
                Assert.True(b.TranslatePoint(new Point(b.ActualWidth, 0), window).X <= window.ActualWidth, $"{tag} {name} leaves the window.");
            }

            return true;
        });
    }

    private sealed class FakeSettingsImportSource : ISettingsImportSource
    {
        private readonly SettingsImportPreview _preview;

        public FakeSettingsImportSource(SettingsImportPreview preview)
        {
            _preview = preview;
        }

        public int ApplyCount { get; private set; }

        public IReadOnlyList<SettingsImportRow> AppliedRows { get; private set; } = new List<SettingsImportRow>();

        public SettingsImportPreview Preview(string path) => _preview;

        public void Apply(IReadOnlyList<SettingsImportRow> rows)
        {
            ApplyCount++;
            AppliedRows = rows;
        }
    }
}
