// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.Fonts;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// T893 slice 1 (RED): missing-font window triggers on editor open and gallery theme apply.
// Off-screen only, temp ThemesRoot + FontsRoot, fake HTTP handler, never DefaultFontsRoot.
[Collection("Views")]
public class MissingFontsTriggerTests
{
    private const string Missing = "RACE SPACE";
    private const string Absent = "OWM Absent Font 893";

    [Fact]
    public void DONE1_EditorOpen_ShowsOneWindowWithMissingFamilyRow()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Ed1", Missing);
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenTheme(key));
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            var shown = Assert.Single(rig.Shown);
            Assert.Contains(Missing, shown.Rows.Select(r => r.Family));
        });
    }

    [Fact]
    public void DONE2_GalleryApply_ShowsOneWindow()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Apply1", Missing);
            var item = rig.ItemFor(key);
            rig.Ui.Invoke(() => rig.Shell.ActiveThemeItem = item);
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            Assert.Single(rig.Shown);
        });
    }

    [Fact]
    public void DONE3_EditorOpenDocument_FileOpenStyle_ShowsWindow()
    {
        InRig(rig =>
        {
            var model = new OpenThemeDocument
            {
                Name = "Import3",
                Canvas = new OpenCanvas { Width = 480, Height = 320 },
                Elements = new OpenElement[] { Label("l1", Missing) },
            };
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenDocument(new EditorDocument(model, new FixedClock())));
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            Assert.Single(rig.Shown);
        });
    }

    [Fact]
    public void DONE4_NothingMissingOrEmbedded_ShowsNoWindow()
    {
        InRig(rig =>
        {
            var builtIn = rig.AddTheme("Builtin4", "Segoe UI");
            var item = rig.ItemFor(builtIn);
            rig.Ui.Invoke(() => rig.Shell.ActiveThemeItem = item);
            rig.PumpUntil(() => false, 200);

            Assert.Empty(rig.Shown);
        });
    }

    [Fact]
    public void DONE4b_EmbeddedAsset_ShowsNoWindow()
    {
        InRig(rig =>
        {
            var font = FindBundledFont();
            var model = new OpenThemeDocument
            {
                Name = "Embedded4b",
                Canvas = new OpenCanvas { Width = 480, Height = 320 },
                Elements = new OpenElement[] { Label("l1", Missing, "embedded.ttf") },
                Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["embedded.ttf"] = File.ReadAllBytes(font) },
            };
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenDocument(new EditorDocument(model, new FixedClock())));
            rig.PumpUntil(() => false, 200);

            Assert.Empty(rig.Shown);
        });
    }

    [Fact]
    public void DONE5_OncePerSession_SkipThenReapplyShowsAgain()
    {
        InRig(rig =>
        {
            var k1 = rig.AddTheme("Once5a", Missing);
            var k2 = rig.AddTheme("Once5b", Absent);
            rig.Apply(k1);
            rig.PumpUntil(() => rig.Shown.Count == 1);
            rig.Apply(k1); // same selection re-push: no re-arm
            rig.PumpUntil(() => false, 150);
            Assert.Single(rig.Shown);

            rig.Ui.Invoke(() => rig.Shown[0].Close()); // Skip
            rig.Apply(k2);
            rig.PumpUntil(() => rig.Shown.Count == 2);
            rig.Ui.Invoke(() => rig.Shown[1].Close());
            rig.Apply(k1); // picked again after Skip -> shown again
            rig.PumpUntil(() => rig.Shown.Count == 3);
            Assert.Equal(3, rig.Shown.Count);
        });
    }

    [Fact]
    public void DONE6_WindowIsNotActivatedAndShowActivatedFalse()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Focus6", Missing);
            rig.Apply(key);
            rig.PumpUntil(() => rig.Shown.Count == 1);

            var window = rig.Shown[0];
            Assert.True(rig.Ui.Invoke(() => window.IsVisible)); // non-vacuous: the window really shows
            Assert.False(rig.Ui.Invoke(() => window.IsActive));
            Assert.False(rig.Ui.Invoke(() => window.ShowActivated));
        });
    }

    [Fact]
    public void DONE7_DownloadClick_HitsFontHandlerOnly()
    {
        InRig(rig =>
        {
            var defaultBefore = Snapshot(DefaultFontsRootPath());
            var key = rig.AddTheme("Dl7", Missing);
            rig.Apply(key);
            rig.PumpUntil(() => rig.Shown.Count == 1);

            var window = rig.Shown[0];
            var button = rig.Ui.Invoke(() => Buttons(window, "Fonts.Download").Single());
            rig.Ui.Invoke(() => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
            rig.PumpUntil(() => rig.Handler.Requests.Count > 0);

            Assert.NotEmpty(rig.Handler.Requests);
            Assert.All(rig.Handler.Requests, uri => Assert.True(uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps));
            Assert.Equal(defaultBefore, Snapshot(DefaultFontsRootPath()));
        });
    }

    [Fact]
    public void EDGE_NoElements_ShowsNoWindow()
    {
        InRig(rig =>
        {
            var model = new OpenThemeDocument { Name = "Empty", Canvas = new OpenCanvas { Width = 10, Height = 10 } };
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenDocument(new EditorDocument(model, new FixedClock())));
            rig.PumpUntil(() => false, 200);

            Assert.Empty(rig.Shown);
        });
    }

    [Fact]
    public void EDGE_BrokenEmbeddedAsset_ListsFamily()
    {
        InRig(rig =>
        {
            var model = new OpenThemeDocument
            {
                Name = "Broken",
                Canvas = new OpenCanvas { Width = 10, Height = 10 },
                Elements = new OpenElement[] { Label("l1", Missing, "broken.ttf") },
                Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["broken.ttf"] = new byte[] { 1, 2, 3 } },
            };
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenDocument(new EditorDocument(model, new FixedClock())));
            rig.PumpUntil(() => rig.Shown.Count == 1);

            Assert.Contains(Missing, rig.Shown[0].Rows.Select(r => r.Family));
        });
    }

    [Fact]
    public void EDGE_WhitespaceFamily_IsIgnoredAndDuplicatesCollapse()
    {
        var theme = new OpenThemeDocument
        {
            Name = "Dups",
            Canvas = new OpenCanvas { Width = 10, Height = 10 },
            Elements = new OpenElement[]
            {
                Label("a", "   "),
                Label("b", "RACE SPACE"),
                Label("c", "race space "),
            },
        };
        var families = MissingFontsWindow.ThemeFamilies(theme, new EmptyCatalog());

        Assert.Equal(new[] { "RACE SPACE" }, families);
    }

    [Fact]
    public void EDGE_LoadFolderBrokenTheme_LogsAndShowsNoWindow()
    {
        InRig(rig =>
        {
            var key = rig.AddBrokenFolder("Corrupt");
            rig.Apply(key);
            rig.PumpUntil(() => false, 200);

            Assert.Empty(rig.Shown);
        });
    }

    [Fact]
    public void EDGE_ThemesRootNull_ShowsNothing()
    {
        InRig(rig =>
        {
            rig.Ui.Invoke(() => rig.Win.ThemesRoot = null);
            rig.CheckByKey("Ghost");
            rig.PumpUntil(() => false, 150);

            Assert.Empty(rig.Shown);
        });
    }

    [Fact]
    public void EDGE_SecondEditorSameTheme_NoDuplicateWindow()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Dup", Missing);
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenTheme(key));
            rig.PumpUntil(() => rig.Shown.Count == 1);
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenTheme(key));
            rig.PumpUntil(() => false, 150);

            Assert.Single(rig.Shown);
        });
    }

    [Fact]
    public void EDGE_TwoDifferentThemes_TwoWindows()
    {
        InRig(rig =>
        {
            var a = rig.AddTheme("TwoA", Missing);
            var b = rig.AddTheme("TwoB", Absent);
            rig.Apply(a);
            rig.PumpUntil(() => rig.Shown.Count == 1);
            rig.Apply(b);
            rig.PumpUntil(() => rig.Shown.Count == 2);

            Assert.Equal(2, rig.Shown.Count);
        });
    }

    // T902: library import (Imp window path) runs the font check.
    [Fact]
    public void T902_DONE1_ImportMissingFontFlat_ShowsOneWindow()
    {
        InRig(rig =>
        {
            var adapter = rig.ImportAdapter();
            var outcome = rig.Import(adapter, rig.SourceZip("Imp1", Missing));
            Assert.Equal(ThemeImportStatus.Imported, outcome.Status);
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            var shown = Assert.Single(rig.Shown);
            Assert.Contains(Missing, shown.Rows.Select(r => r.Family));
        });
    }

    [Fact]
    public void T902_DONE2_ImportSizedLayout_ShowsOneWindow()
    {
        InRig(rig =>
        {
            var adapter = rig.ImportAdapter((480, 320));
            var outcome = rig.Import(adapter, rig.SourceZip("Imp2", Missing));
            Assert.Equal(ThemeImportStatus.Imported, outcome.Status);
            Assert.NotEmpty(Directory.GetDirectories(Path.Combine(rig.ThemesRoot, OpenTurzx.Core.Library.ThemeLibrary.ResolutionFolderName(480, 320))));
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            Assert.Single(rig.Shown);
        });
    }

    [Fact]
    public void T902_DONE3_ReimportSameFileSkip_IsDuplicateAndStillOneWindow()
    {
        InRig(rig =>
        {
            var adapter = rig.ImportAdapter();
            var zip = rig.SourceZip("Imp3", Missing);
            Assert.Equal(ThemeImportStatus.Imported, rig.Import(adapter, zip).Status);
            rig.PumpUntil(() => rig.Shown.Count >= 1);
            Assert.Single(rig.Shown);

            Assert.Equal(ThemeImportStatus.Duplicate, rig.Import(adapter, zip).Status);
            rig.PumpUntil(() => false, 200);

            Assert.Single(rig.Shown);
        });
    }

    [Fact]
    public void T902_DONE4_ImportBuiltInFont_ShowsNoWindow()
    {
        InRig(rig =>
        {
            var adapter = rig.ImportAdapter();
            var outcome = rig.Import(adapter, rig.SourceZip("Imp4", "Segoe UI"));
            Assert.Equal(ThemeImportStatus.Imported, outcome.Status);
            rig.PumpUntil(() => false, 200);

            Assert.Empty(rig.Shown);
        });
    }

    [Fact]
    public void T902_DONE5_ImportCorruptZip_FailsAndShowsNoWindow()
    {
        InRig(rig =>
        {
            var adapter = rig.ImportAdapter();
            var outcome = rig.Import(adapter, rig.CorruptZip("Imp5"));
            Assert.Equal(ThemeImportStatus.Failed, outcome.Status);
            rig.PumpUntil(() => false, 200);

            Assert.Empty(rig.Shown);
        });
    }

    // T903: RED test - theme with missing font in a sized folder (480x320) triggers window on CheckThemeFontsByKey.
    [Fact]
    public void T903_CHECKBYKEY_SizedFolder_ShowsOneWindow()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Sized903", Missing);
            // Move theme into a sized folder to simulate a gallery theme in a resolution subdirectory.
            var flatDir = Path.Combine(rig.ThemesRoot, key);
            var sizedDir = Path.Combine(rig.ThemesRoot, "480x320");
            Directory.CreateDirectory(sizedDir);
            Directory.Move(flatDir, Path.Combine(sizedDir, key));

            rig.CheckByKey(key);
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            var shown = Assert.Single(rig.Shown);
            Assert.Contains(Missing, shown.Rows.Select(r => r.Family));
        });
    }

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero); }

    private static OpenElement Label(string id, string family, string? asset = null) => new OpenLabelElement
    {
        Kind = "label",
        Id = id,
        Title = id,
        Font = new OpenFont { Family = family, FontAsset = asset, Fallback = Array.Empty<string>() },
    };

    private static string DefaultFontsRootPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "open-turzx", "fonts");

    private static List<string> Snapshot(string folder) =>
        !Directory.Exists(folder) ? new List<string>()
            : Directory.GetFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal).ToList();

    private static string FindBundledFont()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var hit = Directory.Exists(dir.FullName) ? Directory.EnumerateFiles(dir.FullName, "*.ttf", SearchOption.AllDirectories).FirstOrDefault() : null;
            if (hit is not null) return hit;
        }

        throw new FileNotFoundException("No bundled .ttf found for the embedded-asset test.");
    }

    // T905: with no FontHandler injected, the download client is the NetworkGuard over the real transport (updates off).
    // Never clicks Download, so no request leaves the test.
    [Fact]
    public void T905_DefaultFontHandlerIsNetworkGuard()
    {
        InRig(rig =>
        {
            rig.Ui.Invoke(() => rig.Win.FontHandler = null);
            var key = rig.AddTheme("Dl7", Missing);
            rig.Apply(key);
            rig.PumpUntil(() => rig.Shown.Count == 1);

            var window = rig.Shown[0];
            var fetcher = Field(window, "_fetcher");
            Assert.NotNull(fetcher);
            var handler = Field(fetcher!, "_handler");
            var guard = Assert.IsType<OpenTurzx.Core.Shell.NetworkGuardHandler>(handler);
            Assert.False((bool?)Field(guard, "_updates"));

            var inner = Assert.IsType<SocketsHttpHandler>(guard.InnerHandler);
            Assert.False(inner.AllowAutoRedirect);
            Assert.False(inner.UseCookies);
            Assert.Empty(rig.Handler.Requests);
        });
    }

    // T908: two missing-font windows opened from the same MainWindow without FontHandler reuse the same handler instance.
    // T912: Editor open finds a theme stored in a sized folder (480x320/<id>) via EditorOpener.
    [Fact]
    public void T912_EDITOROPENER_SizedFolder_ShowsOneWindow()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Sized912", Missing);
            var flatDir = Path.Combine(rig.ThemesRoot, key);
            var sizedDir = Path.Combine(rig.ThemesRoot, "480x320");
            Directory.CreateDirectory(sizedDir);
            Directory.Move(flatDir, Path.Combine(sizedDir, key));

            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenTheme(key));
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            var shown = Assert.Single(rig.Shown);
            Assert.Contains(Missing, shown.Rows.Select(r => r.Family));
        });
    }

    // T912: Flat-folder theme still works with EditorOpener (no regression).
    [Fact]
    public void T912_EDITOROPENER_FlatFolder_ShowsOneWindow()
    {
        InRig(rig =>
        {
            var key = rig.AddTheme("Flat912", Missing);
            rig.Ui.Invoke(() => rig.Win.EditorOpener!.OpenTheme(key));
            rig.PumpUntil(() => rig.Shown.Count >= 1);

            var shown = Assert.Single(rig.Shown);
            Assert.Contains(Missing, shown.Rows.Select(r => r.Family));
        });
    }

    [Fact]
    public void T908_TwoWindows_ShareDefaultHandlerInstance()
    {
        InRig(rig =>
        {
            rig.Ui.Invoke(() => rig.Win.FontHandler = null);
            var k1 = rig.AddTheme("TwoA", Missing);
            var k2 = rig.AddTheme("TwoB", Absent);
            rig.Apply(k1);
            rig.PumpUntil(() => rig.Shown.Count == 1);
            rig.Apply(k2);
            rig.PumpUntil(() => rig.Shown.Count == 2);

            Assert.Equal(2, rig.Shown.Count);
            var h1 = Field(Field(rig.Shown[0], "_fetcher")!, "_handler");
            var h2 = Field(Field(rig.Shown[1], "_fetcher")!, "_handler");
            Assert.NotNull(h1);
            Assert.NotNull(h2);
            Assert.Same(h1, h2);
        });
    }

    private static object? Field(object target, string name) =>
        target.GetType().GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(target);

    private static void InRig(Action<Rig> body)
    {
        using var rig = new Rig();
        body(rig);
    }

    // T909: Rig.Dispose must survive a shared Application.Current created on another thread.
    [Fact]
    public void T909_Dispose_WorksWithSharedApplicationThread()
    {
        using var app = UiSession.OnApplicationThread();
        InRig(_ => { });
    }

    // Owns temp roots, the off-screen MainWindow, the fake handler and the captured missing-font windows.
    private sealed class Rig : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "owm-t893-" + Guid.NewGuid().ToString("N"));
        private readonly Dictionary<string, OpenThemeDocument> _themes = new(StringComparer.Ordinal);
        public UiSession Ui { get; } = new();
        public FakeHandler Handler { get; } = new(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        public List<MissingFontsWindow> Shown { get; } = new();
        public MainWindow Win { get; }
        public ShellModel Shell => Ui.Invoke(() => (ShellModel)Win.DataContext!);

        public Rig()
        {
            ThemesRoot = Path.Combine(_root, "themes");
            Directory.CreateDirectory(ThemesRoot);
            Directory.CreateDirectory(Path.Combine(_root, "fonts"));
            Win = Ui.Invoke(() =>
            {
                var list = new DeviceListViewModel(new FakeDeviceSource(), new FakeDialogService());
                var themes = new ThemeLibraryViewModel(new FakeDeviceSource(), new FakeThemeLibrary("Ed1", "Apply1", "Builtin4", "Once5a", "Once5b", "Focus6", "Dl7", "Corrupt", "Dup", "TwoA", "TwoB"), new FakeDialogService());
                var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());
                var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService());
                var window = Ui.ShowOffscreen(() => new MainWindow(list, themes, settings, weather, Loc()));
                var main = (MainWindow)window;
                main.FontsRoot = Path.Combine(_root, "fonts");
                main.FontHandler = Handler;
                main.ThemesRoot = ThemesRoot;
                main.BeforeEditorShow = w => w.Left = w.Top = -32000;
                main.BeforeShowMissingFonts = w => Shown.Add(w);
                return main;
            });
        }

        public string ThemesRoot { get; }

        public string AddTheme(string key, string family)
        {
            var model = new OpenThemeDocument
            {
                Name = key,
                Canvas = new OpenCanvas { Width = 480, Height = 320 },
                Elements = new OpenElement[] { Label("l1", family) },
            };
            Extract(model, key);
            _themes[key] = model;
            return key;
        }

        public string AddBrokenFolder(string key)
        {
            var dir = Path.Combine(ThemesRoot, key);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "theme.json"), "{ not json");
            return key;
        }

        public LibraryImportAdapter ImportAdapter((int Width, int Height)? resolution = null)
        {
            var library = new OpenTurzx.Core.Library.ThemeLibrary(ThemesRoot);
            var source = new LibraryThemeSource(library, ThemesRoot, () => resolution);
            return new LibraryImportAdapter(source, LibraryImportAdapter.FontCheck(() => Win));
        }

        // Source archive outside ThemesRoot, so only the import puts it into the library.
        public string SourceZip(string name, string family)
        {
            var zip = Path.Combine(_root, name + ".zip");
            using var stream = File.Create(zip);
            OpenThemeWriter.Save(new OpenThemeDocument
            {
                Name = name,
                Canvas = new OpenCanvas { Width = 480, Height = 320 },
                Elements = new OpenElement[] { Label("l1", family) },
            }, stream);
            return zip;
        }

        public string CorruptZip(string name)
        {
            var zip = Path.Combine(_root, name + ".zip");
            File.WriteAllText(zip, "not a zip");
            return zip;
        }

        // Off the UI thread, as ImportWindow does.
        public ThemeImportOutcome Import(LibraryImportAdapter adapter, string path)
        {
            var task = Task.Run(() => adapter.ImportFile(path, DuplicatePolicy.Skip));
            PumpUntil(() => task.IsCompleted);
            Assert.True(task.IsCompleted, "import did not finish");
            return task.GetAwaiter().GetResult();
        }

        public ThemeItem ItemFor(string key) => Ui.Invoke(() => Shell.ThemeItems.Single(i => i.Index == Shell.Themes.Keys.ToList().IndexOf(key)));

        public void Apply(string key)
        {
            var item = ItemFor(key);
            Ui.Invoke(() => Shell.ActiveThemeItem = item);
        }

        public void CheckByKey(string key) => Ui.Invoke(() => Win.CheckThemeFontsByKey(key, true));

        public void PumpUntil(Func<bool> done, int waitMs = 5000)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done() && watch.Elapsed < TimeSpan.FromMilliseconds(waitMs))
            {
                Ui.Invoke(() =>
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                    Dispatcher.PushFrame(frame);
                });
                Thread.Sleep(10);
            }
        }

        private void Extract(OpenThemeDocument model, string key)
        {
            var zip = Path.Combine(_root, key + ".zip");
            using (var stream = File.Create(zip))
            {
                OpenThemeWriter.Save(model, stream);
            }
            var dest = Path.Combine(ThemesRoot, key);
            ZipFile.ExtractToDirectory(zip, dest);
        }

        public void Dispose()
        {
            Ui.Invoke(() =>
            {
                foreach (var w in Shown.ToList())
                {
                    w.Close();
                }

                var current = Application.Current;
                if (current is not null && current.Dispatcher.CheckAccess())
                {
                    foreach (var w in current.Windows.OfType<Window>().ToList())
                    {
                        if (w is not MainWindow) w.Close();
                    }
                }
            });
            Ui.Dispose();
            try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        }

        private static OpenTurzx.Core.Localization.LocalizationService Loc() =>
            new(new LocalizationOptions { ShippedDir = FindLang(), Setting = "en" });

        private static string FindLang()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "lang", "en.json"))) return Path.Combine(dir.FullName, "lang");
            }

            throw new FileNotFoundException("Repo lang/en.json not found.");
        }
    }

    private static IEnumerable<Button> Buttons(Window window, string automationId) =>
        Tree(window).OfType<Button>()
            .Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == automationId);

    private static IEnumerable<DependencyObject> Tree(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var nested in Tree(child))
                yield return nested;
    }

    private sealed class EmptyCatalog : IFontCatalog
    {
        public bool IsInstalled(string family) => false;

        public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
        {
            family = string.Empty;
            return false;
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }
}
