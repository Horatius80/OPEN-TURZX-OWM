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
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// The sidebar shows a refresh icon beside the version, or a link when a newer version is known.
[Collection("Views")]
public sealed class RailUpdateTests
{
    internal sealed class Texts
    {
        private readonly LocalizationService _loc;

        public Texts(string language)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
            _loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = language });
        }

        public string this[string key] => _loc.Get(key);
    }

    internal static Window Show(UiSession ui, ThemeMode mode, string language) => ui.ShowOffscreen(() =>
    {
        var window = new Window { Width = 262, Height = 800, Content = new RailView { DataContext = new Texts(language) } };
        ThemeManager.Apply(mode, window.Resources);
        return window;
    });

    private static void Idle(Window w) { w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); w.UpdateLayout(); }

    private static Rect Box(FrameworkElement e, Visual ancestor) =>
        e.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    private static T Named<T>(RailView rail, string name) where T : class => (T)rail.FindName(name);

    private static StackPanel Footer(RailView rail) => (StackPanel)Named<FrameworkElement>(rail, "Credits").Parent;

    private static double TextRight(TextBlock t) => t.ContentEnd.GetCharacterRect(LogicalDirection.Backward).Right;

    // Horizontal centre of the drawn characters, without margins or neighbours.
    private static double TextCentre(TextBlock t, Visual ancestor)
    {
        var from = t.ContentStart.GetCharacterRect(LogicalDirection.Forward).Left;
        return t.TransformToAncestor(ancestor).Transform(new Point((from + TextRight(t)) / 2, 0)).X;
    }

    [Fact]
    public void Idle_ShowsRefreshIconRightOfTheVersion()
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, "en");
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            var version = Named<TextBlock>(rail, "Version");
            var check = Named<Button>(rail, "UpdateCheck");
            Assert.Equal("Rail.Update.Check", AutomationProperties.GetAutomationId(check));
            Assert.Equal("Check for updates", AutomationProperties.GetName(check));
            Assert.Equal("Check for updates", check.ToolTip);
            Assert.True(check.IsVisible && check.Focusable && check.IsTabStop);
            Assert.Equal(24, check.ActualWidth, 1);
            Assert.Equal(24, check.ActualHeight, 1);
            var icon = (System.Windows.Shapes.Path)check.Content;
            Assert.Equal(13, icon.Width);
            Assert.Equal(13, icon.Height);
            Assert.Equal(1.4, icon.StrokeThickness);
            Assert.Equal(-1, ((TranslateTransform)icon.RenderTransform).Y);
            Assert.Equal(((SolidColorBrush)window.FindResource("Rail.Ink")).Color, ((SolidColorBrush)icon.Stroke).Color);
            var button = Box(check, rail);
            var text = Box(version, rail);
            Assert.InRange(button.Left - (text.Left + TextRight(version)), 0, 2);
            Assert.InRange((button.Top + 12) - (text.Top + text.Height / 2), -1, 1);
            Assert.NotEqual(Visibility.Visible, Named<Button>(rail, "UpdateOpen").Visibility);
            return true;
        });
    }

    // Ink rows counted from the rail's bottom edge, measured on the approved picture (dark, no new version).
    [Fact]
    public void Idle_FooterRowsSitWhereApproved()
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, "cs");
        ui.Invoke(() =>
        {
            Idle(window);
            // Version text is fixed to 0.1.3.1 so the result does not depend on the release number.
            var versionText = Named<TextBlock>((RailView)window.Content, "Version");
            var current = typeof(RailView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
            var before = versionText.Text;
            Assert.Contains("v" + current, before, StringComparison.Ordinal);
            versionText.Text = before.Replace("v" + current, "v0.1.3.1", StringComparison.Ordinal);
            Assert.Contains("v0.1.3.1", versionText.Text, StringComparison.Ordinal);
            Assert.True(current == "0.1.3.1" || versionText.Text != before);
            Idle(window);
            var rail = (RailView)window.Content;
            var width = (int)rail.ActualWidth;
            var height = (int)rail.ActualHeight;
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(rail);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            string Bands(int from, int to)
            {
                var bands = new List<int[]>();
                for (var y = height - 135; y < height; y++)
                {
                    var ink = Enumerable.Range(from, to - from).Any(x => pixels[(y * width + x) * 4] + pixels[(y * width + x) * 4 + 1] + pixels[(y * width + x) * 4 + 2] > 420);
                    if (!ink) continue;
                    if (bands.Count > 0 && bands[^1][1] == y - height - 1) bands[^1][1] = y - height;
                    else bands.Add(new[] { y - height, y - height });
                }

                return string.Join(" ", bands.Select(b => $"{b[0]}..{b[1]}"));
            }

            // Text column and, right of it, the refresh icon beside the version.
            Assert.Equal("-118..-109 -83..-76 -68..-59 -31..-21 | -121..-109", Bands(0, 202) + " | " + Bands(202, width));
            return true;
        });
    }

    [Theory]
    [InlineData(ThemeMode.Dark, "#FFF2B84B")]
    [InlineData(ThemeMode.Light, "#FFFFF3B0")]
    public void NewVersion_ShowsLinkAndMovesOnlyTheArchitectBlock(ThemeMode mode, string colour)
    {
        using var ui = new UiSession();
        var window = Show(ui, mode, "en");
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            var version = Named<TextBlock>(rail, "Version");
            var credits = Named<TextBlock>(rail, "Credits");
            var check = Named<Button>(rail, "UpdateCheck");
            var open = Named<Button>(rail, "UpdateOpen");
            var footer = Footer(rail);
            var unofficial = (TextBlock)footer.Children[^1];
            double[] Tops() => new[] { version, credits, unofficial }.Select(e => Box(e, rail).Top).ToArray();
            double Created() => Box(credits, rail).Bottom;
            var idle = Tops();
            var idleCreated = Created();

            rail.SetAvailableVersion("0.2.1");
            Idle(window);
            var fresh = Tops();

            Assert.Equal(idle[0], fresh[0], 0.01);
            Assert.Equal(9, fresh[1] - idle[1], 0.01);
            Assert.Equal(9, Created() - idleCreated, 0.01);
            Assert.Equal(idle[2], fresh[2], 0.01);
            Assert.False(check.IsVisible);
            Assert.True(open.IsVisible && open.Focusable && open.IsTabStop);
            Assert.Equal("Rail.Update.Open", AutomationProperties.GetAutomationId(open));
            Assert.Equal("Version 0.2.1 is available", AutomationProperties.GetName(open));
            var link = (TextBlock)open.Content;
            Assert.Equal("Version 0.2.1 is available", link.Text);
            Assert.Equal(TextDecorations.Underline, link.TextDecorations);
            Assert.Equal((Color)ColorConverter.ConvertFromString(colour), ((SolidColorBrush)link.Foreground).Color);
            var box = Box(open, rail);
            Assert.True(box.Top >= Box(version, rail).Bottom && box.Bottom <= Box(credits, rail).Top, $"link {box} overlaps");

            rail.SetAvailableVersion(null);
            Idle(window);
            Assert.Equal(idle, Tops());
            Assert.True(check.IsVisible);
            Assert.False(open.IsVisible);
            return true;
        });
    }

    private static double[] Layout(RailView rail) => new[] { "Version", "Credits", "Created" }
        .Select(n => Box(Named<TextBlock>(rail, n), rail)).SelectMany(r => new[] { r.Top, r.Height })
        .Append(Footer(rail).ActualHeight).Append(Box(Footer(rail), rail).Top).ToArray();

    // An answer forms one block with the version, exactly like the new version link.
    [Theory]
    [InlineData(ThemeMode.Dark, "banner.update.latest", "You have the latest version.")]
    [InlineData(ThemeMode.Light, "banner.update.checkFailed", "Update check failed.")]
    public void CheckAnswer_SitsLikeTheVersionLink_UntilDismissed(ThemeMode mode, string key, string text)
    {
        using var ui = new UiSession();
        var window = Show(ui, mode, "en");
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            var check = Named<Button>(rail, "UpdateCheck");
            var status = Named<TextBlock>(rail, "UpdateStatus");
            var dismiss = Named<Button>(rail, "UpdateDismiss");
            var idle = Layout(rail);
            var above = new[] { "Brand", "NavPanel", "DeviceList", "Version" }.Select(n => Named<FrameworkElement>(rail, n)).ToArray();
            var idleAbove = above.Select(e => Box(e, rail)).ToArray();
            Assert.False(status.IsVisible);
            Assert.False(dismiss.IsVisible);

            rail.SetAvailableVersion("0.2.1");
            Idle(window);
            var found = Layout(rail);
            var linkBox = Box(Named<TextBlock>(rail, "UpdateText"), rail);
            rail.SetAvailableVersion(null);
            Idle(window);
            Assert.Equal(idle, Layout(rail));

            rail.ShowCheckAnswer(key);
            Idle(window);

            Assert.Equal(found, Layout(rail));
            Assert.Equal(idleAbove, above.Select(e => Box(e, rail)).ToArray());
            var answer = Box(status, rail);
            Assert.Equal(linkBox.Top, answer.Top, 0.01);
            Assert.Equal(linkBox.Height, answer.Height, 0.01);
            Assert.False(check.IsVisible);
            Assert.False(Named<Button>(rail, "UpdateOpen").IsVisible);
            Assert.True(status.IsVisible);
            Assert.Equal(text, status.Text);
            Assert.Empty(status.TextDecorations);
            var link = Named<TextBlock>(rail, "UpdateText");
            Assert.Equal(link.FontSize, status.FontSize);
            Assert.Equal(link.FontFamily, status.FontFamily);
            Assert.Equal(((SolidColorBrush)window.FindResource("Rail.Update")).Color, ((SolidColorBrush)status.Foreground).Color);
            Assert.True(dismiss.IsVisible && dismiss.Focusable && dismiss.IsTabStop);
            Assert.Equal("Rail.Update.Dismiss", AutomationProperties.GetAutomationId(dismiss));
            Assert.Contains("Rail.Update.Dismiss", OpenTurzx.App.ViewModels.UiIdRegistry.LoadAll());
            Assert.Equal("Close", AutomationProperties.GetName(dismiss));
            var cross = (System.Windows.Shapes.Path)dismiss.Content;
            var refresh = (System.Windows.Shapes.Path)check.Content;
            Assert.Equal((8, 8), (cross.Width, cross.Height));
            Assert.True(cross.StrokeThickness < refresh.StrokeThickness);
            Assert.Equal(PenLineCap.Round, cross.StrokeStartLineCap);
            Assert.Equal(PenLineCap.Round, cross.StrokeEndLineCap);
            Assert.Equal(((SolidColorBrush)status.Foreground).Color, ((SolidColorBrush)cross.Stroke).Color);
            Assert.Equal((20, 20), (dismiss.ActualWidth, dismiss.ActualHeight));
            var line = Box(status, rail);
            var button = Box(dismiss, rail);
            var glyph = Box(cross, rail);
            Assert.Equal(rail.ActualWidth / 2, TextCentre(status, rail), 0.5);
            Assert.InRange(glyph.Left - line.Right, 5, 7);
            Assert.InRange(glyph.Top + glyph.Height / 2 - (line.Top + line.Height / 2), -0.5, 1.5);
            Assert.InRange(button.Left + button.Width / 2 - (glyph.Left + glyph.Width / 2), -0.5, 0.5);

            dismiss.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Idle(window);

            Assert.Equal(idle, Layout(rail));
            Assert.True(check.IsVisible);
            Assert.False(status.IsVisible);
            Assert.False(dismiss.IsVisible);
            return true;
        });
    }

    [Fact]
    public void NewVersion_WinsOverTheCheckAnswer()
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, "en");
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            var status = Named<TextBlock>(rail, "UpdateStatus");
            var open = Named<Button>(rail, "UpdateOpen");
            var dismiss = Named<Button>(rail, "UpdateDismiss");

            rail.ShowCheckAnswer("banner.update.latest");
            rail.SetAvailableVersion("0.2.1");
            Idle(window);
            Assert.True(open.IsVisible);
            Assert.False(status.IsVisible);
            Assert.False(dismiss.IsVisible);

            rail.ShowCheckAnswer("banner.update.checkFailed");
            Idle(window);
            Assert.True(open.IsVisible);
            Assert.False(status.IsVisible);

            rail.SetAvailableVersion(null);
            Idle(window);
            Assert.False(status.IsVisible);
            Assert.True(Named<Button>(rail, "UpdateCheck").IsVisible);
            return true;
        });
    }

    [Fact]
    public void CheckAnswer_FollowsALanguageChange()
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, "en");
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            rail.ShowCheckAnswer("banner.update.latest");
            rail.DataContext = new Texts("cs");
            Idle(window);
            Assert.Equal("Máte nejnovější verzi.", Named<TextBlock>(rail, "UpdateStatus").Text);
            Assert.Equal("Zavřít", AutomationProperties.GetName(Named<Button>(rail, "UpdateDismiss")));
            return true;
        });
    }

    public static TheoryData<string, string> Answers()
    {
        var data = new TheoryData<string, string>();
        foreach (var language in new[] { "cs", "de", "en", "fr", "hu", "it", "ja", "ko", "pl", "sk", "ua", "zh-Hans", "zh-Hant" })
        {
            data.Add(language, "banner.update.latest");
            data.Add(language, "banner.update.checkFailed");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Answers))]
    public void CheckAnswer_FitsTheSidebar(string language, string key)
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, language);
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            var centre = rail.ActualWidth / 2;
            rail.SetAvailableVersion("0.2.1");
            Idle(window);
            var found = Layout(rail);
            var linkCentre = TextCentre(Named<TextBlock>(rail, "UpdateText"), rail);
            var versionCentre = TextCentre(Named<TextBlock>(rail, "Version"), rail);
            rail.SetAvailableVersion(null);
            rail.ShowCheckAnswer(key);
            Idle(window);
            var status = Named<TextBlock>(rail, "UpdateStatus");
            var line = Box(status, rail);
            var dismiss = Named<Button>(rail, "UpdateDismiss");
            var cross = Box((FrameworkElement)dismiss.Content, rail);
            var textCentre = TextCentre(status, rail);
            var centres = $"{language} {key}: message {textCentre:0.##}, link {linkCentre:0.##}, version {versionCentre:0.##}, sidebar {centre:0.##}, text {status.ActualWidth:0.##}, X ends {cross.Right:0.##}, button ends {Box(dismiss, rail).Right:0.##}";
            Assert.True(Math.Abs(textCentre - centre) <= 0.5 && Math.Abs(linkCentre - centre) <= 0.5 && Math.Abs(versionCentre - centre) <= 0.5, centres);
            Assert.InRange(cross.Left - line.Right, 5, 7);
            Assert.True(Box(dismiss, rail).Right <= rail.ActualWidth, centres);
            var needed = new FormattedText(status.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(status.FontFamily, status.FontStyle, status.FontWeight, status.FontStretch), status.FontSize, Brushes.Black, 1).Width;
            Assert.True(status.ActualHeight < 2 * status.FontSize, $"{language}: wraps, needs {needed:0}");
            Assert.True(line.Left >= 2 && cross.Right <= rail.ActualWidth - 2, $"{language}: needs {needed:0}, text {line.Left:0}..{line.Right:0}, X ends {cross.Right:0} of {rail.ActualWidth:0}");
            Assert.True(cross.Left >= line.Right, $"{language}: X covers the text");
            Assert.Equal(found, Layout(rail));
            return true;
        });
    }

    [Fact]
    public void Clicks_RaiseTheirEvents()
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, "en");
        ui.Invoke(() =>
        {
            var rail = (RailView)window.Content;
            int checks = 0, opens = 0;
            rail.UpdateCheckRequested += (_, _) => checks++;
            rail.UpdateOpenRequested += (_, _) => opens++;
            Named<Button>(rail, "UpdateCheck").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            rail.SetAvailableVersion("0.2.1");
            Named<Button>(rail, "UpdateOpen").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal((1, 1), (checks, opens));
            return true;
        });
    }

    [Theory]
    [InlineData("cs")] [InlineData("de")] [InlineData("en")] [InlineData("fr")] [InlineData("hu")] [InlineData("it")] [InlineData("ja")]
    [InlineData("ko")] [InlineData("pl")] [InlineData("sk")] [InlineData("ua")] [InlineData("zh-Hans")] [InlineData("zh-Hant")]
    public void VersionIconAndLink_FitTheSidebar(string language)
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, language);
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            var version = Named<TextBlock>(rail, "Version");
            var check = Named<Button>(rail, "UpdateCheck");
            Assert.True(Box(check, rail).Right <= rail.ActualWidth, $"{language}: icon ends at {Box(check, rail).Right}");
            Assert.True(version.ActualHeight < 2 * version.FontSize, $"{language}: version wraps");

            rail.SetAvailableVersion("10.20.30.40");
            Idle(window);
            var open = Named<Button>(rail, "UpdateOpen");
            var link = (TextBlock)open.Content;
            Assert.False(link.Text.StartsWith("[!", StringComparison.Ordinal), link.Text);
            var box = Box(open, rail);
            Assert.True(box.Left >= 0 && box.Right <= rail.ActualWidth, $"{language}: link {box}");
            Assert.True(link.ActualHeight < 2 * link.FontSize, $"{language}: link wraps ({link.ActualHeight})");
            return true;
        });
    }
}
