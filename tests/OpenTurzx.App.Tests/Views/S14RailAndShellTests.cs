// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S14 sec 2.2 / 2.3 with tasks U4 (Views\RailView.xaml(.cs): gradient rail, wordmark, nav items, marker,
// divider, device list, footer) and U5 (MainWindow hosts the rail, default page Nav.Info, Ctrl+1..5, chrome
// glyphs, S09 ids still registered). RailView is resolved by name so the test project compiles before U4 exists.
// Off-screen STA harness (UiSession); selection is driven through the UIA Invoke pattern, never OS input.
[Collection("Views")]
public class S14RailAndShellTests
{
    private static readonly string[] NavIds = { "Nav.Info", "Nav.Settings" };
    private static readonly string[] AccelOrder = { "Ctrl+1", "Ctrl+2" };

    // S14 2.3 ids added by this sprint (spec AutomationIds line; Win.Minimize per spec, not Win.Min).
    private static readonly string[] S14NewIds =
    {
        "Nav.Info", "Info.Page", "Rail.Brand", "Rail.DeviceList", "Rail.Version", "Rail.Credits",
        "Win.Minimize", "Win.Close",
    };

    private static readonly string[] S09Ids = { "Nav.Settings", "Dev.Refresh", "Dev.List" };

    // ---- U4: RailView (rail hosted alone in an off-screen window) ----

