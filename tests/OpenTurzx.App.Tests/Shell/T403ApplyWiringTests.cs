// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// T403: the composed host wires File.Apply to "write the library theme folder, then reload the devices running it".
// Temp folders only (never the user theme library); hidden desktop, noActivate host.
[Collection("Views")]
public sealed class T403ApplyWiringTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("t403-").FullName;
    private readonly string _root;
    private readonly List<(string Device, string? Theme)> _applied = new();
    private readonly List<string> _namesAtApply = new();
    private readonly List<string> _stopped = new();

    public T403ApplyWiringTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_dir, "themes")).FullName;
        // The hooks are app-global: a host composed by an earlier test may have left them set.
        EditorWindow.LibrarySave = null;
        EditorWindow.LibraryReload = null;
        EditorWindow.LibraryAdd = null;
        EditorWindow.LibraryFreeName = null;
        EditorWindow.PreviewRefresh = null;
        ClearRestoreHooks();
    }

    public void Dispose()
    {
        EditorWindow.LibrarySave = null;
        EditorWindow.LibraryReload = null;
        EditorWindow.LibraryAdd = null;
        EditorWindow.LibraryFreeName = null;
        EditorWindow.PreviewRefresh = null;
        ClearRestoreHooks();
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void Host_Show_WiresLibrarySaveAndReload()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Assert.Null(EditorWindow.LibrarySave);
            Compose(new[] { ("dev1", "abc") });
            Assert.NotNull(EditorWindow.LibrarySave);
            Assert.NotNull(EditorWindow.LibraryReload);
            return true;
        });
    }

    // T931: the editor works on its own copy while the theme runs; closing without save touches nothing.
    [Fact]
    public void Running_OpenAndCloseEditorWithoutSave_SendsNothing_AndKeepsRunning()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var shell = Compose(new[] { ("dev1", "abc") });
            shell.Devices.Select(0);
            shell.Devices.Detail!.ThemeRunning = true;
            _applied.Clear();
            _stopped.Clear();
            var window = OpenLibraryEditor("abc");

            window.Close();

            Assert.Empty(_applied);
            Assert.Empty(_stopped);
            Assert.True(shell.Devices.Detail!.ThemeRunning);
            return true;
        });
    }

    [Fact]
    public void Running_SaveAndApply_AppliesOnce_AndKeepsRunning()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var shell = Compose(new[] { ("dev1", "abc") });
            shell.Devices.Select(0);
            shell.Devices.Detail!.ThemeRunning = true;
            _applied.Clear();
            _stopped.Clear();
            var window = OpenLibraryEditor("abc");

            Save(window);

            Assert.Equal(("dev1", (string?)"abc"), Assert.Single(_applied));
            Assert.Empty(_stopped);
            Assert.True(shell.Devices.Detail!.ThemeRunning);
            window.Close();
            return true;
        });
    }

    private static EditorWindow OpenLibraryEditor(string themeKey) => new(new EditorDocument(Theme("Ok", true), new Clock()), themeKey)
    {
        SaveChoiceOverride = () => 2,
        Loc = OpenTurzx.App.Tests.Editor.EditorSaveApplyTests.EnLoc(),
        ShowNoticeOverride = _ => { },
    };

    // T719: the composed host wires LibraryAdd (new saved theme -> library import, new id).
    [Fact]
    public void Host_Show_WiresLibraryAdd_ImportsNewThemeIntoRootOnce()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            Assert.NotNull(EditorWindow.LibraryAdd);
            var file = Path.Combine(_dir, "new.otheme");
            using (var fs = File.Create(file)) OpenThemeWriter.Save(Theme("Ok", true), fs);

            var (id, error) = EditorWindow.LibraryAdd!(file);

            Assert.Null(error);
            Assert.NotNull(id);
            var entries = ThemeEntryReader.Read(_root);
            Assert.Single(entries);
            Assert.Equal(id, entries[0].ThemeId);
            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(Path.GetDirectoryName(entries[0].FilePath)!).Name);
            return true;
        });
    }

    [Fact]
    public void Apply_WritesThemeFolder_ThenReloadsOnlyTheDeviceRunningIt()
    {
        SeedTheme("abc");
        Run("abc", "File.Apply", new[] { ("dev1", "abc"), ("dev2", "xyz") });

        Assert.Equal(("dev1", (string?)"abc"), Assert.Single(_applied));
        Assert.Equal("Ok", Assert.Single(_namesAtApply));
        var saved = OpenThemeLoader.LoadFolder(Path.Combine(_root, "abc"));
        Assert.Equal("Ok", saved.Name);
        Assert.Equal(Png(), saved.Assets["bg.png"]);
        Assert.False(File.Exists(Path.Combine(_dir, "abc")));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Apply_TwoDevicesRunTheTheme_ReloadsBoth()
    {
        SeedTheme("abc");
        Run("abc", "File.Apply", new[] { ("dev1", "abc"), ("dev2", "xyz"), ("dev3", "ABC") });

        Assert.Equal(new[] { ("dev1", (string?)"abc"), ("dev3", "abc") }, _applied);
    }

    [Fact]
    public void Apply_MissingThemeFolder_ShowsError_NoReload()
    {
        var report = Run("abc", "File.Apply", new[] { ("dev1", "abc") });

        Assert.Empty(_applied);
        Assert.Contains("theme.json", report);
        Assert.False(Directory.Exists(Path.Combine(_root, "abc")));
        Assert.False(File.Exists(Path.Combine(_dir, "abc")));
    }

    [Fact]
    public void Apply_ReadOnlyThemeJson_KeepsOldFile_NoReload()
    {
        var json = SeedTheme("abc");
        var before = File.ReadAllBytes(json);
        File.SetAttributes(json, FileAttributes.ReadOnly);

        Run("abc", "File.Apply", new[] { ("dev1", "abc") });

        Assert.Empty(_applied);
        Assert.Equal(before, File.ReadAllBytes(json));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("a:b", true)]
    [InlineData("Ok", false)]
    public void Apply_InvalidTheme_KeepsOldFile_NoReload(string name, bool withElement)
    {
        var json = SeedTheme("abc");
        var before = File.ReadAllBytes(json);

        Run("abc", "File.Apply", new[] { ("dev1", "abc") }, name, withElement);

        Assert.Empty(_applied);
        Assert.Equal(before, File.ReadAllBytes(json));
    }

    [Fact]
    public void SaveChoiceApply_SavesAndReloadsOnce()
    {
        SeedTheme("abc");
        Run("abc", "File.Save", new[] { ("dev1", "abc") });

        Assert.Equal(("dev1", (string?)"abc"), Assert.Single(_applied));
        Assert.Equal("Ok", Assert.Single(_namesAtApply));
    }

    // T711: the gallery is rebuilt after a successful save, so its thumbnails are loaded again.
    [Fact]
    public void LibrarySave_Success_RebuildsGallery()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var main = Compose(new[] { ("dev1", "abc") });
            var stale = new ThemeItem(0, "stale");
            main.ThemeItems.Add(stale);

            Assert.Null(EditorWindow.LibrarySave!("abc", Theme("Ok", true)));

            Assert.DoesNotContain(stale, main.ThemeItems);
            return true;
        });
    }

    [Fact]
    public void LibrarySave_Failure_KeepsGallery()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var main = Compose(new[] { ("dev1", "abc") });
            var item = new ThemeItem(0, "stale");
            main.ThemeItems.Add(item);

            Assert.Contains("theme.json", EditorWindow.LibrarySave!("abc", Theme("Ok", true)));

            Assert.Same(item, Assert.Single(main.ThemeItems));
            return true;
        });
    }

    // T711: a thumbnail loaded after the save shows the saved content, not a cached render of the old one.
    [Fact]
    public void LibrarySave_VisualChange_ReloadedThumbnailDiffers()
    {
        SeedTheme("abc");
        var previousFolderOf = ThemeThumbnails.FolderOf;
        ThemeThumbnails.FolderOf = key => Path.Combine(_root, key);
        try
        {
            using var ui = UiSession.OnApplicationThread();
            ui.Invoke<bool>(() => { Compose(new[] { ("dev1", "abc") }); return true; });
            var before = ThumbnailPixels(ui, "abc");
            var changed = Theme("Ok", true);
            changed.Background = "#FFFF0000";

            Assert.Null(ui.Invoke(() => EditorWindow.LibrarySave!("abc", changed)));

            Assert.NotEqual(before, ThumbnailPixels(ui, "abc"));
        }
        finally { ThemeThumbnails.FolderOf = previousFolderOf; }
    }

    private static byte[] ThumbnailPixels(UiSession ui, string key)
    {
        var item = ui.Invoke(() =>
        {
            var created = new ThemeItem(0, key);
            ThemeThumbnails.Load(created, key);
            return created;
        });
        Assert.True(SpinWait.SpinUntil(() => ui.Invoke(() => item.Thumbnail != ThemeThumbnails.PlaceholderImage), TimeSpan.FromSeconds(20)), "thumbnail not rendered");
        return ui.Invoke(() =>
        {
            var bitmap = (BitmapSource)item.Thumbnail;
            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
            return pixels;
        });
    }

    // T708: a kept content.sha256 makes the library skip a re-import of the original theme as a duplicate.
    [Fact]
    public void Apply_DeletesStaleHash_SoReimportNotSkipped()
    {
        SeedTheme("abc");
        var folder = Path.Combine(_root, "abc");
        File.WriteAllText(Path.Combine(folder, "content.sha256"), "old-hash");
        Directory.CreateDirectory(Path.Combine(folder, "source"));
        File.WriteAllText(Path.Combine(folder, "source", "old.turtheme"), "old");

        Run("abc", "File.Apply", new[] { ("dev1", "abc") });

        Assert.Single(_applied);
        Assert.False(File.Exists(Path.Combine(folder, "content.sha256")));
        Assert.False(Directory.Exists(Path.Combine(folder, "source")));
    }

    // T709: only what the previous theme.json referenced and the saved one no longer does is removed.
    [Fact]
    public void Apply_DeletesRemovedAsset_KeepsReferencedPreviewAndUserFiles()
    {
        var folder = Path.GetDirectoryName(SeedThemeWithRemovableAsset("abc"))!;
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "mine");
        File.WriteAllBytes(Path.Combine(folder, "extra.png"), Png());

        Run("abc", "File.Apply", new[] { ("dev1", "abc") });

        Assert.Single(_applied);
        Assert.False(File.Exists(Path.Combine(folder, "old.png")));
        Assert.True(File.Exists(Path.Combine(folder, "bg.png")));
        Assert.True(File.Exists(Path.Combine(folder, "preview.png")));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "extra.png")));
    }

    [Fact]
    public void Apply_FailedSave_DeletesNoAsset()
    {
        var json = SeedThemeWithRemovableAsset("abc");
        File.SetAttributes(json, FileAttributes.ReadOnly);

        Run("abc", "File.Apply", new[] { ("dev1", "abc") });

        Assert.Empty(_applied);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(json)!, "old.png")));
    }

    // Old theme: images bg.png and old.png plus preview.png; the edited theme (Theme()) keeps only bg.png.
    private string SeedThemeWithRemovableAsset(string id)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, id)).FullName;
        var old = Theme("Old", true);
        old.Preview = "preview.png";
        old.Elements = new List<OpenElement>
        {
            old.Elements[0],
            new OpenImageElement { Kind = "image", Id = "old", Title = "old", Source = "old.png" },
        };
        old.Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png(), ["old.png"] = Png(), ["preview.png"] = Png() };
        using var zip = new MemoryStream();
        OpenThemeWriter.Save(old, zip);
        zip.Position = 0;
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, folder);
        return Path.Combine(folder, "theme.json");
    }

    [Fact]
    public void Apply_FullPathTheme_SavesFile_NoLibraryReload()
    {
        var path = Path.Combine(_dir, "t.turtheme");
        Run(path, "File.Apply", new[] { ("dev1", "abc") });

        Assert.True(File.Exists(path));
        Assert.Empty(_applied);
    }

    // T720 edge case 6: importing the same .otheme twice yields two ids, the second ending in -2,
    // and a loose .otheme file in the root is not listed as a theme.
    [Fact]
    public void LibraryAdd_SameFileTwice_TwoIdsSecondEndsDash2_LooseFileNotListed()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            var file = Path.Combine(_dir, "dup.otheme");
            using (var fs = File.Create(file)) OpenThemeWriter.Save(Theme("Ok", true), fs);

            var (id1, err1) = EditorWindow.LibraryAdd!(file);
            var (id2, err2) = EditorWindow.LibraryAdd!(file);

            Assert.Null(err1);
            Assert.Null(err2);
            Assert.NotNull(id1);
            Assert.NotNull(id2);
            Assert.NotEqual(id1, id2);
            Assert.EndsWith("-2", id2);
            Assert.Equal(2, ThemeEntryReader.Read(_root).Count);
            return true;
        });
    }

    // T720 edge case 7: a referenced asset missing from the model gives an error tuple, no library entry.
    [Fact]
    public void LibraryAdd_MissingAsset_ReturnsErrorTuple_NoEntry()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            var theme = Theme("Ok", true);
            theme.Assets = new Dictionary<string, byte[]>();
            var file = Path.Combine(_dir, "noasset.otheme");
            using (var fs = File.Create(file)) OpenThemeWriter.Save(theme, fs);

            var (id, error) = EditorWindow.LibraryAdd!(file);

            Assert.Null(id);
            Assert.NotNull(error);
            Assert.Empty(ThemeEntryReader.Read(_root));
            return true;
        });
    }

    // T721: a new theme whose name is already in the library keeps both, with a _NNN suffix.
    [Fact]
    public void LibraryAdd_SameName_KeepsBothWithNumberedSuffix()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            var file = Path.Combine(_dir, "ok.otheme");
            using (var fs = File.Create(file)) OpenThemeWriter.Save(Theme("Ok", true), fs);
            var source = File.ReadAllBytes(file);

            var first = EditorWindow.LibraryAdd!(file);
            var second = EditorWindow.LibraryAdd!(file);
            var third = EditorWindow.LibraryAdd!(file);

            Assert.Equal(new string?[] { null, null, null }, new[] { first.Error, second.Error, third.Error });
            Assert.Equal(3, new[] { first.Id, second.Id, third.Id }.Distinct().Count());
            Assert.Equal(new[] { "Ok", "Ok_001", "Ok_002" }, new[] { first.Id, second.Id, third.Id }.Select(id => NameOf(id!)));
            Assert.Equal(source, File.ReadAllBytes(file));
            return true;
        });
    }

    [Theory]
    [InlineData("Ok", "ok", "ok_001")]
    [InlineData("Ok|Ok_001", "Ok_001", "Ok_002")]
    [InlineData("cpu_100", "cpu_100", "cpu_100_001")]
    [InlineData("Ok", "New", "New")]
    public void LibraryAdd_Name_IsUniqueInLibrary(string existing, string added, string expected)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            foreach (var name in existing.Split('|')) Assert.Null(Add(name).Error);

            var (id, error) = Add(added);

            Assert.Null(error);
            Assert.Equal(expected, NameOf(id!));
            return true;
        });
    }

    [Fact]
    public void LibrarySave_SuffixedEntry_KeepsSuffixUntilRenamed()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            Assert.Null(Add("Ok").Error);
            var id = Add("Ok").Id!;
            var model = Theme("Ok", true);

            Assert.Null(EditorWindow.LibrarySave!(id, model));

            Assert.Equal("Ok_001", NameOf(id));
            Assert.Equal("Ok", model.Name);

            model.Name = "New";
            Assert.Null(EditorWindow.LibrarySave!(id, model));

            Assert.Equal("New", NameOf(id));
            return true;
        });
    }

    // Themes live in their resolution folder; those an earlier version left in the root stay and keep working there.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LibraryThemeInEitherLayout_SavesAndRestoresInPlace(bool inRoot)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            var id = Add("Ok").Id!;
            var folder = Path.Combine(_root, OpenTurzx.Core.Library.ThemeLibrary.ResolutionFolderName(480, 1920), id);
            Assert.True(File.Exists(Path.Combine(folder, "theme.json")), folder);
            if (inRoot)
            {
                Directory.Move(folder, Path.Combine(_root, id));
                folder = Path.Combine(_root, id);
            }
            EditorWindow.LibraryKeepRestoreCopy!(id);

            Assert.Null(EditorWindow.LibrarySave!(id, Theme("Changed", true)));
            Assert.Equal("Changed", OpenThemeLoader.LoadFolder(folder).Name);
            Assert.True(EditorWindow.LibraryHasRestoreCopy!(id));
            var restored = EditorWindow.LibraryRestore!(id);

            Assert.Null(restored.Error);
            Assert.Equal("Ok", restored.Model!.Name);
            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(folder).Name);
            Assert.Equal(new[] { Path.Combine(folder, "theme.json") }, Directory.GetFiles(_root, "theme.json", SearchOption.AllDirectories));
            return true;
        });
    }

    // T723: a new theme suggests a file name that is free in the library.
    [Theory]
    [InlineData("", "Ok")]
    [InlineData("Ok", "Ok_001")]
    [InlineData("Ok|Ok_001", "Ok_002")]
    public void SuggestedSaveName_NewTheme_IsFreeInLibrary(string existing, string expected)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            foreach (var name in existing.Split('|', StringSplitOptions.RemoveEmptyEntries)) Assert.Null(Add(name).Error);
            var window = new EditorWindow(new EditorDocument(Theme("Ok", true), new Clock()), null);

            Assert.Equal(expected, window.SuggestedSaveName());
            Assert.Equal("Ok", ((EditorViewModel)window.DataContext).Document.Model.Name);
            return true;
        });
    }

    [Fact]
    public void SaveUnderSuggestedName_LibraryEntryNamedLikeTheFile()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            Assert.Null(Add("Ok").Error);
            string path = "";
            var window = new EditorWindow(new EditorDocument(Theme("Ok", true), new Clock()), null) { SaveChoiceOverride = () => 2, Loc = OpenTurzx.App.Tests.Editor.EditorSaveApplyTests.EnLoc(), ShowNoticeOverride = _ => { } };
            window.SavePathOverride = () => path = Path.Combine(_dir, window.SuggestedSaveName() + ".otheme");

            ((EditorViewModel)window.DataContext).MenuCommands["File.Save"]!.Execute(null);

            Assert.Equal("Ok_001.otheme", Path.GetFileName(path));
            Assert.True(File.Exists(path));
            var names = ThemeEntryReader.Read(_root).Select(e => e.Name).Order(StringComparer.Ordinal);
            Assert.Equal(new[] { "Ok", Path.GetFileNameWithoutExtension(path) }, names);
            return true;
        });
    }

    private (string? Id, string? Error) Add(string name)
    {
        var file = Path.Combine(_dir, "add.otheme");
        using (var fs = File.Create(file)) OpenThemeWriter.Save(Theme(name, true), fs);
        return EditorWindow.LibraryAdd!(file);
    }

    private string NameOf(string id) => OpenThemeLoader.LoadFolder(OpenTurzx.Core.Library.ThemeLibrary.ResolveFolder(_root, id)).Name;

    // T722: saving from the editor renders a new preview from the saved content.
    [Fact]
    public void Apply_WithPreview_SavesAndExportsRenderedPreview()
    {
        SeedTheme("abc");
        Run("abc", "File.Apply", new[] { ("dev1", "abc") }, doc: PreviewTheme());

        var saved = File.ReadAllBytes(Path.Combine(_root, "abc", "preview.png"));
        AssertRendered(saved);
        var export = Path.Combine(_dir, "out.otheme");
        new ThemeLibrary(_root).ExportOpenFormat("abc", export);
        using var fs = File.OpenRead(export);
        var exported = OpenThemeLoader.Load(fs);
        Assert.Equal(saved, exported.Assets[exported.Preview!]);
    }

    [Fact]
    public void SaveAs_NewThemeWithPreview_FileAndLibraryEntryCarryRendered()
    {
        var path = Path.Combine(_dir, "new.otheme");
        Run("", "File.Save", new[] { ("dev1", "abc") }, doc: PreviewTheme(), savePath: path);

        using var fs = File.OpenRead(path);
        var file = OpenThemeLoader.Load(fs);
        AssertRendered(file.Assets[file.Preview!]);
        var entry = Assert.Single(ThemeEntryReader.Read(_root));
        var added = OpenThemeLoader.LoadFolder(Path.GetDirectoryName(entry.FilePath)!);
        AssertRendered(added.Assets[added.Preview!]);
    }

    [Fact]
    public void PreviewRefresh_JpgPreview_EncodesJpeg()
    {
        var doc = PreviewTheme();
        doc.Preview = "preview.JPG";
        doc.Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png(), ["preview.JPG"] = Png() };
        Refresh(doc);

        Assert.Equal("preview.JPG", doc.Preview);
        Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, doc.Assets["preview.JPG"].Take(3).ToArray());
    }

    [Fact]
    public void PreviewRefresh_NoPreview_AddsNothing()
    {
        var doc = Theme("Ok", true);
        Refresh(doc);

        Assert.Null(doc.Preview);
        Assert.Equal(new[] { "bg.png" }, doc.Assets.Keys);
    }

    [Fact]
    public void PreviewRefresh_RenderFails_KeepsOldPreview()
    {
        var doc = PreviewTheme();
        // A hand element decodes its asset unchecked, so the unreadable bytes make the whole render fail.
        doc.Elements = new List<OpenElement> { new OpenHandElement { Kind = "hand", Id = "h", Title = "h", Visible = true, Source = "bg.png" } };
        doc.Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png()[..8], ["preview.png"] = Png() };
        using var rasterizer = new WpfTextRasterizer();
        var renderer = new ThemeThumbnailRenderer(new OpenThemeRenderer(new WicImageDecoder(), rasterizer),
            new TelemetrySampleSource(TelemetrySourceMode.Fake), DateTime.Now);
        Assert.Equal(ThemeThumbnailRenderer.Placeholder(480, 1920).Pixels, renderer.Get(doc, 480, 1920).Pixels);

        Refresh(doc);

        Assert.Equal(Png(), doc.Assets["preview.png"]);
    }

    [Fact]
    public void PreviewRefresh_PreviewSharedWithElement_WritesSeparatePreview()
    {
        var doc = PreviewTheme();
        doc.Preview = "bg.png";
        doc.Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png() };
        Refresh(doc);

        Assert.Equal(Png(), doc.Assets["bg.png"]);
        Assert.Equal("preview.png", doc.Preview);
        AssertRendered(doc.Assets["preview.png"]);
    }

    // Composes the host (which wires the hook) and runs it on the document.
    private void Refresh(OpenThemeDocument doc)
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Compose(new[] { ("dev1", "abc") });
            EditorWindow.PreviewRefresh!(doc);
            return true;
        });
    }

    private static OpenThemeDocument PreviewTheme()
    {
        var theme = Theme("Ok", true);
        theme.Background = "#FF3366CC";
        theme.Preview = "preview.png";
        theme.Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png(), ["preview.png"] = Png() };
        return theme;
    }

    private static void AssertRendered(byte[] preview)
    {
        Assert.NotEqual(Png(), preview);
        var image = new WicImageDecoder().Decode("preview.png", preview);
        Assert.Equal((480, 1920), (image.Width, image.Height));
        Assert.Equal(0xFF3366CCu, image.Pixels[100 * 480 + 100]);
    }

    // T801: restore copy. Behavioural only: drives the real File.Save / RestoreButton wiring; no new hook is called directly.
    [Fact]
    public void LibrarySave_RestoreCopy_SaveWritesCopyAndEnablesRestore()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("abc");
            Assert.False(RestoreEnabled(window));
            Save(window);
            Assert.True(File.Exists(CopyPath("abc")));
            Assert.Equal("Ok", LoadCopy("abc").Name);
            Assert.True(RestoreEnabled(window));
            // The copy lives outside the theme list: only the real theme is listed.
            Assert.Equal("abc", Assert.Single(ThemeEntryReader.Read(_root)).ThemeId);
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_RestoreRollsBackFolderAndRequestsDocument()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("abc");
            Save(window);
            var folder = Path.Combine(_root, "abc");
            var changed = Theme("Changed", true);
            changed.Elements = new List<OpenElement>
            {
                changed.Elements[0],
                new OpenImageElement { Kind = "image", Id = "added", Title = "added", Source = "added.png" },
            };
            byte[] otherPng = [.. Png(), 0];
            changed.Assets = new Dictionary<string, byte[]> { ["bg.png"] = otherPng, ["added.png"] = Png() };
            WriteFolderTheme("abc", changed);
            File.WriteAllText(Path.Combine(folder, "notes.txt"), "mine");
            var requested = new List<(OpenThemeDocument Model, string? Path)>();
            window.DocumentRequested = (doc, path) => requested.Add((doc.Model, path));

            ClickRestore(window);

            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(folder).Name);
            Assert.False(File.Exists(Path.Combine(folder, "added.png")));
            Assert.Equal(Png(), File.ReadAllBytes(Path.Combine(folder, "bg.png")));
            Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, "notes.txt")));
            var (model, path) = Assert.Single(requested);
            Assert.Equal("abc", path);
            Assert.Equal("Ok", model.Name);
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_CopyFailureKeepsSaveAndWarns()
    {
        SeedTheme("abc");
        File.WriteAllText(Path.Combine(_root, ".restore"), "not a folder");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("abc");
            Save(window);
            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(Path.Combine(_root, "abc")).Name);
            Assert.False(RestoreEnabled(window));
            Assert.StartsWith("Saved, but the restore copy failed:", RestoreWarning(window));
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_CorruptCopyKeepsFolderAndWindow()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("abc");
            Save(window);
            WriteFolderTheme("abc", Theme("Changed", true));
            File.WriteAllBytes(CopyPath("abc"), new byte[] { 1, 2, 3 });
            var requested = new List<OpenThemeDocument>();
            window.DocumentRequested = (doc, _) => requested.Add(doc.Model);

            ClickRestore(window);

            Assert.Equal("Changed", OpenThemeLoader.LoadFolder(Path.Combine(_root, "abc")).Name);
            Assert.Empty(requested);
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_StaleCopyOlderThanThemeFolderDisablesRestore()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Save(OpenLibrary("abc"));
            Assert.True(File.Exists(CopyPath("abc")));
            File.SetLastWriteTimeUtc(CopyPath("abc"), DateTime.UtcNow.AddDays(-1));
            Directory.SetCreationTimeUtc(Path.Combine(_root, "abc"), DateTime.UtcNow.AddHours(1));

            Assert.False(RestoreEnabled(OpenLibrary("abc")));
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_SecondSaveOverwritesCopy()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Save(OpenLibrary("abc", "Ok"));
            Save(OpenLibrary("abc", "Second"));
            Assert.Equal("Second", LoadCopy("abc").Name);
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_FailedSaveKeepsOldCopy()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Save(OpenLibrary("abc", "Ok"));
            File.SetAttributes(ThemeJson("abc"), FileAttributes.ReadOnly);
            Save(OpenLibrary("abc", "Second"));
            Assert.Equal("Ok", LoadCopy("abc").Name);
            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(Path.Combine(_root, "abc")).Name);
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_NoCopyDisablesRestore()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Assert.False(File.Exists(CopyPath("abc")));
            Assert.False(RestoreEnabled(OpenLibrary("abc")));
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_NullThemesRootDisablesRestore()
    {
        SeedTheme("abc");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            Save(OpenLibrary("abc"));
            Assert.True(File.Exists(CopyPath("abc")));
            Assert.False(RestoreEnabled(OpenLibrary("abc", nullRoot: true)));
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_SuffixedIdKeepsItsCopy()
    {
        SeedTheme("abc-2");
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("abc-2");
            Save(window);
            Assert.True(File.Exists(CopyPath("abc-2")));
            Assert.True(RestoreEnabled(window));
            return true;
        });
    }

    [Fact]
    public void LibrarySave_RestoreCopy_NoThemeJsonNoWarning()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("zzz");
            Save(window);
            Assert.DoesNotContain("restore copy failed", RestoreWarning(window) ?? string.Empty);
            return true;
        });
    }

    // T807: a sized import lives in <root>/<W>x<H>/<id>.
    [Fact]
    public void LibrarySave_SizedFolder_SavesKeepsCopyAndRestores()
    {
        string folder = Path.Combine(_root, "480x1920", "abc");
        SeedTheme(Path.Combine("480x1920", "abc"));
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke<bool>(() =>
        {
            var window = OpenLibrary("abc");
            Save(window);
            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(folder).Name);
            Assert.True(File.Exists(CopyPath("abc")));
            Assert.True(RestoreEnabled(window));
            WriteFolderTheme(Path.Combine("480x1920", "abc"), Theme("Changed", true));
            var requested = new List<OpenThemeDocument>();
            window.DocumentRequested = (doc, _) => requested.Add(doc.Model);

            ClickRestore(window);

            Assert.Equal("Ok", OpenThemeLoader.LoadFolder(folder).Name);
            Assert.Equal("Ok", Assert.Single(requested).Name);
            Assert.False(Directory.Exists(Path.Combine(_root, "abc")));
            return true;
        });
    }

    // T873: a host composed with the real library resolves <root>/<W>x<H>/<id> for thumbnails.
    [Fact]
    public void Host_Show_RealLibrary_FolderOfResolvesSizedThemeFolder()
    {
        var lib = Directory.CreateDirectory(Path.Combine(_dir, "lib")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(lib, "480x1920", "abc")).FullName;
        File.WriteAllText(Path.Combine(folder, "theme.json"), "{}");
        File.WriteAllText(Path.Combine(_dir, "settings.json"),
            "{\"schemaVersion\":1,\"themes\":{\"likes\":[],\"libraryDir\":" + System.Text.Json.JsonSerializer.Serialize(lib) + "}}");
        var previousFolderOf = ThemeThumbnails.FolderOf;
        try
        {
            var scheduler = new ManualScheduler();
            var runtime = new OpenTurzx.Core.Transports.DeviceRuntime(() => Array.Empty<OpenTurzx.Core.Transports.DeviceCandidate>(),
                _ => throw new NotSupportedException("no device link in this test"), scheduler);
            var sessions = new OpenTurzx.Core.Frames.DeviceSessionManager(runtime, _ => null,
                (_, _) => throw new NotSupportedException("no frame source in this test"), scheduler, new StubClock());
            using var devices = new ComposedDevices(runtime, sessions);
            using var ui = UiSession.OnApplicationThread();
            ui.Invoke(() =>
            {
                var host = MainWindowHost.Compose(_dir, "en", noActivate: true, autostart: null, devices: devices,
                    useRealLibrary: true);
                // No machine probes: the background first-start import must not write into the temp library.
                host.LocatorFactory = () => new NoThemesLocator();
                host.Show();
            });
            Assert.Equal(folder, ThemeThumbnails.FolderOf!("abc"));
        }
        finally { ThemeThumbnails.FolderOf = previousFolderOf; }
    }

    private sealed class NoThemesLocator : OpenTurzx.Core.Library.IManufacturerThemeLocator
    {
        public IReadOnlyList<string> Find() => Array.Empty<string>();
    }

    private sealed class StubClock : OpenTurzx.Core.Telemetry.ITimeSource
    {
        public long MonotonicMs => 0;
    }

    private sealed class ManualScheduler : OpenTurzx.Core.Transports.IDeviceScheduler
    {
        public IDisposable Every(TimeSpan period, Action tick) => new Noop();

        private sealed class Noop : IDisposable
        {
            public void Dispose() { }
        }
    }

    private string CopyPath(string id) => Path.Combine(_root, ".restore", id + ".otheme");

    private string ThemeJson(string id) => Path.Combine(_root, id, "theme.json");

    // Library folder layout (theme.json as plain JSON + assets), same as SeedTheme.
    private void WriteFolderTheme(string id, OpenThemeDocument theme)
    {
        using var zip = new MemoryStream();
        OpenThemeWriter.Save(theme, zip);
        zip.Position = 0;
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, Path.Combine(_root, id), true);
    }

    private OpenThemeDocument LoadCopy(string id)
    {
        using var fs = File.OpenRead(CopyPath(id));
        return OpenThemeLoader.Load(fs);
    }

    private EditorWindow OpenLibrary(string themeKey, string name = "Ok", bool nullRoot = false)
    {
        Compose(new[] { ("dev1", "abc") }, nullRoot);
        return new EditorWindow(new EditorDocument(Theme(name, true), new Clock()), themeKey)
        {
            SaveChoiceOverride = () => 2,
            Loc = OpenTurzx.App.Tests.Editor.EditorSaveApplyTests.EnLoc(),
            ShowNoticeOverride = _ => { },
        };
    }

    private static void Save(EditorWindow window) => ((EditorViewModel)window.DataContext).MenuCommands["File.Save"]!.Execute(null);

    private static System.Windows.Controls.Button RestoreButton(EditorWindow window) =>
        Assert.IsType<System.Windows.Controls.Button>(window.FindName("RestoreButton"));

    private static bool RestoreEnabled(EditorWindow window) => RestoreButton(window).IsEnabled;

    private static void ClickRestore(EditorWindow window) =>
        RestoreButton(window).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

    private static string? RestoreWarning(EditorWindow window)
    {
        var field = typeof(EditorWindow).GetField("_restoreCopyWarning", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return (string?)field!.GetValue(window);
    }

    private static void ClearRestoreHooks()
    {
        foreach (var name in new[] { "LibraryKeepRestoreCopy", "LibraryHasRestoreCopy", "LibraryRestore" })
            typeof(EditorWindow).GetField(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(null, null);
    }

    // Composes the host, opens an editor on themeKey and runs one menu command; returns the report box text.
    private string Run(string themeKey, string command, (string Id, string Theme)[] devices, string name = "Ok", bool withElement = true,
        OpenThemeDocument? doc = null, string? savePath = null)
    {
        using var ui = UiSession.OnApplicationThread();
        return ui.Invoke(() =>
        {
            Compose(devices);
            _applied.Clear();
            _namesAtApply.Clear();
            var window = new EditorWindow(new EditorDocument(doc ?? Theme(name, withElement), new Clock()), themeKey) { SaveChoiceOverride = () => 2, Loc = OpenTurzx.App.Tests.Editor.EditorSaveApplyTests.EnLoc(), ShowNoticeOverride = _ => { } };
            if (savePath is not null) window.SavePathOverride = () => savePath;
            ((EditorViewModel)window.DataContext).MenuCommands[command]!.Execute(null);
            return window.ReportBox.Text;
        });
    }

    private ShellModel Compose((string Id, string Theme)[] devices, bool nullRoot = false)
    {
        var sink = new Sink((device, theme) =>
        {
            _applied.Add((device, theme));
            // T807: the theme may live in a size folder.
            string folder = Path.Combine(_root, theme!);
            if (!Directory.Exists(folder)) folder = Path.Combine(_root, "480x1920", theme!);
            _namesAtApply.Add(OpenThemeLoader.LoadFolder(folder).Name);
        }, _stopped.Add);
        var host = new MainWindowHost(_dir, "en", true, deviceSource: new Source(devices.Select(d => d.Id)),
            detailStore: new Store(devices.ToDictionary(d => d.Id, d => d.Theme)), detailSink: sink);
        host.Show();
        var main = (MainWindow)typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        main.ThemesRoot = nullRoot ? null : _root;
        return (ShellModel)main.DataContext;
    }

    // A real 1x1 PNG: the loader checks the image header of every asset.
    private static byte[] Png() => Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static OpenThemeDocument Theme(string name, bool withElement) => new()
    {
        Name = name,
        Canvas = new OpenCanvas { Width = 480, Height = 1920 },
        Background = "#FF000000",
        Elements = withElement
            ? new List<OpenElement> { new OpenImageElement { Kind = "image", Id = "bg", Title = "bg", Source = "bg.png" } }
            : new List<OpenElement>(),
        Assets = new Dictionary<string, byte[]> { ["bg.png"] = Png() },
    };

    // Library layout: <root>/<id>/theme.json + assets. Returns the theme.json path.
    private string SeedTheme(string id)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, id)).FullName;
        using var zip = new MemoryStream();
        OpenThemeWriter.Save(Theme("Old", true), zip);
        zip.Position = 0;
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, folder);
        return Path.Combine(folder, "theme.json");
    }

    private sealed class Source(IEnumerable<string> ids) : IDeviceSource
    {
        public IReadOnlyList<DeviceInfo> Devices { get; } = ids.Select(id => new DeviceInfo(id, id, DeviceConnectionState.Connected, 0)).ToList();
        public event EventHandler? Changed { add { } remove { } }
        public bool Forget(string id) => false;
    }

    private sealed class Store(Dictionary<string, string> active) : IDeviceSettingsStore
    {
        public DeviceSettingsDto Load(string stableId) => new(stableId, 50, false, 0, 0, 0, 0, 0, active[stableId], Array.Empty<ScheduleRowDto>());
        public void Save(string stableId, DeviceSettingsDto settings) { }
    }

    private sealed class Sink(Action<string, string?> onTheme, Action<string> onStop) : ILiveDeviceSink
    {
        public void StopRun(string id) => onStop(id);
        public void ApplyBrightness(string id, int percent) { }
        public void ApplyDisplay(string id, int rotation, int flip) { }
        public void ApplyModes(string id, int startMode, int offlineMode) { }
        public void ApplyTheme(string id, string? themeId) => onTheme(id, themeId);
    }

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    }
}
