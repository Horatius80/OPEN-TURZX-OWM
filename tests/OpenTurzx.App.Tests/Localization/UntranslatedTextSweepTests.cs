// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Dialogs;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Editor.Views;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using StatusBar = OpenTurzx.App.Editor.Views.StatusBar;
using Xunit;

namespace OpenTurzx.App.Tests.Localization;

// T1087: every visible text of every window must come from the language pack.
[Collection("Views")]
public class UntranslatedTextSweepTests
{
    // Exact texts (no wildcards) that are legitimately not translated.
    private static readonly Dictionary<string, string> AllowList = BuildAllowList();

    private static Dictionary<string, string> BuildAllowList()
    {
        var list = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CPU"] = "hardware abbreviation",
            ["GPU"] = "hardware abbreviation",
            ["RAM"] = "hardware abbreviation",
            ["FAN"] = "hardware abbreviation",
            ["FPS"] = "unit",
            ["ID"] = "technical abbreviation",
            ["X"] = "coordinate axis",
            ["Y"] = "coordinate axis",
            ["ms"] = "unit",
            ["Hz"] = "unit",
            ["W"] = "unit (watt / width)",
            ["°C"] = "unit",
            ["TURZX"] = "brand name",
            ["Open"] = "brand name",
            ["OWM"] = "brand name",
            ["Open TURZX 1.0"] = "brand name",
            ["TURZX - 1920 x 480"] = "screen model name",
            ["Čeština ( )"] = "language autonym; parentheses left around the translated name",
            ["Deutsch ( )"] = "language autonym; parentheses left around the translated name",
            ["Français ( )"] = "language autonym; parentheses left around the translated name",
            ["Magyar ( )"] = "language autonym; parentheses left around the translated name",
            ["日本語 ( )"] = "language autonym; parentheses left around the translated name",
            ["한국어 ( )"] = "language autonym; parentheses left around the translated name",
            ["Slovenčina ( )"] = "language autonym; parentheses left around the translated name",
            ["简体中文 ( )"] = "language autonym; parentheses left around the translated name",
            ["繁體中文 ( )"] = "language autonym; parentheses left around the translated name",
            ["Čeština"] = "language autonym",
            ["Deutsch"] = "language autonym",
            ["English"] = "language autonym",
            ["Français"] = "language autonym",
            ["Magyar"] = "language autonym",
            ["日本語"] = "language autonym",
            ["한국어"] = "language autonym",
            ["Slovenčina"] = "language autonym",
            ["简体中文"] = "language autonym",
            ["繁體中文"] = "language autonym",
            ["en"] = "language tag",
            ["MHz"] = "unit",
            ["GB"] = "unit",
            ["RPM"] = "unit",
            ["320 x 240 px"] = "unit",
            ["#FFFFFF"] = "colour value (data)",
            ["#D3D3D3"] = "colour value (data)",
            ["#40FFFFFF"] = "colour value (data)",
            ["W-BINDING:  0"] = "diagnostic code, message itself is translated",
            ["E-PATH:"] = "diagnostic code, message itself is translated",
            [".turtheme"] = "file extension of a user file name",
            ["AMD Ryzen 7\n7700"] = "sample hardware data (SeedSource / system)",
            ["NVIDIA GeForce\nRTX 4080 SUPER"] = "sample hardware data (SeedSource / system)",
            ["4136M"] = "sample hardware data (SeedSource / system)",
            ["1161R"] = "sample hardware data (SeedSource / system)",
            ["2595M"] = "sample hardware data (SeedSource / system)",
            ["1301R"] = "sample hardware data (SeedSource / system)",
            ["64G"] = "sample hardware data (SeedSource / system)",
            ["37687M"] = "sample hardware data (SeedSource / system)",
            ["25435M"] = "sample hardware data (SeedSource / system)",
            ["4KiB/s"] = "sample hardware data (SeedSource / system)",
            ["10KiB/s"] = "sample hardware data (SeedSource / system)",
            ["C: 46%"] = "sample hardware data (SeedSource / system)",
            ["C:/"] = "sample hardware data (SeedSource / system)",
            ["D: 52%"] = "sample hardware data (SeedSource / system)",
            ["D:/"] = "sample hardware data (SeedSource / system)",
            ["X: 76%"] = "sample hardware data (SeedSource / system)",
            ["X:/"] = "sample hardware data (SeedSource / system)",
            ["27W"] = "sample hardware data (SeedSource / system)",
            ["1,21V"] = "sample hardware data (SeedSource / system)",
            ["58W"] = "sample hardware data (SeedSource / system)",
            ["1,01V"] = "sample hardware data (SeedSource / system)",
            ["4136\u00a0MHz"] = "sample hardware data (SeedSource / system)",
            ["47 °C"] = "sample hardware data (SeedSource / system)",
            ["2595\u00a0MHz"] = "sample hardware data (SeedSource / system)",
            ["31 °C"] = "sample hardware data (SeedSource / system)",
            ["58\u00a0W"] = "sample hardware data (SeedSource / system)",
            ["1161\u00a0RPM"] = "sample hardware data (SeedSource / system)",
            ["1301\u00a0RPM"] = "sample hardware data (SeedSource / system)",
            ["64\u00a0GB"] = "sample hardware data (SeedSource / system)",
            ["C:"] = "sample hardware data (SeedSource / system)",
            ["D:"] = "sample hardware data (SeedSource / system)",
            ["X:"] = "sample hardware data (SeedSource / system)",
            ["Italiano ( )"] = "language autonym; parentheses left around the translated name",
            ["Polski ( )"] = "language autonym; parentheses left around the translated name",
            ["Українська ( )"] = "language autonym; parentheses left around the translated name",
            ["Italiano"] = "language autonym",
            ["Polski"] = "language autonym",
            ["Українська"] = "language autonym",
            ["Open TURZX OWM"] = "brand name",
            ["4 FPS"] = "fixed default frame rate label",
            ["27\u00a0W"] = "sample hardware data (SeedSource / system)",
            ["1,21\u00a0V"] = "sample hardware data (SeedSource / system)",
            ["64\u00a0GiB"] = "sample hardware data (SeedSource / system)",
            ["V"] = "unit",
            ["GiB"] = "unit",
            ["\u00b7  201 MiB"] = "download size: number and unit",
            ["84 / 201 MiB"] = "download size: number and unit",
        };
        // Build identity (version and commit of the product assembly).
        var full = typeof(MainWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var parts = full.Split('+');
        list[full] = list["v" + parts[0]] = "product version";
        if (parts.Length > 1) list[parts[1]] = list[parts[1][..7]] = "commit hash";
        return list;
    }