    [Fact]
    public void Rail_ShowsWordmark_Turzx()
    {
        using var ui = new UiSession();
        var window = ShowRail(ui);

        var text = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (FindById(window, "Rail.Brand") as TextBlock)?.Text;
        });

        Assert.Equal("TURZX", text);
    }

    [Fact]
    public void Rail_HasTwoNavItemsInOrder_EachWithIconAndLabel()
    {
        using var ui = new UiSession();
        var window = ShowRail(ui);

        var (order, problems) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var found = new List<(string Id, double Y)>();
            var issues = new List<string>();
            foreach (var id in NavIds)
            {
                if (FindById(window, id) is not ButtonBase button)
                {
                    issues.Add(id + " missing or not a button");
                    continue;
                }

                var parts = Walk(button).ToList();
                var hasLabel = parts.OfType<TextBlock>().Any(t => !IsIconText(t) && !string.IsNullOrWhiteSpace(t.Text));
                var hasIcon = parts.Any(d => d is Path { Data: not null } || d is Ellipse
                    || (d is TextBlock t && IsIconText(t) && !string.IsNullOrEmpty(t.Text)));
                if (!hasLabel) issues.Add(id + " has no label text");
                if (!hasIcon) issues.Add(id + " has no icon");
                found.Add((id, YOf(button, window)));
            }

            return (found.OrderBy(f => f.Y).Select(f => f.Id).ToList(), issues);
        });

        Assert.Empty(problems);
        Assert.Equal(NavIds, order);
    }

    [Fact]
    public void Rail_DeviceList_IsSelectorBelowNavDivider()
    {
        using var ui = new UiSession();
        var window = ShowRail(ui);

        var (listFound, navFound, isSelector, listY, navBottom) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var list = FindById(window, "Rail.DeviceList") as FrameworkElement;
            var about = FindById(window, "Nav.Settings") as FrameworkElement;
            if (list is null || about is null)
            {
                return (list is not null, about is not null, false, 0d, 0d);
            }

            return (true, true, list is Selector, YOf(list, window), YOf(about, window) + about.ActualHeight);
        });

        Assert.True(listFound, "Rail.DeviceList must exist in RailView (S14 2.2).");
        Assert.True(navFound, "Nav.Settings must exist in RailView above the device list (S14 2.2).");
        Assert.True(isSelector, "Rail.DeviceList must be selectable (Selector) (S14 2.2).");
        Assert.True(listY >= navBottom, $"Device list top {listY:F1} must sit below the nav bottom {navBottom:F1} (divider).");
    }

    [Fact]
    public void Rail_Footer_ShowsVersionAndCreditsBelowDeviceList()
    {
        using var ui = new UiSession();
        var window = ShowRail(ui);

        var footer = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var version = FindById(window, "Rail.Version") as TextBlock;
            var credits = FindById(window, "Rail.Credits") as TextBlock;
            var list = FindById(window, "Rail.DeviceList") as FrameworkElement;
            return (
                Version: version?.Text ?? string.Empty,
                Credits: credits?.Text ?? string.Empty,
                VersionY: version is null ? -1d : YOf(version, window),
                ListBottom: list is null ? double.MaxValue : YOf(list, window) + list.ActualHeight);
        });

        Assert.False(string.IsNullOrWhiteSpace(footer.Version), "Rail.Version must show the app version (S14 2.2).");
        Assert.False(string.IsNullOrWhiteSpace(footer.Credits), "Rail.Credits must show the credits line (S14 2.2).");
        Assert.True(footer.VersionY >= footer.ListBottom, $"Footer version top {footer.VersionY:F1} must sit below the device list bottom {footer.ListBottom:F1}.");
    }

    [Fact]
    public void Rail_Credits_NamesArchitectInEveryPack()
    {
        var langDir = FindRepoLangDir();
        var packs = System.IO.Directory.GetFiles(langDir, "*.json");
        Assert.True(packs.Length >= 10, $"Expected at least 10 language packs in {langDir}.");

        foreach (var pack in packs)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(pack));
            var name = System.IO.Path.GetFileName(pack);
            Assert.True(doc.RootElement.TryGetProperty("ui.rail.credits", out var credits), $"{name} must define ui.rail.credits.");
            Assert.Contains("Rikhaartti", credits.GetString() ?? string.Empty);
        }
    }

    [Fact]
    public void Rail_Footer_CreditsShowsArchitectName()
    {
        using var ui = new UiSession();
        var window = ShowRail(ui);

        var text = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return (FindById(window, "Rail.Credits") as TextBlock)?.Text ?? string.Empty;
        });

        Assert.Contains("Rikhaartti", text);
    }

    private static string FindRepoLangDir()
    {
        for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = System.IO.Path.Combine(dir.FullName, "lang");
            if (System.IO.File.Exists(System.IO.Path.Combine(candidate, "en.json")))
            {
                return candidate;
            }
        }

        throw new System.IO.DirectoryNotFoundException("Repo lang folder with en.json not found above " + AppContext.BaseDirectory);
    }

    // ---- U5: MainWindow hosts the rail, default page, Ctrl+1..5, chrome, registry ----

    [Fact]
    public void MainWindow_HostsRailView()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui);

        var hosted = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var brand = FindById(window, "Rail.Brand");
            var railType = RailViewType();
            return brand is not null && railType is not null && Ancestors(brand).Any(a => railType.IsInstanceOfType(a));
        });

        Assert.True(hosted, "MainWindow must host RailView (Rail.Brand inside RailView) (S14 2.3, U5).");
    }

    [Fact]
    public void MainWindow_DefaultPage_IsInfo()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui);

        var infoVisible = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return FindById(window, "Info.Page") is UIElement page && page.IsVisible;
        });

        Assert.True(infoVisible, "Info.Page must exist and be the visible default page on start (S14 2.3: default page Nav.Info).");
    }

    [Fact]
    public void Rail_ActiveMarker_IsOnSelectedNavItemOnly()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui);

        var initial = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return ActiveMarkers(window);
        });
        Assert.Equal(new[] { "Nav.Info" }, initial);

        InvokeControl(ui, window, "Nav.Settings");
        var afterDevice = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return ActiveMarkers(window);
        });
        Assert.Equal(new[] { "Nav.Settings" }, afterDevice);
    }

    [Fact]
    public void Nav_AcceleratorsAreCtrl1ToCtrl2_InRailOrder()
    {
        using var ui = new UiSession();
        var window = ShowMain(ui);

        var actual = ui.Invoke(() => NavIds
            .Select(id => FindById(window, id) is DependencyObject d ? AutomationProperties.GetAcceleratorKey(d) : "<missing " + id + ">")
            .ToList());

        Assert.Equal(AccelOrder, actual);
    }

    [Theory]
    [InlineData("Win.Minimize")]
    [InlineData("Win.Close")]
    public void WindowChrome_Glyph_IsNamedButton(string id)
    {
        using var ui = new UiSession();
        var window = ShowMain(ui);

        var (isButton, name) = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var element = FindById(window, id);
            return (element is ButtonBase, element is null ? string.Empty : AutomationProperties.GetName(element) ?? string.Empty);
        });

        Assert.True(isButton, $"{id} must be a button drawn on the MainWindow chrome (S14 2.2).");
        Assert.False(string.IsNullOrWhiteSpace(name), $"{id} must have an accessible name from lang (S14 2.2).");
    }

    [Fact]
    public void S14Ids_AreRegisteredInUiIdRegistry()
    {
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        var missing = S14NewIds.Where(id => !registry.Contains(id)).ToList();

        Assert.Empty(missing);
    }

    [Fact]
    public void S09Ids_StillPresentAndRegistered()
    {
        var registry = UiIdRegistry.LoadAll().ToHashSet(StringComparer.Ordinal);
        var unregistered = S09Ids.Where(id => !registry.Contains(id)).ToList();
        Assert.Empty(unregistered);

        using var ui = new UiSession();
        var window = ShowMain(ui);
        // S14 ruling: Info is the default page; S09 Dev.* ids live on the Device page, so navigate there first.
        UiNavigation.InvokeControl(ui, window, "Nav.Device");
        var absent = ui.Invoke(() => S09Ids.Where(id => FindById(window, id) is null).ToList());

        Assert.Empty(absent);
    }

    // ---- helpers ----

    private static Type? RailViewType() => typeof(MainWindow).Assembly.GetType("OpenTurzx.App.Views.RailView");

    private static Window ShowRail(UiSession ui)
    {
        var railType = RailViewType();
        Assert.True(railType is not null, "OpenTurzx.App.Views.RailView must exist (S14 U4).");
        return ui.ShowOffscreen(() => new Window { Width = 240, Height = 640, Content = Activator.CreateInstance(railType!) });
    }

    private static Window ShowMain(UiSession ui)
    {
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        return ui.ShowOffscreen(() => new MainWindow(
            new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
            new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService())));
    }

    // Nav items whose selection marker (3 px wide bar at the left edge) is drawn. Must run on the STA thread.
    private static List<string> ActiveMarkers(Window window) => NavIds
        .Where(id => FindById(window, id) is DependencyObject nav
            && Walk(nav).OfType<FrameworkElement>().Any(f => (f is Border || f is Rectangle)
                && Math.Abs(f.ActualWidth - 3) < 0.5
                && f.ActualHeight > 0))
        .ToList();

    private static void InvokeControl(UiSession ui, Window window, string id)
    {
        var invoke = ui.Invoke(() =>
        {
            var element = FindById(window, id) as UIElement;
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

    // Icon runs use the fallback list "Segoe Fluent Icons, Segoe MDL2 Assets" (RailView.xaml); match each entry exactly.
    private static bool IsIconText(TextBlock text) =>
        text.FontFamily.Source.Split(',').Select(s => s.Trim())
            .Any(s => s is "Segoe Fluent Icons" or "Segoe MDL2 Assets" || s.Contains("FluentSystemIcons"))
        // Bundled IconFont resource may be absent when the window runs without App.xaml: icon glyphs live in the private-use area.
        || (text.Text.Length > 0 && text.Text.All(c => c >= '' && c <= ''));

    private static double YOf(UIElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).Transform(new Point(0, 0)).Y;

    private static Brush? BackgroundOf(DependencyObject d) => d switch
    {
        Border b => b.Background,
        Panel p => p.Background,
        Control c => c.Background,
        _ => null,
    };

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            foreach (var descendant in Walk(VisualTreeHelper.GetChild(root, i)))
            {
                yield return descendant;
            }
        }
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            yield return parent;
        }
    }

    private static DependencyObject? FindById(DependencyObject root, string id)
    {
        if (AutomationProperties.GetAutomationId(root) == id)
        {
            return root;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var hit = FindById(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }
}
