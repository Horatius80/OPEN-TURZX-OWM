// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Path = System.IO.Path;

namespace OpenTurzx.App.Tests.Editor;

// T1064: editor language menu = Settings list rows (native + italic bracket), equal side spaces, inside the window.
[Collection("Views")]
public sealed class EditorLanguageMenuTests
{
    private const string Prefix = "Edt.Status.Lang.Item.";

    [Theory]
    [InlineData("cs")] [InlineData("de")] [InlineData("en")] [InlineData("fr")] [InlineData("hu")]
    [InlineData("ja")] [InlineData("ko")] [InlineData("sk")] [InlineData("zh-Hans")] [InlineData("zh-Hant")]
    public void Menu_SameRowsAsSettings_EqualSpaces_InsideWindow(string lang)
    {
        WithEditor(lang, (window, loc) =>
        {
            var (popup, border) = Open(window);
            Check(window, popup, border, loc);
        });
    }

    [Fact]
    public void SwitchWhileOpen_RowsFollow()
    {
        WithEditor("cs", (window, _) =>
        {
            var (popup, border) = Open(window);
            var ja = Loc("ja");
            typeof(EditorWindow).GetMethod("ApplyLanguage", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, new object[] { ja });
            Pump(window);
            Check(window, popup, border, ja);
        });
    }

    [Theory]
    [InlineData("cs", ThemeMode.Light)] [InlineData("cs", ThemeMode.Dark)]
    [InlineData("ja", ThemeMode.Light)] [InlineData("ja", ThemeMode.Dark)]
    [Trait("Category", "Screenshots")]
    public void Shot_OpenMenu(string lang, ThemeMode mode)
    {
        var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Path.GetTempPath(), "otx-t1064");
        Directory.CreateDirectory(dir);
        WithEditor(lang, (window, _) =>
        {
            ThemeManager.Apply(mode, window.Resources);
            var (_, border) = Open(window);
            var child = (FrameworkElement)border;
            var w = (int)Math.Ceiling(child.ActualWidth);
            var h = (int)Math.Ceiling(child.ActualHeight);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(child) { Stretch = Stretch.None }, null, new Rect(0, 0, w, h));
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using var file = File.Create(Path.Combine(dir, $"menu-{lang}-{mode}.png"));
            png.Save(file);
            Assert.True(w > 100);
        });
    }

    private static void Check(EditorWindow window, Popup popup, Border border, LocalizationService loc)
    {
        var ui = loc.ResolvedTag;
        var buttons = ((StackPanel)border.Child).Children.Cast<Button>().ToArray();
        Assert.Equal(SettingsView.UiLanguages.Select(l => Prefix + l.Tag), buttons.Select(AutomationProperties.GetAutomationId));
        var boxes = new List<Rect>();
        foreach (var (tag, native) in SettingsView.UiLanguages)
        {
            var button = buttons.Single(b => AutomationProperties.GetAutomationId(b) == Prefix + tag);
            var expected = SettingsView.LanguageRowText(ui, tag, native, loc.Get("lang.name." + tag));
            Assert.Equal(expected, AutomationProperties.GetName(button));
            var text = Visuals(button).OfType<TextBlock>().Single(t => t is SettingsView.LanguageRowBlock || t.Text == native);
            var shown = text.Inlines.OfType<Run>().Any() ? string.Concat(text.Inlines.OfType<Run>().Select(r => r.Text)) : text.Text;
            Assert.Equal(expected, shown);
            if (expected != native)
            {
                var runs = text.Inlines.OfType<Run>().ToArray();
                Assert.Equal(2, runs.Length);
                Assert.Equal(FontStyles.Normal, runs[0].FontStyle);
                Assert.Equal(SettingsView.LanguageBracketItalic(ui) ? FontStyles.Italic : FontStyles.Normal, runs[1].FontStyle);
            }

            boxes.Add(text.TransformToAncestor(border).TransformBounds(new Rect(0, 0, text.DesiredSize.Width, text.ActualHeight)));
        }

        var widest = boxes.MaxBy(b => b.Width);
        var right = border.ActualWidth - widest.Right;
        Assert.True(Math.Abs(widest.Left - right) <= 1, $"{ui}: spaces {widest.Left:0.##} / {right:0.##} in {border.ActualWidth:0.##}");
        Assert.All(boxes, b => Assert.True(b.Right <= border.ActualWidth - 1, $"{ui}: cut {b}"));

        // logical popup position: Placement=Top starts at the button's left edge, shifted by HorizontalOffset
        var root = (FrameworkElement)window.Content;
        var anchor = ((FrameworkElement)popup.PlacementTarget).TranslatePoint(new Point(), root).X;
        var left = anchor + popup.HorizontalOffset;
        var width = ((FrameworkElement)popup.Child).ActualWidth + ((FrameworkElement)popup.Child).Margin.Left + ((FrameworkElement)popup.Child).Margin.Right;
        Assert.True(left >= -0.5 && left + width <= root.ActualWidth + 0.5, $"{ui}: popup {left:0.#}+{width:0.#} outside {root.ActualWidth:0.#}");
    }

    private static (Popup, Border) Open(EditorWindow window)
    {
        var toggle = (ToggleButton)Logical(window).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "Edt.Status.Lang");
        var popup = (Popup)Logical(window).OfType<FrameworkElement>().First(e => AutomationProperties.GetAutomationId(e) == "Edt.Status.Lang.Popup");
        toggle.IsChecked = true;
        Pump(window);
        return (popup, (Border)popup.Child);
    }

    private static void Pump(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    private static void WithEditor(string lang, Action<EditorWindow, LocalizationService> body)
    {
        using var ui = new UiSession();
        var opener = new EditorWindowOpener(() => null, _ => NewDocument(), NewDocument, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        ui.Invoke(() =>
        {
            var window = opener.Windows.Single();
            var loc = Loc(lang);
            window.Loc = loc;
            Pump(window);
            body(window, loc);
            return true;
        });
    }

    private static EditorDocument NewDocument() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 1920, Height = 480 } }, new FixedClock());

    private static LocalizationService Loc(string lang)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = lang });
    }

    private static IEnumerable<DependencyObject> Logical(DependencyObject root)
    {
        yield return root;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Logical(c)) yield return x;
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject d)
    {
        yield return d;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            foreach (var c in Visuals(VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 11, 16, 0, 0, 0, TimeSpan.Zero);
    }
}