    // Real defects (window, id, text, file:line, follow-up group). A fixed entry left here fails the test.
    private static readonly Known[] KnownUntranslated = BuildKnown();

    private static Known[] BuildKnown() => new Known[]
    {
        new("about", "Abt.Licenses", "_Copy", "src/OpenTurzx.App/Views/AboutView.xaml:100", "T1271-NEXT"),
        new("about", "Abt.Licenses", "Select A_ll", "src/OpenTurzx.App/Views/AboutView.xaml:100", "T1271-NEXT"),
    };

    private sealed record Known(string Window, string Id, string Text, string Source, string Ticket);

    private sealed record Finding(string Window, string Id, string Text)
    {
        public override string ToString() => $"{Window} | {Id} | {Text}";
    }

    private static readonly string[] Kinds = { "label", "datetime", "ring", "bar", "image", "chart", "hand", "video", "weather" };

    // Window/UserControl type -> scenario whose trees must contain an instance of it.
    private static readonly Dictionary<Type, string> Coverage = new()
    {
        [typeof(MainWindow)] = "main",
        [typeof(RailView)] = "main",
        [typeof(InfoView)] = "main",
        [typeof(SettingsView)] = "main",
        [typeof(SysInfoView)] = "main",
        [typeof(DeviceSubPageView)] = "main",
        [typeof(EditorWindow)] = "editor",
        [typeof(StatusBar)] = "editor",
        [typeof(SamplePanel)] = "editor",
        [typeof(PreviewWindow)] = "preview",
        [typeof(AboutWindow)] = "about",
        [typeof(AboutView)] = "about",
        [typeof(ImportWindow)] = "import",
        [typeof(SettingsImportWindow)] = "settingsimport",
        [typeof(WeatherWindow)] = "weather",
        [typeof(SplashWindow)] = "splash",
        [typeof(MissingFontsWindow)] = "missingfonts",
        [typeof(VideoProgressWindow)] = "videoprogress",
        [typeof(NewThemeDialog)] = "newtheme",
        [typeof(ImgAdjustDialog)] = "imgadjust",
        [typeof(VideoAdjustDialog)] = "videoadjust",
        [typeof(UnsavedPromptDialog)] = "unsaved",
        [typeof(TextPromptDialog)] = "textprompt",
        [typeof(SaveChoiceDialog)] = "savechoice",
        [typeof(BgColorDialog)] = "bgcolor",
        [typeof(FontPickerControl)] = "fontpicker",
        [typeof(ColorPickerControl)] = "colorpicker",
        [typeof(DialogWindow)] = "dialog",
        [typeof(UpdateWindow)] = "update",
    };

