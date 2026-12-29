// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T060 RED: themed, wrapped, bounded dialogs + Notice variant. Off-screen, no OS input.
[Collection("Views")]
public class DialogT060Tests
{
    private static readonly Color DarkBg = Color.FromRgb(0x20, 0x20, 0x20);
    private static readonly Color LightBg = Color.FromRgb(0xF7, 0xF7, 0xF7);

    private static readonly string LongWords = string.Join(" ", Enumerable.Repeat("lorem ipsum dolor", 40));

    // ---- helpers ----
    private static (LocalizationService Loc, string Msg) Loc(string message)
    {
        var dir = Path.Combine(Path.GetTempPath(), "t060-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["_meta.tag"] = "en", ["t060.title"] = "T060 title", ["t060.msg"] = message,
        });
        File.WriteAllText(Path.Combine(dir, "en.json"), json);
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = FindLangDir(), UserDir = dir, Setting = "en" });
        return (loc, message);
    }

    private static string FindLangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        }
        throw new FileNotFoundException("lang/en.json not found");
    }

    private static ConfirmRequest Req(string id = "Dlg.Confirm") =>
        new(id, "t060.title", "t060.msg", DialogButton.Ok);

    private static Window ShowText(UiSession ui, string message, ThemeMode theme = ThemeMode.Light, string id = "Dlg.Confirm")
    {
        var (loc, _) = Loc(message);
        var w = ui.ShowOffscreen(() => DialogWindow.Create(Req(id), loc, theme));
        Flush(ui, w);
        return w;
    }

    private static void Flush(UiSession ui, Window w) =>
        ui.Invoke(() => { w.UpdateLayout(); w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });

    private static T? Find<T>(DependencyObject root, Func<T, bool> pred) where T : DependencyObject
    {
        if (root is T t && pred(t)) return t;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = Find(VisualTreeHelper.GetChild(root, i), pred);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static Button? Btn(Window w, string id) =>
        Find<Button>(w, b => AutomationProperties.GetAutomationId(b) == id);

    private static TextBlock? MsgBlock(Window w, string message) =>
        Find<TextBlock>(w, t => AutomationProperties.GetName(t) == message);

    private static List<Button> Buttons(Window w)
    {
        var list = new List<Button>();
        void Rec(DependencyObject o)
        {
            if (o is Button b) list.Add(b);
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) Rec(VisualTreeHelper.GetChild(o, i));
        }
        Rec(w);
        return list;
    }

    private static bool ButtonInsideWindow(Window w, Button b)
    {
        var r = b.TransformToAncestor(w).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));
        return b.IsVisible && r.Top >= 0 && r.Bottom <= w.ActualHeight + 0.5 && r.Right <= w.ActualWidth + 0.5;
    }

    private static void AssertWrapsAndFits(UiSession ui, string message)
    {
        var w = ShowText(ui, message);
        var s = ui.Invoke(() =>
        {
            var tb = MsgBlock(w, message);
            var ok = Btn(w, "Dlg.Confirm.Ok");
            return (Found: tb is not null, Wrap: tb?.TextWrapping, Trim: tb?.TextTrimming,
                W: w.ActualWidth, H: w.ActualHeight, MaxH: w.MaxHeight,
                TextW: tb?.DesiredSize.Width ?? 0, TextAW: tb?.ActualWidth ?? 0,
                OkIn: ok is not null && ButtonInsideWindow(w, ok));
        });
        Assert.True(s.Found, "message TextBlock (AutomationProperties.Name == message) must exist");
        Assert.Equal(TextWrapping.Wrap, s.Wrap);
        Assert.Equal(TextTrimming.None, s.Trim);
        Assert.True(s.W <= 640.5, $"width {s.W} must be <= MaxWidth 640");
        Assert.True(s.TextW <= s.W, $"text width {s.TextW} must fit window {s.W} (no horizontal clip)");
        Assert.True(s.H <= 480.5, $"height {s.H} must be <= 480");
        Assert.True(s.OkIn, "Ok button must stay visible inside the window");
    }

    [Fact]
    public void LongTextWithSpaces_WrapsAndKeepsButtonsVisible()
    {
        using var ui = new UiSession();
        AssertWrapsAndFits(ui, LongWords);
    }

    [Fact]
    public void LongNoSpaceWord_WrapsWithoutHorizontalClip()
    {
        using var ui = new UiSession();
        AssertWrapsAndFits(ui, new string('W', 500));
    }

    [Fact]
    public void CjkText_WrapsWithinMaxWidth()
    {
        using var ui = new UiSession();
        AssertWrapsAndFits(ui, new string('\u6F22', 200));
    }

    [Fact]
    public void VeryLongText_CapsHeightScrollsAndKeepsButtons()
    {
        using var ui = new UiSession();
        var message = string.Join(" ", Enumerable.Repeat("word", 1000));
        var w = ShowText(ui, message);
        var s = ui.Invoke(() =>
        {
            var tb = MsgBlock(w, message);
            var sv = tb is null ? null : FindAncestor<ScrollViewer>(tb);
            var ok = Btn(w, "Dlg.Confirm.Ok");
            return (H: w.ActualHeight, Scroll: sv?.ScrollableHeight ?? 0, SvFound: sv is not null,
                OkIn: ok is not null && ButtonInsideWindow(w, ok));
        });
        Assert.Equal(480.0, s.H, 1);
        Assert.True(s.SvFound, "message must live in a ScrollViewer");
        Assert.True(s.Scroll > 0, "ScrollViewer must scroll for very long text");
        Assert.True(s.OkIn, "Ok button must stay inside the window when text scrolls");
    }

    [Theory]
    [InlineData("")]
    [InlineData("OK")]
    public void EmptyAndShortText_WidthBetweenMinAndMax(string message)
    {
        using var ui = new UiSession();
        var w = ShowText(ui, message);
        var width = ui.Invoke(() => w.ActualWidth);
        Assert.InRange(width, 320.0, 640.5);
        Assert.Equal(480.0, ui.Invoke(() => w.MaxHeight));
    }

    private static T? FindAncestor<T>(DependencyObject o) where T : DependencyObject
    {
        for (var p = VisualTreeHelper.GetParent(o); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is T t) return t;
        }
        return null;
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void FallbackTheme_ResolvesBrushesOfThatTheme(ThemeMode mode)
    {
        using var ui = new UiSession();
        var w = ShowText(ui, "hello", mode);
        var s = ui.Invoke(() => (
            Bg: (w.Background as SolidColorBrush)?.Color,
            Res: (w.TryFindResource("Brush.Window.Bg") as SolidColorBrush)?.Color,
            Fg: (w.TryFindResource("Brush.Window.Fg") as SolidColorBrush)?.Color,
            TextFg: (MsgBlock(w, "hello")?.Foreground as SolidColorBrush)?.Color));
        var expected = mode == ThemeMode.Dark ? DarkBg : LightBg;
        Assert.Equal(expected, s.Res);
        Assert.Equal(expected, s.Bg);
        Assert.NotNull(s.Fg);
        Assert.Equal(s.Fg, s.TextFg);
    }

    [Fact]
    public void DarkAndLight_CardAndTextBrushesDiffer()
    {
        using var ui = new UiSession();
        var d = ShowText(ui, "x", ThemeMode.Dark);
        var l = ShowText(ui, "x", ThemeMode.Light);
        var s = ui.Invoke(() => (
            DCard: (d.TryFindResource("Tok.Surface.Card") as SolidColorBrush)?.Color,
            LCard: (l.TryFindResource("Tok.Surface.Card") as SolidColorBrush)?.Color,
            DSec: (d.TryFindResource("Tok.Text.Secondary") as SolidColorBrush)?.Color,
            LSec: (l.TryFindResource("Tok.Text.Secondary") as SolidColorBrush)?.Color));
        Assert.NotNull(s.DCard);
        Assert.NotEqual(s.DCard, s.LCard);
        Assert.NotEqual(s.DSec, s.LSec);
    }

    [Fact]
    public void ThemeSwitchWhileOpen_UpdatesBackground()
    {
        using var ui = new UiSession();
        var w = ShowText(ui, "hello", ThemeMode.Light);
        ui.Invoke(() => { ThemeManager.Apply(ThemeMode.Dark, w.Resources); return true; });
        Flush(ui, w);
        var bg = ui.Invoke(() => (w.Background as SolidColorBrush)?.Color);
        Assert.Equal(DarkBg, bg);
    }

    [Fact]
    public void DefaultTwoArgCreate_StillLight()
    {
        using var ui = new UiSession();
        var (loc, _) = Loc("hello");
        var w = ui.ShowOffscreen(() => DialogWindow.Create(Req(), loc));
        Assert.Equal(LightBg, ui.Invoke(() => (w.Background as SolidColorBrush)?.Color));
    }

    [Fact]
    public void Notice_HasSingleOkButtonAndNoCancel()
    {
        using var ui = new UiSession();
        var w = ShowText(ui, "note", ThemeMode.Light, DialogWindow.NoticeId);
        var s = ui.Invoke(() => (
            Count: Buttons(w).Count,
            Ok: Btn(w, "Dlg.Notice.Ok"),
            Cancel: Btn(w, "Dlg.Notice.Cancel"),
            Id: AutomationProperties.GetAutomationId(w)));
        Assert.Equal("Dlg.Notice", DialogWindow.NoticeId);
        Assert.Equal("Dlg.Notice", s.Id);
        Assert.Equal(2, s.Count);
        Assert.NotNull(ui.Invoke(() => Btn(w, "Win.Close")));
        Assert.NotNull(s.Ok);
        Assert.Null(s.Cancel);
        Assert.True(ui.Invoke(() => s.Ok!.IsDefault && s.Ok.IsCancel));
    }

    [Fact]
    public void Notice_OkInvoke_ResultOk()
    {
        using var ui = new UiSession();
        var w = ShowText(ui, "note", ThemeMode.Light, DialogWindow.NoticeId);
        ui.Invoke(() =>
        {
            var b = Btn(w, "Dlg.Notice.Ok");
            Assert.NotNull(b);
            var inv = UIElementAutomationPeer.CreatePeerForElement(b!)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
            Assert.NotNull(inv);
            inv!.Invoke();
            return true;
        });
        ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); return true; });
        Assert.Equal(DialogButton.Ok, ui.Invoke(() => ((DialogWindow)w).Result));
    }

    [Fact]
    public void Notice_Escape_ResultOk()
    {
        using var ui = new UiSession();
        var w = ShowText(ui, "note", ThemeMode.Light, DialogWindow.NoticeId);
        ui.Invoke(() =>
        {
            var src = PresentationSource.FromVisual(w);
            Assert.NotNull(src);
            w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, src!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
            return true;
        });
        Assert.Equal(DialogButton.Ok, ui.Invoke(() => ((DialogWindow)w).Result));
    }

    [Fact]
    public void NoticeIds_RegisteredInUiIdsJson()
    {
        var path = "";
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var c = Path.Combine(d.FullName, "src", "OpenTurzx.App.ViewModels", "ui-ids.json");
            if (File.Exists(c)) { path = c; break; }
        }
        Assert.NotEqual("", path);
        var text = File.ReadAllText(path);
        Assert.Contains("\"Dlg.Notice\"", text);
        Assert.Contains("\"Dlg.Notice.Ok\"", text);
    }

    [Fact]
    public void ErrorDialog_LongText_KeepsFullUntruncatedMessage()
    {
        using var ui = new UiSession();
        var message = string.Join(" ", Enumerable.Repeat("err", 800));
        var w = ShowText(ui, message, ThemeMode.Light, "Dlg.Error");
        var s = ui.Invoke(() => (Copy: Btn(w, "Dlg.Error.Copy"), Full: MsgBlock(w, message)?.Text));
        Assert.NotNull(s.Copy);
        Assert.Equal(message, s.Full);
    }
}
