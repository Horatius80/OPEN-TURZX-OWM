// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// "Open theme" on a theme folder's theme.json, and where its dialog starts. Temp folders only.
[Collection("Views")]
public sealed class EditorOpenThemeJsonTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("openjson-").FullName;
    private readonly string _root;

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero); }

    public EditorOpenThemeJsonTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_dir, "themes")).FullName;
        ClearHooks(); // app-global: an earlier composed host may have left them set
    }

    public void Dispose()
    {
        ClearHooks();
        Directory.Delete(_dir, true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("480x1920")]
    public void LibraryThemeJson_OpensThatTheme_AndSaveUpdatesIt(string sizeFolder)
    {
        var json = Seed(Path.Combine(_root, sizeFolder, "abc"), "Old");
        OnHost((opener, _) =>
        {
            opener.OpenNew();
            PickAndOpen(opener.Windows[0], json.ToUpperInvariant());

            var window = Assert.Single(opener.Windows);
            Assert.Equal("ABC", window.ThemeKey, ignoreCase: true);
            Assert.Equal("Old", window.Document!.Model.Name);

            window.ShowNoticeOverride = _ => { };
            window.SaveChoiceOverride = () => 2;
            window.Document.Model.Background = "#FF112233";
            Command(window, "File.Save");

            Assert.Equal("#FF112233", OpenThemeLoader.LoadFolder(Path.GetDirectoryName(json)!).Background);
            Assert.Equal(json, Assert.Single(Directory.GetFiles(_root, "theme.json", SearchOption.AllDirectories)), ignoreCase: true);
        });
    }

    [Fact]
    public void LibraryThemeJson_AlreadyOpen_KeepsThatWindow()
    {
        var json = Seed(Path.Combine(_root, "abc"), "Old");
        OnHost((opener, _) =>
        {
            opener.OpenTheme("abc");
            var window = opener.Windows[0];
            var before = window.Document;

            PickAndOpen(window, json);

            Assert.Same(window, Assert.Single(opener.Windows));
            Assert.Same(before, window.Document);
        });
    }

    [Theory]
    [InlineData("Old", "Old")]
    [InlineData("", "abc")] // a blank name falls back to the folder name
    public void ThemeJsonElsewhere_OpensAsNewTheme_AndLeavesTheSourceAlone(string name, string expectedName)
    {
        Seed(Path.Combine(_root, "abc"), "Library"); // same folder name inside the library
        var json = Seed(Path.Combine(_dir, "elsewhere", "abc"), name);
        var source = Snapshot(Path.GetDirectoryName(json)!);
        OnHost((opener, _) =>
        {
            opener.OpenNew();
            PickAndOpen(opener.Windows[0], json);

            var window = Assert.Single(opener.Windows);
            Assert.Null(window.ThemeKey);
            Assert.Equal(expectedName, window.Document!.Model.Name);
            Assert.Equal("bg", Assert.Single(window.Document.Elements).Id);
            Assert.Equal(Png(), window.Document.Model.Assets["bg.png"]);
            Assert.Contains("abc", Message(window));
            Assert.Equal(source, Snapshot(Path.GetDirectoryName(json)!));
        });
    }

    [Theory]
    [InlineData(true, "not json")]
    [InlineData(true, "{\"foo\":1}")]
    [InlineData(false, "not json")]
    [InlineData(false, "{\"foo\":1}")]
    public void BrokenThemeJson_ReportsAndKeepsTheDocument(bool inLibrary, string content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(inLibrary ? _root : _dir, "bad")).FullName;
        var json = Path.Combine(folder, "theme.json");
        File.WriteAllText(json, content);
        OnHost((opener, _) =>
        {
            opener.OpenNew();
            var window = opener.Windows[0];
            var before = window.Document;

            PickAndOpen(window, json);

            Assert.Same(window, Assert.Single(opener.Windows));
            Assert.Same(before, window.Document);
            Assert.Contains("theme.json", Message(window));
        });
    }

    [Fact]
    public void ThemeJsonElsewhere_InAnOversizedFolder_IsRefused()
    {
        var json = Seed(Path.Combine(_dir, "downloads"), "Old");
        // Exactly the zip entry limit, so only the folder total is over it.
        using (var big = File.Create(Path.Combine(_dir, "downloads", "big.bin"))) big.SetLength(OpenThemeZipGuard.MaxEntryBytes);
        OnHost((opener, _) =>
        {
            opener.OpenNew();
            var window = opener.Windows[0];
            var before = window.Document;

            PickAndOpen(window, json);

            Assert.Same(window, Assert.Single(opener.Windows));
            Assert.Same(before, window.Document);
            Assert.Contains("theme.json", Message(window));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsavedChanges_Cancel_ChangesNothing(bool inLibrary)
    {
        var json = Seed(Path.Combine(inLibrary ? _root : _dir, "abc"), "Old");
        OnHost((opener, _) =>
        {
            opener.OpenNew();
            var window = opener.Windows[0];
            var before = window.Document;
            var asked = 0;
            window.UnsavedChoiceOverride = () => { asked++; return 0; };
            before!.History.MarkUnsaved();

            PickAndOpen(window, json);

            Assert.Equal(1, asked);
            Assert.Same(window, Assert.Single(opener.Windows));
            Assert.Same(before, window.Document);
            window.UnsavedChoiceOverride = () => 2;
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Dialog_StartsInTheLibraryFromSettings(bool missingRoot, bool sizeFolder)
    {
        OnHost((opener, store) =>
        {
            opener.OpenNew();
            var canvas = opener.Windows[0].Document!.Model.Canvas;
            var expected = _root;
            if (sizeFolder) expected = Directory.CreateDirectory(Path.Combine(_root, ThemeLibrary.ResolutionFolderName(canvas.Width, canvas.Height))).FullName;
            if (missingRoot)
            {
                store.Write("themes.libraryDir", Path.Combine(_dir, "gone"));
                expected = Path.GetTempPath();
            }

            var dialog = opener.Windows[0].CreateImportDialog();

            Assert.Equal(expected, dialog.InitialDirectory);
            const string types = "theme.json;*.openturzx;*.otheme;*.zip;*.turtheme";
            Assert.Equal(types + "|" + types + "|All files (*.*)|*.*", dialog.Filter);
        });
    }

    // Composes the real host (it wires the library save hooks) and runs an off-screen opener on the same settings.
    private void OnHost(Action<EditorWindowOpener, IAppSettingsStore> test)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            var host = new MainWindowHost(_dir, "en", true);
            host.Show();
            var main = (MainWindow)typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
            main.ThemesRoot = _root;
            var store = ((ShellModel)main.DataContext).Settings!.Store;
            store.Write("themes.libraryDir", _root);
            Assert.NotNull(EditorWindow.LibrarySave);
            var opener = new EditorWindowOpener(() => null,
                key => new EditorDocument(OpenThemeLoader.LoadFolder(ThemeLibrary.ResolveFolder(_root, key)), new FixedClock()),
                () => new EditorDocument(new OpenThemeDocument { Name = "New", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock()),
                new FakeDialogService())
            { SettingsStore = store, CarriedStateFilter = _ => WindowState.Normal, BeforeShow = UiSession.PlaceOffscreen };
            try { test(opener, store); }
            finally { opener.CloseAll(); }
            return true;
        });
    }

    private static void PickAndOpen(EditorWindow window, string path)
    {
        window.OpenPathOverride = () => path;
        Command(window, "File.Open");
    }

    private static void Command(EditorWindow window, string id) => ((EditorViewModel)window.DataContext).MenuCommands[id]!.Execute(null);

    private static string Message(EditorWindow window) => ((TextBlock)Find(window, "Edt.Status.Message")!).Text;

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    // A real 1x1 PNG: the loader checks the image header of every asset.
    private static byte[] Png() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    // Writes <folder>\theme.json + assets and returns the theme.json path.
    private static string Seed(string folder, string name)
    {
        var theme = new OpenThemeDocument
        {
            Name = name,
            Canvas = new OpenCanvas { Width = 480, Height = 1920 },
            Background = "#FF000000",
            Elements = new List<OpenElement> { new OpenImageElement { Kind = "image", Id = "bg", Title = "bg", Source = "bg.png" } },
            Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png() },
        };
        Directory.CreateDirectory(folder);
        using var zip = new MemoryStream();
        OpenThemeWriter.Save(theme, zip);
        zip.Position = 0;
        ZipFile.ExtractToDirectory(zip, folder);
        return Path.Combine(folder, "theme.json");
    }

    private static string[] Snapshot(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(f => f + "|" + File.GetLastWriteTimeUtc(f).Ticks + "|" + Convert.ToBase64String(File.ReadAllBytes(f)))
        .ToArray();

    private static void ClearHooks()
    {
        EditorWindow.LibrarySave = null;
        EditorWindow.LibraryReload = null;
        EditorWindow.LibraryAdd = null;
        EditorWindow.LibraryFreeName = null;
        EditorWindow.PreviewRefresh = null;
        EditorWindow.LibraryKeepRestoreCopy = null;
        EditorWindow.LibraryHasRestoreCopy = null;
        EditorWindow.LibraryRestore = null;
    }
}
