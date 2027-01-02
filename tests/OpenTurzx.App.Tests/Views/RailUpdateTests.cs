// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Library;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// The sidebar shows a refresh icon beside the version; the update messages are in the footer bar (T1610).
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

    private static double TextRight(TextBlock t) => t.ContentEnd.GetCharacterRect(LogicalDirection.Backward).Right;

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

    // T1610: the rail shows no update message; the refresh icon stays and the footer rows do not move.
    [Fact]
    public void Rail_HasNoUpdateMessage_OnlyTheRefreshIcon()
    {
        using var ui = new UiSession();
        var window = Show(ui, ThemeMode.Dark, "en");
        ui.Invoke(() =>
        {
            Idle(window);
            var rail = (RailView)window.Content;
            foreach (var name in new[] { "UpdateOpen", "UpdateText", "UpdateStatus", "UpdateDismiss" }) Assert.Null(rail.FindName(name));
            var checks = 0;
            rail.UpdateCheckRequested += (_, _) => checks++;
            Named<Button>(rail, "UpdateCheck").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(1, checks);
            var ids = OpenTurzx.App.ViewModels.UiIdRegistry.LoadAll();
            Assert.DoesNotContain("Rail.Update.Open", ids);
            Assert.DoesNotContain("Rail.Update.Dismiss", ids);
            foreach (var kind in new[] { "NewVersion", "CheckLatest", "CheckFailed" })
            {
                Assert.Contains("Banner." + kind, ids);
                Assert.Contains("Banner." + kind + ".Dismiss", ids);
            }

            Assert.Contains("Banner.NewVersion.Open", ids);
            return true;
        });
    }

    private const string New = "Banner.NewVersion";
    private const string Open = "Banner.NewVersion.Open";
    private const string Latest = "Banner.CheckLatest";
    private const string Failed = "Banner.CheckFailed";

    private sealed class Release : HttpMessageHandler
    {
        public string? Tag = "v99.0.1";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(Tag is null ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{{\"tag_name\":\"{Tag}\"}}") });
    }

    private sealed class NoLauncher : IExternalLauncher
    {
        public void OpenFolder(string path) { }
        public void OpenUrl(string url) { }
    }

    private sealed class Sink : IBalloonSink
    {
        public int Shown;
        public void Show(string kind, string text) => Shown++;
    }

    private sealed class App : IDisposable
    {
        private readonly string _dir = Directory.CreateTempSubdirectory("otx-bar-").FullName;
        public readonly UiSession Ui = new();
        public readonly Release Server = new();
        public readonly Sink Balloons = new();
        public readonly BannerViewModel Banners;
        public readonly MainWindow Window;
        public UpdateCheckSeam Seam = null!;
        public int Opens;

        public App(string language = "en", ThemeMode mode = ThemeMode.Dark)
        {
            Banners = new BannerViewModel(Balloons, () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
            var devices = Array.Empty<DeviceInfo>();
            Window = (MainWindow)Ui.ShowOffscreen(() =>
            {
                var window = new MainWindow(
                    new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
                    new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
                    new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                    new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()),
                    Banners,
                    new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = language }));
                ThemeManager.Apply(mode, window.Resources);
                return window;
            });
            Ui.Invoke(() =>
            {
                Seam = new UpdateCheckSeam(new NoLauncher(), _dir, null, Server, () => DateTimeOffset.Parse("2026-11-14T10:00:00Z"));
                Window.AttachUpdate(Seam, () => _ = Seam.CheckNowAsync(), () => Opens++);
                return true;
            });
        }

        public T On<T>(Func<T> f) => Ui.Invoke(() =>
        {
            Window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Window.UpdateLayout();
            return f();
        });

        public void Do(Action a) => On(() => { a(); return true; });

        public RailView Rail => All<RailView>(Window).Single();

        // A click on the refresh icon of the rail; returns when the check has answered.
        public void Check()
        {
            var done = false;
            void Done() => done = true;
            Do(() =>
            {
                Seam.Checked += Done;
                ((Button)Rail.FindName("UpdateCheck")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            Assert.True(SpinWait.SpinUntil(() => On(() => done), TimeSpan.FromSeconds(10)), "check did not finish");
            Do(() => Seam.Checked -= Done);
        }

        public string[] Shown() => On(() => All<Label>(Window).Where(l => l.IsVisible)
            .Select(AutomationProperties.GetAutomationId).Where(id => id.StartsWith("Banner.", StringComparison.Ordinal)).ToArray());

        public FrameworkElement Find(string id) => All<FrameworkElement>(Window).Single(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == id);

        public void Click(string id) => Do(() => Find(id).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));

        public void Dispose()
        {
            Ui.Dispose();
            Directory.Delete(_dir, true);
        }
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in All<T>(child)) yield return nested;
        }
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void NewVersion_ShowsOnceInTheBar_AsALinkThatOpensTheUpdate(ThemeMode mode)
    {
        using var app = new App("en", mode);
        app.Check();

        Assert.Equal(new[] { New }, app.Shown());
        app.Do(() =>
        {
            var link = (Button)app.Find(Open);
            Assert.True(link.Focusable && link.IsTabStop);
            Assert.Equal("Version 99.0.1 is available", AutomationProperties.GetName(link));
            var text = All<TextBlock>(link).Single();
            Assert.Equal("Version 99.0.1 is available", text.Text);
            Assert.Equal(TextDecorations.Underline, text.TextDecorations);
            Assert.Equal(14d, text.FontSize);
            Assert.Equal(((SolidColorBrush)app.Window.FindResource("Tok.Text.Primary")).Color, ((SolidColorBrush)text.Foreground).Color);
            Assert.Single(All<TextBlock>(app.Window), t => t.IsVisible && t.Text.Contains("99.0.1", StringComparison.Ordinal));
            Assert.Same(app.Window.FindResource("Tok.Warn"), ((Label)app.Find(New)).Background);
            Assert.True(((Button)app.Rail.FindName("UpdateCheck")).IsVisible);
        });

        app.Click(Open);
        Assert.Equal(1, app.Opens);
        app.Do(() =>
        {
            var link = app.Find(Open);
            link.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(link), 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
        });
        Assert.Equal(2, app.Opens);
        Assert.Equal(0, app.Balloons.Shown);
    }

    [Theory]
    [InlineData("v0.0.1", Latest, "You have the latest version.", "Tok.Ok")]
    [InlineData(null, Failed, "Update check failed.", "Tok.Err")]
    public void CheckAnswer_ShowsInTheBar_UntilDismissed_AndAgainOnTheNextCheck(string? tag, string id, string text, string tone)
    {
        using var app = new App();
        app.Server.Tag = tag;
        for (var run = 0; run < 2; run++)
        {
            app.Check();
            Assert.Equal(new[] { id }, app.Shown());
            app.Do(() =>
            {
                Assert.Equal(text, AutomationProperties.GetName(app.Find(id)));
                Assert.Same(app.Window.FindResource(tone), ((Label)app.Find(id)).Background);
                Assert.DoesNotContain(All<Button>(app.Window), b => b.IsVisible && AutomationProperties.GetAutomationId(b) == id + ".Open");
            });
            app.Click(id + ".Dismiss");
            Assert.Empty(app.Shown());
        }

        Assert.Equal(0, app.Balloons.Shown);
    }

    [Fact]
    public void NewVersion_Hidden_ComesBackOnAManualCheck_NotOnAnotherRefresh()
    {
        using var app = new App();
        app.Check();
        app.Click(New + ".Dismiss");
        Assert.Empty(app.Shown());

        app.Do(() => app.Banners.Post("SettingsCorrupt", "banner.settings.corrupt.msg", null));
        app.Do(() => app.Banners.Dismiss("SettingsCorrupt"));
        Assert.Empty(app.Shown());

        app.Check();
        Assert.Equal(new[] { New }, app.Shown());
    }

    // A newer version wins over the check answer; skipping it in the update window removes the message.
    [Fact]
    public void NewVersion_ReplacesTheAnswer_AndSkipRemovesIt()
    {
        using var app = new App();
        app.Server.Tag = null;
        app.Check();
        app.Server.Tag = "v99.0.1";
        app.Check();
        Assert.Equal(new[] { New }, app.Shown());

        app.Server.Tag = null;
        app.Check();
        Assert.Equal(new[] { New }, app.Shown());

        app.Do(() => app.Seam.Skip("99.0.1"));
        Assert.Empty(app.Shown());
    }

    // One message at a time: error over warning over success.
    [Fact]
    public void UpdateMessages_FollowTheOneBarPriority()
    {
        using var app = new App();
        app.Check();
        app.Do(() => app.Banners.Post("UpdateFailed", "banner.update.failed.msg", null));
        Assert.Equal(new[] { "Banner.UpdateFailed" }, app.Shown());
        app.Click("Banner.UpdateFailed.Dismiss");
        Assert.Equal(new[] { New }, app.Shown());
    }

    [Fact]
    public void Messages_FollowALanguageChange()
    {
        using var app = new App();
        app.Check();
        app.Do(() =>
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
            ((ShellModel)app.Window.DataContext).SetLanguage(new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" }));
        });
        app.Do(() => Assert.Equal("Je k dispozici verze 99.0.1", AutomationProperties.GetName(app.Find(Open))));
    }

    [Theory]
    [InlineData("cs")] [InlineData("de")] [InlineData("en")] [InlineData("fr")] [InlineData("hu")] [InlineData("it")] [InlineData("ja")]
    [InlineData("ko")] [InlineData("pl")] [InlineData("sk")] [InlineData("ua")] [InlineData("zh-Hans")] [InlineData("zh-Hant")]
    public void UpdateMessages_FitTheBar(string language)
    {
        using var app = new App(language);
        foreach (var (tag, id) in new[] { (null, Failed), ("v0.0.1", Latest), ("v99.0.1", New) })
        {
            app.Server.Tag = tag;
            app.Check();
            app.Do(() =>
            {
                var bar = (Label)app.Find(id);
                var text = All<TextBlock>(bar).First(t => t.IsVisible);
                var button = app.Find(id + ".Dismiss");
                Rect In(FrameworkElement e) => e.TransformToAncestor(bar).TransformBounds(new Rect(e.RenderSize));
                Assert.False(text.Text.StartsWith("[!", StringComparison.Ordinal), text.Text);
                Assert.Equal(14d, text.FontSize);
                Assert.InRange((In(text).Left + In(text).Right) / 2 - bar.ActualWidth / 2, -1, 1);
                Assert.True(In(text).Right <= In(button).Left + 0.5, $"{language} {id}: under the button");
                Assert.True(bar.ActualHeight <= 42.5, $"{language} {id}: bar height {bar.ActualHeight}");
            });
        }
    }

    [Theory]
    [InlineData("cs")] [InlineData("de")] [InlineData("en")] [InlineData("fr")] [InlineData("hu")] [InlineData("it")] [InlineData("ja")]
    [InlineData("ko")] [InlineData("pl")] [InlineData("sk")] [InlineData("ua")] [InlineData("zh-Hans")] [InlineData("zh-Hant")]
    public void VersionAndIcon_FitTheSidebar(string language)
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
            return true;
        });
    }
}
