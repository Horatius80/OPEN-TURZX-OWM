// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Fonts;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Render;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// T635 / S40: missing-font window. Headless: the window is never shown, fonts go to a temp root, no network.
[Collection("Views")]
public class MissingFontsWindowTests
{
    private const string WeakText = "Slabá shoda - vzhled se znatelně změní";

    private sealed class Catalog(params string[] installed) : IFontCatalog
    {
        public bool IsInstalled(string family) => installed.Contains(family, StringComparer.OrdinalIgnoreCase);

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }
    }

    [Fact]
    public void Missing_theme_fonts_are_listed_one_row_per_family() => InCzech(temp =>
    {
        string[] referenced = { "RACE SPACE", "Mystery Font", "mystery font ", "", "   ", "Segoe UI" };
        var window = Window(temp, new Catalog("Segoe UI"), referenced);

        Assert.Equal(new[] { "RACE SPACE", "Mystery Font" }, window.Rows.Select(r => r.Family));
        var unknown = window.Rows[1];
        Assert.Null(unknown.SubstituteName);
        Assert.Equal("Chybí", unknown.Status);
        var texts = Texts(window);
        Assert.Contains("Písma motivu \"Demo\", která nejsou nainstalovaná: 2. Stáhněte volné (OFL) náhrady podobného vzhledu.", texts);
        Assert.Contains("náhradní písmo", texts);
        Assert.Contains("Bez vhodné volné náhrady - použije se systémové písmo (Segoe UI).", texts);
        Assert.Single(Buttons(window, "Fonts.Download"));
        Assert.Empty(MissingFontsWindow.Detect(new[] { "Segoe UI", "" }, new Catalog("Segoe UI")));
    });

    [Fact]
    public void RaceSpace_maps_to_RussoOne_grade_Slaba_shoda() => InCzech(temp =>
    {
        foreach (var family in new[] { "RACE SPACE", "race space", " RACE SPACE ", "Race Space Regular" })
        {
            var row = Assert.Single(Window(temp, new Catalog(), family).Rows);
            Assert.Equal("Russo One", row.SubstituteName);
            Assert.StartsWith("Slabá shoda", row.Grade);
            Assert.Equal(WeakText, row.Grade);
        }

        var texts = Texts(Window(temp, new Catalog(), "RACE SPACE"));
        Assert.Contains("Náhrada: Russo One", texts);
        Assert.Contains(WeakText, texts);
    });

    [Fact]
    public void Ofl_replacement_can_be_chosen_and_applied_without_admin() => InCzech(temp =>
    {
        byte[] fixture = { 1, 2, 3, 4 };
        var requested = new List<string>();
        var root = Path.Combine(temp, "fonts");
        var window = new MissingFontsWindow("Demo", new[] { "RACE SPACE" }, new Catalog(), root, name =>
        {
            requested.Add(name);
            return fixture;
        });

        ClickAndWait(Assert.Single(Buttons(window, "Fonts.Download")),
            () => Buttons(window, "Fonts.Download").Count == 0);

        Assert.Equal(new[] { "Russo One" }, requested);
        var file = Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(root, "Russo One", "RussoOne-Regular.ttf"), file);
        Assert.Equal(fixture, File.ReadAllBytes(file));
        Assert.Equal("Nainstalováno", window.Rows[0].Status);
        Assert.Contains("Nainstalováno", Texts(window));
        Assert.Empty(Buttons(window, "Fonts.Download"));
        // per-user default location: no elevation needed
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "open-turzx", "fonts"),
            MissingFontsWindow.DefaultFontsRoot);
    });

    [Fact]
    public void Import_from_original_folder_copies_only_missing_families_per_user() => InCzech(temp =>
    {
        var bundled = Path.Combine(RepoRoot(), "src", "OpenTurzx.App", "Assets", "Fonts");
        var original = Path.Combine(temp, "original");
        var sub = Path.Combine(original, "fonts");
        var other = Path.Combine(temp, "other");
        var root = Path.Combine(temp, "user");
        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(other);
        File.Copy(Path.Combine(bundled, "Audiowide-Regular.ttf"), Path.Combine(sub, "Audiowide-Regular.ttf"));
        File.Copy(Path.Combine(bundled, "Oxanium-VF.ttf"), Path.Combine(sub, "Oxanium-VF.ttf"));
        File.WriteAllBytes(Path.Combine(original, "broken.ttf"), new byte[] { 0, 1, 2 });
        File.Copy(Path.Combine(bundled, "Oxanium-VF.ttf"), Path.Combine(other, "Oxanium-VF.ttf"));
        var before = Snapshot(original);
        var window = new MissingFontsWindow("Demo", new[] { "Audiowide", "RACE SPACE" }, new Catalog(), root, _ => Array.Empty<byte>());

        Assert.Equal(0, window.ImportFrom(other));
        Assert.Contains("V této složce nejsou žádná chybějící písma motivu.", Texts(window));
        Assert.False(Directory.Exists(root));

        Assert.Equal(1, window.ImportFrom(original));

        var copied = Assert.Single(Directory.GetFiles(root, "*", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(root, "imported", "Audiowide-Regular.ttf"), copied);
        Assert.Equal("Nainstalováno - originál", window.Rows[0].Status);
        Assert.Equal("Chybí", window.Rows[1].Status);
        Assert.DoesNotContain("V této složce nejsou žádná chybějící písma motivu.", Texts(window));
        Assert.Equal(before, Snapshot(original));
    });

    [Fact]
    public void Vendor_fonts_are_never_bundled_in_repo()
    {
        string[] denied = { "racespace", "alienencounters", "azonix", "quantum", "geforce", "bahnschrift", "helveticaneue", "harmonyos" };
        string[] extensions = { ".ttf", ".otf", ".ttc", ".woff", ".woff2" };
        var sep = Path.DirectorySeparatorChar;
        var fonts = new[] { "src", "lang", "tests" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(RepoRoot(), d), "*", SearchOption.AllDirectories))
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !f.Contains(sep + "bin" + sep) && !f.Contains(sep + "obj" + sep))
            .ToList();

        Assert.NotEmpty(fonts);
        Assert.DoesNotContain(fonts, f =>
        {
            var name = new string(Path.GetFileName(f).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            return denied.Any(name.Contains);
        });
    }

    [Fact]
    public void Window_strings_exist_in_all_ten_packs()
    {
        string[] keys =
        {
            "fonts.title", "fonts.intro", "fonts.status.missing", "fonts.status.installed", "fonts.status.installedOriginal",
            "fonts.substitute", "fonts.grade.weak", "fonts.badge", "fonts.none", "fonts.download", "fonts.import",
            "fonts.skip", "fonts.err.folder", "fonts.err.offline", "fonts.err.hash",
        };
        foreach (var pack in new[] { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" })
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "lang", pack + ".json")));
            foreach (var key in keys)
            {
                Assert.True(doc.RootElement.TryGetProperty(key, out var v), "missing " + key + " in " + pack);
                Assert.False(string.IsNullOrWhiteSpace(v.GetString()), "empty " + key + " in " + pack);
            }
        }
    }

    [Fact]
    public void Wrong_hash_installs_nothing_and_shows_hash_error_off_the_ui_thread() => InCzech(temp =>
    {
        var root = Path.Combine(temp, "fonts");
        var handler = new FakeHandler(_ => Ok(new byte[] { 1, 2, 3, 4 }));
        var window = new MissingFontsWindow("Demo", new[] { "RACE SPACE" }, new Catalog(), root, handler);
        var button = Assert.Single(Buttons(window, "Fonts.Download"));

        ClickAndWait(button, () => Texts(window).Contains("Kontrolní součet nesouhlasí"));

        Assert.Equal(
            "https://raw.githubusercontent.com/google/fonts/1179807583d55291a13604e30b6affd988d08bb4/ofl/russoone/RussoOne-Regular.ttf",
            Assert.Single(handler.Requests).AbsoluteUri);
        Assert.NotEqual(Environment.CurrentManagedThreadId, Assert.Single(handler.Threads));
        Assert.Equal("Chybí", window.Rows[0].Status);
        Assert.Single(Buttons(window, "Fonts.Download"));
        Assert.False(Directory.Exists(root));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(404)]
    [InlineData(500)]
    public void Network_failure_retries_twice_then_reports_offline(int status) => InCzech(temp =>
    {
        var root = Path.Combine(temp, "fonts");
        var handler = new FakeHandler(_ => status == 0
            ? throw new HttpRequestException("offline")
            : new HttpResponseMessage((HttpStatusCode)status));
        var window = new MissingFontsWindow("Demo", new[] { "RACE SPACE" }, new Catalog(), root, handler);

        ClickAndWait(Assert.Single(Buttons(window, "Fonts.Download")), () => Texts(window).Contains(
            "Bez připojení k internetu. Zkuste to znovu nebo importujte písma z originální aplikace."));

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("Chybí", window.Rows[0].Status);
        Assert.False(Directory.Exists(root));
    });

    [Fact]
    public void Verified_download_installs_upstream_name_with_license_and_sweeps_tmp() => InCzech(temp =>
    {
        var root = Path.Combine(temp, "missing", "fonts");
        byte[] font = { 5, 6, 7 };
        var entry = LookAlikeFontFetcher.Entries.Single(e => e.Substitute == "Barlow Bold")
            with { Sha256 = LookAlikeFontFetcher.ComputeSha256(font) };
        var handler = new FakeHandler(r => Ok(r.RequestUri!.AbsolutePath.EndsWith("OFL.txt") ? new byte[] { 9 } : font));
        var fetcher = new LookAlikeFontFetcher(handler);

        for (var i = 0; i < 2; i++)
            Assert.True(fetcher.DownloadAsync(entry, root).GetAwaiter().GetResult().Ok);

        var folder = Path.Combine(root, "Barlow Bold");
        Assert.Equal(
            new[] { Path.Combine(folder, "Barlow-Bold.ttf"), Path.Combine(folder, "OFL.txt") },
            Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        Assert.Equal(font, File.ReadAllBytes(Path.Combine(folder, "Barlow-Bold.ttf")));
        Assert.False(Directory.Exists(Path.Combine(root, ".tmp")));
    });

    [Fact]
    public void Empty_download_is_a_hash_mismatch() => InCzech(temp =>
    {
        var root = Path.Combine(temp, "fonts");
        var fetcher = new LookAlikeFontFetcher(new FakeHandler(_ => Ok(Array.Empty<byte>())));

        var result = fetcher.DownloadAsync(LookAlikeFontFetcher.Entries[0], root).GetAwaiter().GetResult();

        Assert.Equal("fonts.err.hash", result.ErrorKey);
        Assert.False(Directory.Exists(root));
    });

    [Fact]
    public void Stale_tmp_file_is_swept_when_the_window_opens() => InCzech(temp =>
    {
        var tmp = Path.Combine(temp, "fonts", ".tmp");
        Directory.CreateDirectory(tmp);
        File.WriteAllBytes(Path.Combine(tmp, "RussoOne-Regular.ttf"), new byte[] { 1 });

        var window = Window(temp, new Catalog(), "RACE SPACE");

        Assert.False(Directory.Exists(tmp));
        Assert.Equal("Chybí", window.Rows[0].Status);
    });

    // T983 RED (user decision 2026-12-25, approved picture sheet3.png): shared DialogFrame look replaces the system title bar.
    [Fact]
    public void T983_MissingFonts_UsesDialogFrame() => InCzech(temp =>
    {
        var window = Window(temp, new Catalog("Segoe UI"), "RACE SPACE");

        Assert.Equal(WindowStyle.None, window.WindowStyle);
        Assert.Equal(ResizeMode.CanResize, window.ResizeMode);
        // Apply adds 60 px width/height so the old content keeps its client size.
        Assert.Equal(820, window.Width);
        Assert.Equal(520, window.Height);
        Assert.Equal(820, window.MinWidth);
        Assert.Equal(420, window.MinHeight);
        Assert.NotNull(CloseButton(window));
        // Row list and buttons stay reachable through the frame.
        Assert.Single(Buttons(window, "Fonts.Download"));
        Assert.NotNull(ButtonById(window, "Fonts.Import"));
        Assert.NotNull(ButtonById(window, "Fonts.Skip"));
    });

    [Fact]
    public void T983_MissingFonts_CloseButtonCloses() => InCzech(temp =>
    {
        var window = Window(temp, new Catalog("Segoe UI"), "RACE SPACE");
        var close = CloseButton(window);
        Assert.NotNull(close);

        close!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, close));
        // No Closing handler existed, so the frame close must equal the old system close (window.Close).
        Assert.False(window.IsVisible);
    });

    [Fact]
    public void T983_MissingFonts_SkipStillClosesAndIsCancel() => InCzech(temp =>
    {
        var window = Window(temp, new Catalog("Segoe UI"), "RACE SPACE");
        var skip = ButtonById(window, "Fonts.Skip");
        Assert.NotNull(skip);
        Assert.True(skip!.IsCancel, "Skip must stay the cancel (Esc) button.");

        skip.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, skip));
        Assert.False(window.IsVisible);
    });

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();
        public List<int> Threads { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            Threads.Add(Environment.CurrentManagedThreadId);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    // Clicks and pumps the dispatcher until the awaited handler has updated the window.
    private static void ClickAndWait(Button button, Func<bool> done)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => { frame.Continue = false; });
            Dispatcher.PushFrame(frame);
            Thread.Sleep(10);
        }

        Assert.True(done(), "the download did not finish");
    }

    private static MissingFontsWindow Window(string temp, IFontCatalog catalog, params string[] families) =>
        new("Demo", families, catalog, Path.Combine(temp, "fonts"), _ => Array.Empty<byte>());

    private static IEnumerable<DependencyObject> Tree(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var nested in Tree(child))
                yield return nested;
    }

    private static List<string> Texts(Window window) =>
        Tree(window).OfType<TextBlock>().Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).ToList();

    private static List<Button> Buttons(Window window, string automationId) =>
        Tree(window).OfType<Button>()
            .Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == automationId)
            .ToList();

    private static Button? ButtonById(Window window, string automationId) =>
        Buttons(window, automationId).FirstOrDefault();

    private static Button? CloseButton(Window window) => ButtonById(window, "Win.Close");

    private static List<string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => f + "|" + new FileInfo(f).Length + "|" + File.GetLastWriteTimeUtc(f).Ticks)
            .ToList();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    // STA thread, Czech pack behind the DialogHelper.T seam, own temp folder.
    private static void InCzech(Action<string> body) => InLanguage("cs", body);

    private static void InLanguage(string tag, Action<string> body)
    {
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = tag });
        var temp = Path.Combine(Path.GetTempPath(), "owm-missing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new System.Threading.Thread(() =>
        {
            var previous = DialogHelper.Translate;
            OpenTurzx.App.Tests.Views.OffscreenGuard.Install();
            try
            {
                DialogHelper.Translate = loc.Get;
                body(temp);
            }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            finally
            {
                DialogHelper.Translate = previous;
                OpenTurzx.App.Tests.Views.OffscreenGuard.Uninstall();
            }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        // WPF keeps read font files mapped until the glyph typeface is finalized.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        try { Directory.Delete(temp, true); }
        catch (UnauthorizedAccessException ex) { Console.WriteLine("temp cleanup: " + ex.Message); }
        catch (IOException ex) { Console.WriteLine("temp cleanup: " + ex.Message); }
        error?.Throw();
    }

    // T1011: rail icon F7E5 (text font) in IconFont; both buttons = shared S20.Btn shape, label never touches the edges.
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
    public void T1011_MissingFonts_IconAndSharedButtons(string tag)
    {
        // UiSession loads the application resources (IconFont lives in App.xaml).
        using var ui = new OpenTurzx.App.Tests.Views.UiSession();
        var loc = new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(RepoRoot(), "lang"), Setting = tag });
        var temp = Path.Combine(Path.GetTempPath(), "owm-t1011-" + Guid.NewGuid().ToString("N"));
        var previous = DialogHelper.Translate;
        try
        {
            DialogHelper.Translate = loc.Get;
            var window = ui.ShowOffscreen(() =>
            {
                var w = Window(temp, new Catalog("Segoe UI"), "RACE SPACE");
                w.Width = w.MinWidth;
                return w;
            });
            ui.Invoke(() =>
            {
                window.UpdateLayout();
                Assert.Contains(Tree(window).OfType<TextBlock>(),
                    t => t.Text == "\uF7E5" && Equals(t.FontFamily, window.FindResource("IconFont")));
                var style = window.FindResource("S20.Btn");
                foreach (var b in new[] { ButtonById(window, "Fonts.Import")!, ButtonById(window, "Fonts.Skip")! })
                {
                    Assert.Same(style, b.Style);
                    Assert.Equal((19d, 40d, 40d), (b.FontSize, b.Height, b.ActualHeight));
                    var text = new System.Windows.Media.FormattedText((string)b.Content, System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, new System.Windows.Media.Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch),
                        b.FontSize, System.Windows.Media.Brushes.Black, 1d);
                    Assert.True(b.ActualWidth >= text.Width + 32d, $"{tag}: {b.ActualWidth} vs label {text.Width}");
                    Assert.True(b.TranslatePoint(new Point(b.ActualWidth, 0), window).X <= window.ActualWidth, $"{tag}: leaves the window");
                }

                return true;
            });
        }
        finally
        {
            DialogHelper.Translate = previous;
        }
    }
}
