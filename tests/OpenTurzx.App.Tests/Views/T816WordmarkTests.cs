// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T816: rail wordmark line "Open + icon bars + OWM pill" below TURZX (approved design 5C, user 2026-12-24).
[Collection("Views")]
public class T816WordmarkTests
{
    [Fact]
    public void BrandLine_MatchesDesign5C_InDarkAndLight_WithLiveSwitch()
    {
        using var ui = new UiSession();
        var window = ShowRail(ui, "Dark.xaml");

        ui.Invoke(() =>
        {
            var rail = (RailView)window.Content;
            foreach (var theme in new[] { "Dark.xaml", "Light.xaml", "Dark.xaml" })
            {
                UseTheme(window, theme);
                AssertLine(rail, ((SolidColorBrush)window.FindResource("Rail.Ink")).Color);
            }

            return true;
        });
    }

    [Trait("Category", "Screenshots")]
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void BrandLine_Shots(string theme)
    {
        using var ui = new UiSession();
        var window = ShowRail(ui, theme + ".xaml");

        var files = ui.Invoke(() => new[] { 96, 120, 144, 288 }.Select(dpi =>
        {
            var rail = (RailView)window.Content;
            var scale = dpi / 96.0;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(246 * scale), (int)Math.Ceiling(250 * scale), dpi, dpi, PixelFormats.Pbgra32);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
                dc.DrawRectangle(new VisualBrush(rail) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, rail.ActualWidth, rail.ActualHeight));
            rtb.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(rtb));
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, $"T816-{theme}-{dpi}.png");
            using var stream = File.Create(path);
            png.Save(stream);
            return path;
        }).ToArray());

        Assert.All(files, f => Assert.True(new FileInfo(f).Length > 0));
    }

    private static void AssertLine(RailView rail, Color ink)
    {
        var brand = (TextBlock)rail.FindName("Brand");
        var line = rail.FindName("BrandLine") as Grid;
        Assert.True(line is not null, "BrandLine is missing.");
        Assert.Equal("Rail.BrandLine", AutomationProperties.GetAutomationId(line));
        Assert.Equal(0, Grid.GetRow(line));
        Assert.False(line.IsHitTestVisible);
        Assert.False(line.Focusable);
        Assert.Equal("TURZX", brand.Text);

        var all = Walk(line).ToList();
        var texts = all.OfType<TextBlock>().ToList();
        var open = texts.Single(t => t.Text == "Open");
        var owm = texts.Single(t => t.Text == "OWM");
        Assert.Equal(12, open.FontSize);
        Assert.Equal(9.5, owm.FontSize);
        foreach (var t in texts)
        {
            Assert.Equal(brand.FontFamily.Source, t.FontFamily.Source);
            Assert.Equal(ink, ((SolidColorBrush)t.Foreground).Color);
        }

        var pill = all.OfType<Border>().Single();
        Assert.Equal(16, pill.ActualHeight, 3);
        Assert.Equal(new CornerRadius(8), pill.CornerRadius);
        Assert.Equal(new Thickness(1), pill.BorderThickness);
        Assert.Null(pill.Background);
        Assert.Equal(ink, ((SolidColorBrush)pill.BorderBrush).Color);
        Assert.InRange(pill.ActualWidth - owm.ActualWidth, 12, 14);

        var rects = all.OfType<Rectangle>().ToList();
        Assert.All(rects, r => Assert.Equal(ink, ((SolidColorBrush)r.Fill).Color));
        var bars = rects.Where(r => r.Width == 3).Select(r => (Rect: r, Box: Box(r, rail))).OrderBy(b => b.Box.Left).ToList();
        Assert.Equal(new[] { 6.5, 13, 10.3, 8.3 }, bars.Select(b => b.Rect.Height));
        Assert.Equal(new[] { 0.7, 1, 0.7, 0.7 }, bars.Select(b => b.Rect.Opacity));
        for (var i = 1; i < bars.Count; i++) Assert.Equal(2, bars[i].Box.Left - bars[i - 1].Box.Right, 0.6);

        var rules = rects.Where(r => r.Height == 1).Select(r => (Rect: r, Box: Box(r, rail))).OrderBy(b => b.Box.Left).ToList();
        Assert.Equal(2, rules.Count);
        Assert.All(rules, r => Assert.Equal(0.7, r.Rect.Opacity));

        var turzx = Ink(brand, rail);
        var openInk = Ink(open, rail);
        var pillBox = Box(pill, rail);
        var lineBox = Box(line, rail);
        var centre = pillBox.Top + pillBox.Height / 2;
        Assert.Equal(turzx.Left, openInk.Left, 1.5);
        Assert.Equal(turzx.Right, pillBox.Right, 1.5);
        Assert.Equal(17, centre - turzx.Bottom, 1.0);
        Assert.All(bars, b => Assert.Equal(centre + 4.5, b.Box.Bottom, 0.6));
        Assert.All(rules, r => Assert.Equal(centre + 4.5, r.Box.Bottom, 0.6));
        Assert.Equal(9, rules[0].Box.Left - Box(open, rail).Right, 1.0);
        Assert.Equal(5, bars[0].Box.Left - rules[0].Box.Right, 0.6);
        Assert.Equal(5, rules[1].Box.Left - bars[^1].Box.Right, 0.6);
        Assert.Equal(9, pillBox.Left - rules[1].Box.Right, 0.6);

        var info = Box((FrameworkElement)rail.FindName("NavInfo"), rail);
        Assert.True(lineBox.Top > turzx.Bottom, "line overlaps TURZX");
        Assert.True(lineBox.Bottom <= info.Top, "line overlaps Nav.Info");
        // BASE: Nav.Info starts right after Brand + its 36 bottom margin.
        Assert.Equal(new Thickness(0, 36, 0, 36), brand.Margin);
        Assert.Equal(Box(brand, rail).Bottom + 36, info.Top, 0.01);
    }

    private static Rect Box(FrameworkElement e, Visual ancestor) =>
        e.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    // Visible glyph bounds (without side bearings) of a single-line TextBlock.
    private static Rect Ink(TextBlock t, Visual ancestor)
    {
        var text = new FormattedText(t.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.White, 1.0);
        return t.TransformToAncestor(ancestor).TransformBounds(text.BuildGeometry(new Point(0, 0)).Bounds);
    }

    private static Window ShowRail(UiSession ui, string theme) =>
        ui.ShowOffscreen(() =>
        {
            var window = new Window { Width = 300, Height = 700, Content = new RailView() };
            UseTheme(window, theme);
            return window;
        });

    private static void UseTheme(Window window, string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = System.IO.Path.Combine(dir.FullName, "src", "OpenTurzx.App", "Themes", file);
            if (!File.Exists(path)) continue;
            using var stream = File.OpenRead(path);
            window.Resources.MergedDictionaries.Clear();
            window.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
            window.UpdateLayout();
            return;
        }

        throw new FileNotFoundException("Theme not found: " + file);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var d in Walk(VisualTreeHelper.GetChild(root, i)))
                yield return d;
    }
}
