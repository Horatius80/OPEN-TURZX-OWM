// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T032 RED: the rail build line (ui.rail.build) and the About window title come from the lang pack, not English literals.
[Collection("Views")]
public class T032LocalizedLiteralsTests
{
    private const string BuildKey = "ui.rail.build";
    private const string BuildText = "Open TURZX v{version} | {date}";

    private static readonly string[] Tags = { "en", "cs", "de", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" };

    public static IEnumerable<object[]> AllTags => Tags.Select(t => new object[] { t });

    // ---- (1) source scan: only the two literals named by the ticket ----

    [Fact]
    public void RailView_BuildLine_DoesNotConcatenateEnglishLiteral()
    {
        var source = File.ReadAllText(RepoFile("src", "OpenTurzx.App", "Views", "RailView.xaml.cs"));

        Assert.DoesNotMatch(new Regex("\"Open TURZX v\""), source);
        Assert.Contains("\"" + BuildKey + "\"", source);
    }

    [Fact]
    public void AboutWindow_TitleFallback_HasNoEnglishAboutLiteral()
    {
        var source = File.ReadAllText(RepoFile("src", "OpenTurzx.App", "Views", "AboutWindow.xaml.cs"));

        Assert.DoesNotMatch(new Regex("\"About\""), source);
    }

    // ---- (2) pack key in all ten packs ----

    [Theory]
    [MemberData(nameof(AllTags))]
    public void Pack_HasRailBuildKey_WithNamedPlaceholders(string tag)
    {
        var pack = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(LangDir(), tag + ".json")))!;
        var value = pack[BuildKey]?.GetValue<string>();

        Assert.False(string.IsNullOrEmpty(value), $"{tag}.json must define '{BuildKey}'.");
        Assert.Contains("{version}", value);
        Assert.Contains("{date}", value);
        // brand + version are language-neutral: every pack carries the en text (T032 manifest)
        Assert.Equal(BuildText, value);
    }

    // ---- (3) rendered rail build text ----

    [Fact]
    public void Rail_BuildText_WithEnShellModel_EqualsOldOutput()
    {
        using var ui = new UiSession();

        var text = RenderBuildText(ui, ShellWith(LangDir()));

        Assert.Equal(OldOutput(), text);
    }

    [Fact]
    public void Rail_BuildText_FollowsPackValue()
    {
        var dir = FakePackDir(pack => pack[BuildKey] = "BUILD {version} / {date}");
        try
        {
            using var ui = new UiSession();

            var text = RenderBuildText(ui, ShellWith(dir));

            Assert.Equal("BUILD " + AppVersion() + " / " + BuildDateText(), text);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public void Rail_BuildText_WithNullDataContext_StillRendersOldOutput()
    {
        using var ui = new UiSession();

        var text = RenderBuildText(ui, null);

        Assert.Equal(OldOutput(), text);
    }

    // ---- (4) AboutWindow title ----

    [Fact]
    public void AboutWindow_Title_FollowsPackLabel()
    {
        var dir = FakePackDir(pack => pack["nav.about.label"] = "ABOUT-FAKE");
        try
        {
            using var ui = new UiSession();

            var title = AboutTitle(ui, ShellWith(dir));

            Assert.Equal("ABOUT-FAKE", title);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public void AboutWindow_Title_MissingKey_ShowsMarkerNotEnglish()
    {
        var dir = FakePackDir(pack => pack.Remove("nav.about.label"));
        try
        {
            using var ui = new UiSession();

            var title = AboutTitle(ui, ShellWith(dir));

            Assert.Equal("[!nav.about.label]", title);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(dir)!, recursive: true);
        }
    }

    [Fact]
    public void AboutWindow_Title_NonShellDataContext_IsEmpty()
    {
        using var ui = new UiSession();

        var title = AboutTitle(ui, new object());

        Assert.Equal(string.Empty, title);
    }

    // ---- helpers ----

    private static string AboutTitle(UiSession ui, object dataContext) => ui.Invoke(() =>
    {
        var window = new AboutWindow();
        window.DataContext = dataContext;
        return window.Title;
    });

    private static string RenderBuildText(UiSession ui, object? dataContext)
    {
        var rail = ui.Invoke(() => new RailView());
        ui.ShowOffscreen(() => new Window { Width = 240, Height = 640, Content = rail });
        return ui.Invoke(() =>
        {
            if (dataContext is not null)
            {
                rail.DataContext = dataContext;
            }

            rail.UpdateLayout();
            return ((TextBlock)rail.FindName("Version")).Text;
        });
    }

    private static ShellModel ShellWith(string langDir)
    {
        var src = new FakeDeviceSource(new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0));
        var dialogs = new FakeDialogService();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = langDir, Setting = "en" });
        return new ShellModel(new DeviceListViewModel(src, dialogs),
            new ThemeLibraryViewModel(src, new FakeThemeLibrary(), dialogs),
            new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
            new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
            new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UnixEpoch), loc);
    }

    // Copies the real en.json into a temp lang folder, applies the edit, returns the lang folder path.
    private static string FakePackDir(Action<JsonObject> edit)
    {
        var root = Path.Combine(Path.GetTempPath(), "t032-lang-" + Guid.NewGuid().ToString("N"));
        var langDir = Path.Combine(root, "lang");
        Directory.CreateDirectory(langDir);
        var pack = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(LangDir(), "en.json")))!;
        edit(pack);
        File.WriteAllText(Path.Combine(langDir, "en.json"), pack.ToJsonString());
        return langDir;
    }

    // Exactly what RailView rendered before T032 (look-preserving): literal + version + " | " + build date.
    private static string OldOutput() => "Open TURZX v" + AppVersion() + " | " + BuildDateText();

    private static string AppVersion()
    {
        var assembly = typeof(RailView).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = !string.IsNullOrWhiteSpace(info) ? info : assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version ?? "0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus > 0 ? version[..plus] : version;
    }

    private static string BuildDateText() =>
        File.GetLastWriteTime(typeof(RailView).Assembly.Location).ToString("d", CultureInfo.CurrentCulture);

    private static string LangDir() => RepoFile("lang");

    private static string RepoFile(params string[] parts)
    {
        var rel = Path.Combine(parts);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            {
                return Path.Combine(dir.FullName, rel);
            }
        }

        throw new DirectoryNotFoundException("Repo root (OpenTurzx.sln) not found above " + AppContext.BaseDirectory);
    }
}