    [Fact]
    public void Sweep_AllWindowTypes_NoRawText()
    {
        AssertAllCovered(DiscoverTypes());
        var findings = RunSweep();
        var unknown = findings.Where(f => !KnownUntranslated.Any(k => Matches(k, f))).Select(f => f.ToString()).Distinct().ToList();
        File.WriteAllLines(Path.Combine(Path.GetTempPath(), "t1087-findings.txt"), unknown);
        Assert.True(unknown.Count == 0, $"{unknown.Count} untranslated texts: " + string.Join(" ;; ", unknown));
    }

    [Fact]
    public void Sweep_ReportsRawTextAddedToTestWindow()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() =>
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "⟦Translated⟧ 100 %" });
            panel.Children.Add(new Button { Content = "Raw button", ToolTip = "raw.tip" });
            panel.Children.Add(new ComboBox { ItemsSource = new[] { "rawItem" } });
            return new Window { Title = "⟦Ok⟧", Content = panel };
        });

        var found = ui.Invoke(() => Findings("test", Collect(window, new List<object>()))).Select(f => f.Text).ToList();

        Assert.Contains("Raw button", found);
        Assert.Contains("raw.tip", found);
        Assert.Contains("rawItem", found);
        Assert.DoesNotContain("⟦Translated⟧ 100 %", found);
        Assert.DoesNotContain("⟦Ok⟧", found);
    }

    [Fact]
    public void Sweep_UncoveredWindowType_Fails()
    {
        var ex = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertAllCovered(DiscoverTypes().Append(typeof(UncoveredWindow))));

        Assert.Contains(nameof(UncoveredWindow), ex.Message);
    }

    [Fact]
    public void KnownUntranslated_NoStaleEntries()
    {
        var findings = RunSweep();
        var stale = Stale(KnownUntranslated, findings);
        Assert.True(stale.Count == 0, "Fixed entries still listed: " + string.Join(" ;; ", stale));

        // Self-proof: an entry that no longer reproduces is reported.
        var fixedEntry = new Known("main", "none", "no such text", "file.cs:1", "T0");
        Assert.Equal(new[] { fixedEntry }, Stale(new[] { fixedEntry }, findings));
    }

    private sealed class UncoveredWindow : Window { }

    private static List<Known> Stale(IEnumerable<Known> known, List<Finding> findings) =>
        known.Where(k => !findings.Any(f => Matches(k, f))).ToList();

    private static bool Matches(Known k, Finding f) => k.Window == f.Window && k.Id == f.Id && k.Text == f.Text;

    private static IEnumerable<Type> DiscoverTypes() =>
        typeof(MainWindow).Assembly.GetExportedTypes()
            .Where(t => !t.IsAbstract && (typeof(Window).IsAssignableFrom(t) || typeof(UserControl).IsAssignableFrom(t)));

    private static void AssertAllCovered(IEnumerable<Type> types)
    {
        var missing = types.Where(t => !Coverage.ContainsKey(t)).Select(t => t.Name).ToList();
        Assert.True(missing.Count == 0, "Window types without sweep coverage: " + string.Join(", ", missing));
    }

    // ---- language pack ----

    private static readonly Regex Placeholder = new(@"(\{[a-z][a-zA-Z0-9]*\})");

    // Only literal segments are wrapped, so raw placeholder arguments are still detected.
    private static string Wrap(string value) =>
        string.Concat(Placeholder.Split(value).Select(s => s.Length == 0 || Placeholder.IsMatch(s) ? s : "⟦" + s + "⟧"));

    private static void WrapAll(JsonObject node)
    {
        foreach (var (key, value) in node.ToList())
        {
            if (key == "_meta") continue;
            if (value is JsonObject child) WrapAll(child);
            // The format tip lists literal tokens and is shown without arguments, so it is wrapped as a whole.
            else if (value is JsonValue v && !key.StartsWith("_meta.", StringComparison.Ordinal) && v.TryGetValue<string>(out var s)) node[key] = key == "edt.prop.format.tip" ? "⟦" + s + "⟧" : Wrap(s);
        }
    }

    private static string RepoLangFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var file = Path.Combine(dir.FullName, "lang", "en.json");
            if (File.Exists(file)) return file;
        }

        throw new FileNotFoundException("lang/en.json not found");
    }

    // ---- collection ----

    private static List<(string Id, string Text)> Collect(DependencyObject root, List<object> seen)
    {
        var texts = new List<(string, string)>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        Walk(root, "");
        seen.AddRange(visited);
        return texts;

        void Walk(object? node, string parentId)
        {
            if (node is not DependencyObject d || !visited.Add(d)) return;
            if (d is UIElement u and not Window and not ContextMenu && u.Visibility != Visibility.Visible) return;
            var id = AutomationProperties.GetAutomationId(d) is { Length: > 0 } a ? a : parentId;

            void Add(object? value)
            {
                if (value is string s && s.Length > 0) texts.Add((id, s));
                else if (value is DependencyObject child) Walk(child, id);
            }

            Add(AutomationProperties.GetName(d));
            if (d is Window w) Add(w.Title);
            if (d is TextBlock tb) Add(tb.Text);
            if (d is Run run) Add(run.Text);
            if (d is ContentControl cc) Add(cc.Content);
            if (d is HeaderedContentControl hc) Add(hc.Header);
            if (d is HeaderedItemsControl hi) Add(hi.Header);
            if (d is FrameworkElement fe)
            {
                Add(fe.ToolTip);
                Add(fe.ContextMenu);
            }

            if (d is ItemsControl items)
                foreach (var item in items.Items) Add(item);
            if (d is Popup popup) Add(popup.Child);

            foreach (var child in LogicalTreeHelper.GetChildren(d)) if (child is DependencyObject c) Walk(c, id);
            if (d is Visual)
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i), id);
        }
    }

    private static readonly Regex Marked = new("⟦[^⟦⟧]*⟧");

    private static IEnumerable<Finding> Findings(string window, IEnumerable<(string Id, string Text)> texts)
    {
        foreach (var (id, text) in texts)
        {
            var rest = text;
            for (var next = Marked.Replace(rest, " "); next != rest; next = Marked.Replace(rest, " ")) rest = next;
            if (!rest.Any(char.IsLetter) || AllowList.ContainsKey(rest.Trim())) continue;
            yield return new Finding(window, id, text);
        }
    }

    // ---- scenarios ----

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class NoTick : IUiTick
    {
        public event EventHandler? Tick { add { } remove { } }
    }

    public class NullProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod!.ReturnType;
            return type != typeof(void) && type.IsValueType ? Activator.CreateInstance(type) : null;
        }
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, NullProxy>();

    private sealed class Library : IImportLibrary
    {
        public bool IsDuplicate(string path) => true;
        public ThemeImportOutcome ImportFile(string path, DuplicatePolicy policy) => new(ThemeImportStatus.Duplicate, null);
    }

    // Field names and the failure message as LegacyImport produces them (Core/Settings/LegacyImport.cs:25, :72).
    private sealed class LegacySettings(bool readable) : ISettingsImportSource
    {
        public SettingsImportPreview Preview(string path) => readable
            ? new(true, "", new[] { new SettingsImportRow("update.checkEnabled", null, "⟦value⟧") })
            : new(false, OpenTurzx.Core.Settings.LegacyImport.CouldNotImport, Array.Empty<SettingsImportRow>());

        public void Apply(IReadOnlyList<SettingsImportRow> rows) { }
    }

    private static EditorDocument Document(IReadOnlyList<string> kinds, int selected)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "⟦Theme⟧", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new Clock());
        var list = new List<OpenElement>();
        foreach (var kind in kinds)
        {
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException("No element for kind " + kind);
            list.Add(el);
            doc.Model.Elements = list.ToList();
        }

        foreach (var el in list) el.Title = "⟦" + el.Id + "⟧";
        if (selected == 1) doc.Selection.SelectOnly(list[0].Id);
        if (selected > 1)
        {
            doc.Selection.SelectOnly(list[0].Id);
            foreach (var el in list.Skip(1)) doc.Selection.Toggle(el.Id);
        }

        return doc;
    }

    private static List<Finding> RunSweep()
    {
        var root = Path.Combine(Path.GetTempPath(), "t1087-" + Guid.NewGuid().ToString("N"));
        var previous = DialogHelper.Translate;
        try
        {
            var langDir = Directory.CreateDirectory(Path.Combine(root, "lang")).FullName;
            var pack = (JsonObject)JsonNode.Parse(File.ReadAllText(RepoLangFile()))!;
            WrapAll(pack);
            File.WriteAllText(Path.Combine(langDir, "en.json"), pack.ToJsonString(new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            var loc = new LocalizationService(new LocalizationOptions { ShippedDir = langDir, Setting = "en" });
            Assert.StartsWith("⟦", loc.Get("nav.about.label"));
            // As EditorWindowOpener does: {l:T} in the editor and its dialogs resolves through the same pack.
            DialogHelper.Translate = key => loc.Get(key) is var text && text != "[!" + key + "]" ? text : null!;
            return Sweep(loc, root);
        }
        finally
        {
            DialogHelper.Translate = previous;
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static List<Finding> Sweep(LocalizationService loc, string root)
    {
        var findings = new List<Finding>();
        var reached = new Dictionary<string, HashSet<Type>>();

        void Scan(UiSession ui, string scenario, Window window) => ui.Invoke(() =>
        {
            window.UpdateLayout();
            var seen = new List<object>();
            var texts = Collect(window, seen);
            // Open every combo box so that the generated item containers exist too.
            foreach (var combo in seen.OfType<ComboBox>().Where(c => c.IsVisible).ToList())
            {
                combo.IsDropDownOpen = true;
                window.UpdateLayout();
                texts.AddRange(Collect(combo, seen));
                combo.IsDropDownOpen = false;
            }

            findings.AddRange(Findings(scenario, texts));
            if (!reached.TryGetValue(scenario, out var types)) reached[scenario] = types = new HashSet<Type>();
            types.UnionWith(seen.Select(o => o.GetType()));
            types.UnionWith(LogicalTypes(window));
            return true;
        });

        void Show(string scenario, Func<Window> factory)
        {
            using var ui = new UiSession();
            Scan(ui, scenario, ui.ShowOffscreen(factory));
        }

        void Host(string scenario, Func<UIElement> content) =>
            Show(scenario, () => new Window { Title = "⟦host⟧", Width = 640, Height = 640, Content = content() });

        var device = new DeviceInfo("dev-1", "⟦TURZX 88inch⟧", DeviceConnectionState.Connected, 0);
        ShellModel Shell()
        {
            var dialogs = new FakeDialogService();
            var source = new FakeDeviceSource(device);
            return new ShellModel(new DeviceListViewModel(source, dialogs),
                new ThemeLibraryViewModel(source, new FakeThemeLibrary("⟦Alpha⟧"), dialogs),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs),
                new BannerViewModel(new NullBalloonSink(), () => DateTimeOffset.UnixEpoch), loc);
        }

        using (var ui = new UiSession())
        {
            var window = ui.ShowOffscreen(() =>
            {
                var m = Shell();
                var w = new MainWindow(m.Devices, m.Themes, m.Settings, m.Weather, loc) { Width = 1000, Height = 640 };
                w.AttachInfo(new SeedSource(), new NoTick());
                return w;
            });
            var showPage = typeof(MainWindow).GetMethod("ShowPage", BindingFlags.Instance | BindingFlags.NonPublic)!;
            for (var page = 0; page < 4; page++)
            {
                ui.Invoke(() => showPage.Invoke(window, new object[] { page }));
                Scan(ui, "main", window);
            }

            // The footer bar answer of a manual update check. The import hint would hide the success answer.
            foreach (var (answer, kind) in new[] { ("banner.update.latest", "CheckLatest"), ("banner.update.checkFailed", "CheckFailed") })
            {
                ui.Invoke(() =>
                {
                    var model = (ShellModel)((MainWindow)window).DataContext;
                    if (model.HasAutoImportHint) model.Dismiss("AutoImport");
                    model.ShowCheckAnswer(answer);
                    Assert.Equal(kind, Assert.Single(model.BannerItems).Kind);
                });
                Scan(ui, "main", window);
            }
        }

        EditorWindow Editor(IReadOnlyList<string> kinds, int selected)
        {
            var window = new EditorWindow(Document(kinds, selected), "⟦pp⟧") { Loc = loc };
            window.ApplyText();
            return window;
        }

        foreach (var kind in Kinds) Show("editor", () => Editor(new[] { kind }, 1));
        Show("editor", () => Editor(Kinds, 0));
        Show("editor", () => Editor(Kinds, 2));
        using (var ui = new UiSession())
        {
            var editor = (EditorWindow)ui.ShowOffscreen(() => Editor(Kinds, 2));
            findings.AddRange(ui.Invoke(() => Findings("editor", Collect(editor.BuildCanvasContextMenu(), new List<object>())).ToList()));
        }

        Show("preview", () => new PreviewWindow(Document(Kinds, 0), new TelemetrySampleSource(TelemetrySourceMode.Fake), null, loc.Get("edt.tb.data.preview")));
        Show("about", () => new AboutWindow { DataContext = Shell() });
        // The history itself is the text of docs/changelog, not of the language packs.
        Show("about", () => { var w = new AboutWindow { DataContext = Shell() }; w.ShowHistory(); ((StackPanel)w.FindName("Changelog")).Children.Clear(); return w; });
        Show("import", () =>
        {
            // Pending rows, a rejected file and a finished run (summary and errors).
            var import = new ImportViewModel(new Library());
            import.AddFiles(new[] { "⟦a⟧.turtheme", "⟦b⟧.exe" });
            var run = new ImportWindow(import, loc);
            _ = import.StartAsync();
            return run;
        });
        foreach (var readable in new[] { true, false })
        {
            Show("settingsimport", () =>
            {
                var import = new SettingsImportViewModel(new LegacySettings(readable));
                import.Load("⟦settings⟧.xml");
                return new SettingsImportWindow(import, loc);
            });
        }
        Show("weather", () => new WeatherWindow(Shell().Weather, loc));
        Show("update", () => { var w = new UpdateWindow(); w.ShowOffer("⟦0.2.1⟧", "⟦0.2.0⟧", 201L * 1048576, "⟦Fixed⟧\n- ⟦one⟧"); return w; });
        Show("update", () => { var w = new UpdateWindow(); w.ShowDownloading(84L * 1048576, 201L * 1048576); return w; });
        Show("update", () => { var w = new UpdateWindow(); w.ShowDownloading(1048576L, 201L * 1048576); w.ShowError("⟦The download failed.⟧"); return w; });
        Show("splash", () => new SplashWindow(new StartupProgress(loc.Get), loc.Get));
        Show("missingfonts", () => new MissingFontsWindow("⟦Theme⟧", new[] { "⟦Font⟧" }, Stub<OpenTurzx.Core.Render.IFontCatalog>(), root, _ => Array.Empty<byte>()));
        Show("videoprogress", () => new VideoProgressWindow());
        Show("newtheme", () => new NewThemeDialog());
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        bitmap.Freeze();
        Show("imgadjust", () => new ImgAdjustDialog(bitmap, 480, 1920));
        Show("videoadjust", () => new VideoAdjustDialog(bitmap, 480, 1920));
        Show("unsaved", () => new UnsavedPromptDialog { ThemeName = "⟦Theme⟧" });
        Show("textprompt", () => new TextPromptDialog(loc.Get("edt.tb.edit.rename"), loc.Get("edt.tb.edit.rename"), "⟦Title⟧"));
        Show("savechoice", () => new SaveChoiceDialog());
        Show("bgcolor", () => new BgColorDialog());
        Host("fontpicker", () => new FontPickerControl());
        Host("colorpicker", () => new ColorPickerControl());
        Show("dialog", () => DialogWindow.Create(new ConfirmRequest(DialogWindow.LibraryCopyId, "set.library.copyask.title", "set.library.copyask.msg", DialogButton.Ok), loc));

        // Tray menu and tooltip are WinForms strings owned by the view model.
        var tray = new TrayMenuViewModel(loc.Get, "1.0", Stub<ITrayCommands>(), Stub<IBalloonSink>());
        findings.AddRange(Findings("tray", tray.Items.Select(i => (i.Id, i.Text)).Append(("Tray.Tooltip", AppBootstrap.BuildTrayTooltip(tray.Tooltip, "1.0")))));

        var unreached = Coverage.Where(p => !reached.TryGetValue(p.Value, out var t) || !t.Contains(p.Key)).Select(p => p.Key.Name).ToList();
        Assert.True(unreached.Count == 0, "Types never opened: " + string.Join(", ", unreached));
        return findings;
    }

    private static IEnumerable<Type> LogicalTypes(DependencyObject node)
    {
        yield return node.GetType();
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var type in LogicalTypes(child)) yield return type;
    }
}
