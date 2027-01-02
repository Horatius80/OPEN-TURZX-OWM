// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// T060 visual evidence: themed DialogWindow with long/short messages. On demand: OPENTURZX_SCREENSHOT_DIR=<dir>.
// T237 adds Dlg.Confirm/Dlg.Error short, About and NewTheme dark+light with measured sizes; a .measure.txt sidecar per shot.
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class T060DialogShotTests
{
    private const string Path120 = @"C:\Users\operator\AppData\Local\OpenTURZX\Themes\Imported\VeryLongThemeFolderName_0123456789\Assets\Backgrounds\background_wide_1920x480_final.png";

    private static readonly string LongError =
        "OpenTURZX could not finish loading the theme because an unexpected error occurred while reading the background asset. " +
        "The file at " + Path120 + " could not be decoded; the image header is damaged or the file was truncated during the copy. " +
        "The previous theme has been restored and your layout was not changed. Please check that the drive is still connected and has free space, then import the theme again. " +
        "If the problem persists, copy the details below and attach them to a bug report. Exception: System.IO.InvalidDataException: Bad PNG chunk CRC at offset 0x0001F3A2 (stream length 98304 bytes).";

    private static LocalizationService Loc(string language = "en")
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = language });
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in All<T>(c)) yield return x;
    }

    private static string Hex(Brush? b) => b is SolidColorBrush s ? $"#{s.Color.R:X2}{s.Color.G:X2}{s.Color.B:X2}" : "none";

    private static bool InScrollViewer(DependencyObject element)
    {
        for (var p = LogicalTreeHelper.GetParent(element); p is not null; p = LogicalTreeHelper.GetParent(p))
            if (p is ScrollViewer) return true;
        return false;
    }

    // Renders the window to PNG, measures sizes/buttons/text colours into a sidecar, asserts no trimmed or clipped text.
    private static void ShotWindow(Func<Window> make, ThemeMode mode, string file, Action<Window>? sizeAssert, bool scrolls = false)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        Assert.False(string.IsNullOrWhiteSpace(dir));
        Directory.CreateDirectory(dir!);
        using var ui = new UiSession();
        var w = ui.ShowOffscreen(() => { var x = make(); ThemeManager.Apply(mode, x.Resources); return x; });
        var path = Path.Combine(dir!, file);
        var (trimmed, measure) = ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            w.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(w);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
            var bad = new List<string>();
            var lines = new List<string> { $"window {w.GetType().Name} Width={w.Width} Height={w.Height} Actual={w.ActualWidth:0.#}x{w.ActualHeight:0.#} bg={Hex(w.Background)}" };
            var content = (FrameworkElement)w.Content;
            foreach (var tb in All<TextBlock>(w))
            {
                if (!tb.IsVisible || string.IsNullOrEmpty(tb.Text)) continue;
                if (tb.Text.StartsWith("[!", StringComparison.Ordinal)) bad.Add("missing-key:" + tb.Text);
                if (tb.TextTrimming != TextTrimming.None && tb.DesiredSize.Width > tb.ActualWidth + 0.5) bad.Add("trimmed-w:" + tb.Text[..Math.Min(20, tb.Text.Length)]);
                var r = tb.TransformToAncestor(content).TransformBounds(new Rect(0, 0, tb.ActualWidth, tb.ActualHeight));
                // A scrolling list holds text below the visible area; only its width can be cut.
                var below = r.Bottom > content.ActualHeight + 0.5 && !(scrolls && InScrollViewer(tb));
                if (below || r.Right > content.ActualWidth + 0.5) bad.Add("clipped:" + tb.Text[..Math.Min(20, tb.Text.Length)]);
                lines.Add($"text '{tb.Text[..Math.Min(24, tb.Text.Length)]}' fg={Hex(tb.Foreground)} x={r.X:0}..{r.Right:0} y={r.Y:0}..{r.Bottom:0}");
            }
            foreach (var b in All<Button>(w))
            {
                if (!b.IsVisible) continue;
                var r = b.TransformToAncestor(content).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));
                lines.Add($"button '{(b.Content?.ToString() ?? "")[..Math.Min(20, (b.Content?.ToString() ?? "").Length)]}' x={r.X:0}..{r.Right:0} y={r.Y:0}..{r.Bottom:0} w={r.Width:0} h={r.Height:0} fill={Hex(b.Background)}");
            }
            Assert.True(w.ActualWidth > 0 && w.ActualHeight > 0, "window has no layout size");
            sizeAssert?.Invoke(w);
            return (bad, lines);
        });
        File.WriteAllLines(Path.ChangeExtension(path, ".measure.txt"), measure);
        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 0);
        Assert.Empty(trimmed);
    }

    // Title and message are lang keys (DialogWindow.Create resolves them).
    private static void Shot(string id, string titleKey, string msgKey, ThemeMode mode, string file) =>
        ShotWindow(() => DialogWindow.Create(new ConfirmRequest(id, titleKey, msgKey, DialogButton.Ok), Loc(), mode), mode, file, null);

    // Literal text goes through CreateError/CreateNotice/CreateConfirm, which do not look up keys.
    private static void ShotLiteral(Func<string, string, LocalizationService, ThemeMode, DialogWindow> create, string msg, ThemeMode mode, string file) =>
        ShotWindow(() => create("OpenTURZX", msg, Loc(), mode), mode, file, null);

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void ErrorLong(ThemeMode m, string n) => ShotLiteral(DialogWindow.CreateError, LongError, m, $"T060-error-long-{n}.png");

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void Notice(ThemeMode m, string n) => ShotLiteral(DialogWindow.CreateNotice, "Desktop shortcut created.", m, $"T060-notice-{n}.png");

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void ConfirmLong(ThemeMode m, string n) => ShotLiteral(DialogWindow.CreateConfirm,
        "Forget the selected device and all of its saved settings? This removes the device from your list and cannot be undone. Its active layout will switch back to the default layout afterwards.", m, $"T060-confirm-long-{n}.png");

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void ConfirmShort(ThemeMode m, string n) => Shot("Dlg.Confirm", "dlg.confirm.wxkey.title", "dlg.confirm.wxkey.msg", m, $"T237-confirm-short-{n}.png");

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void ErrorShort(ThemeMode m, string n) => ShotLiteral(DialogWindow.CreateError, "Could not save the theme.", m, $"T237-error-short-{n}.png");

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void About(ThemeMode m, string n) => ShotWindow(() => new AboutWindow(), m, $"T237-about-{n}.png", w =>
    {
        // user decision 2026-12-25 (T983): shared DialogFrame replaces the system title bar and adds
        // 60 px width (58 rail + 2x1 border) and 60 px height (56 header + 2 line + 2x1 border).
        Assert.Equal(700, w.Width);
        Assert.Equal(680, w.Height);
    });

    // T1579: approved pictures T1577 (cs).
    private static void InCzech(Action shot)
    {
        var previous = InfoLoc.Shared;
        try
        {
            InfoLoc.Shared = Loc("cs");
            shot();
        }
        finally
        {
            InfoLoc.Shared = previous;
        }
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void AboutChangelogButton(ThemeMode m, string n) => InCzech(() => ShotWindow(
        () => new AboutWindow { DataContext = new InfoLoc(), Title = InfoLoc.Shared!.Get("nav.about.label") }, m, $"T1579-about-changelog-{n}.png", null));

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void ChangelogHistory(ThemeMode m, string n) => InCzech(() => ShotWindow(
        () =>
        {
            var w = new AboutWindow { DataContext = new InfoLoc() };
            w.ShowHistory();
            return w;
        }, m, $"T1579-changelog-window-{n}.png", null, scrolls: true));

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void MissingFonts(ThemeMode m, string n) => ShotWindow(() =>
        new MissingFontsWindow("Demo", new[] { "RACE SPACE", "Mystery Font" }, new NoFonts(),
            Path.Combine(Path.GetTempPath(), "t983-fonts-" + Guid.NewGuid().ToString("N")), _ => Array.Empty<byte>()),
        m, $"T983-missingfonts-{n}.png", w =>
        {
            // user decision 2026-12-25 (T983): DialogFrame adds 60 px width/height to the old 760x460 (min 760x360).
            Assert.Equal(820, w.Width);
            Assert.Equal(520, w.Height);
            Assert.Equal(820, w.MinWidth);
            Assert.Equal(420, w.MinHeight);
        });

    private sealed class NoFonts : OpenTurzx.Core.Render.IFontCatalog
    {
        public bool IsInstalled(string family) => false;

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void NewTheme(ThemeMode m, string n) => ShotWindow(() => new NewThemeDialog(), m, $"T237-newtheme-{n}.png", w =>
    {
        Assert.Equal(440, w.Width);
        Assert.True(w.ActualHeight > 0);
        var ok = All<Button>(w).Single(b => b.Name == "OkBtn");
        var cancel = All<Button>(w).Single(b => b.Name == "CancelBtn");
        Assert.NotEqual(Hex(ok.Background), Hex(cancel.Background));
        Assert.Equal(m == ThemeMode.Dark ? "#2B2B2B" : "#FFFFFF", Hex(cancel.Background));
    });
}
