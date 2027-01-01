// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Editor.Infrastructure;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T361: A-118 delete selects the previous (or first) element; A-131 load theme accepts any file.
// The A-131 dialog is inspected through CreateImportDialog(); it is never shown.
[Collection("Views")]
public class T361EditorDeleteSelectTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 11, 16, 10, 0, 0, TimeSpan.Zero); }

    private sealed class MemoryClipboard : IClipboardStore
    {
        private string? _text;
        public void SetText(string text) => _text = text;
        public string? GetText() => _text;
    }

    private sealed class MemoryFileSystem : IEditorFileSystem
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        public bool Exists(string path) => _files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => _files[path];
        public void WriteAllBytes(string path, byte[] bytes) => _files[path] = bytes;
        public void Replace(string sourcePath, string destinationPath)
        {
            _files[destinationPath] = _files[sourcePath];
            _files.Remove(sourcePath);
        }
        public void Delete(string path) => _files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) { }
    }

    private static (ICommand Delete, ICommand Undo, EditorDocument Doc, List<string> Messages) Create()
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 480, Height = 1920 } },
            new FixedClock());
        var list = new List<OpenElement>();
        for (var i = 0; i < 3; i++)
        {
            var el = ElementFactory.Create(doc, "label")!;
            el.Title = "label " + (i + 1);
            list.Add(el);
            doc.Model.Elements = list;
        }
        doc.Selection.Clear();
        var fs = new MemoryFileSystem();
        var save = new SaveService(fs, new AutosaveService(fs, new FixedClock(), "work/recovery"));
        var vm = new EditorViewModel(doc, new ClipboardService(new MemoryClipboard()), save, new ViewTransform(), "themes/t361.otheme");
        var messages = new List<string>();
        vm.MessageRaised += (key, _) => messages.Add(key);
        return (vm.MenuCommands["Edit.Delete"]!, vm.MenuCommands["History.Undo"]!, doc, messages);
    }

    [Theory]
    [InlineData(0, 0)] // first deleted: select the new first
    [InlineData(1, 0)] // middle deleted: select previous
    [InlineData(2, 1)] // last deleted: previous is the new last
    public void EditorDeleteSelect_Single_SelectsPreviousOrFirst(int deleted, int expectedAfter)
    {
        var (delete, _, doc, messages) = Create();
        var id = doc.Elements[deleted].Id;
        doc.Selection.SelectOnly(id);

        delete.Execute(null);

        Assert.Equal(2, doc.Elements.Count);
        Assert.Equal(-1, doc.IndexOf(id));
        Assert.Equal(new[] { doc.Elements[expectedAfter].Id }, doc.Selection.Ids);
        Assert.Empty(messages);
    }

    [Fact]
    public void EditorDeleteSelect_Multi_SelectsNone()
    {
        var (delete, _, doc, messages) = Create();
        doc.Selection.SetIds(new[] { doc.Elements[0].Id, doc.Elements[1].Id });

        delete.Execute(null);

        Assert.Single(doc.Elements);
        Assert.Empty(doc.Selection.Ids);
        Assert.Empty(messages);
    }

    [Fact]
    public void EditorDeleteSelect_Undo_RestoresElementAtIndex()
    {
        var (delete, undo, doc, _) = Create();
        var id = doc.Elements[1].Id;
        doc.Selection.SelectOnly(id);

        delete.Execute(null);
        undo.Execute(null);

        Assert.Equal(3, doc.Elements.Count);
        Assert.Equal(1, doc.IndexOf(id));
    }

    [Fact]
    public void EditorDeleteSelect_LoadTheme_NonThemeFile_KeepsDocument()
    {
        var path = Path.Combine(Path.GetTempPath(), "t361-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, "not a theme");
        using var ui = new UiSession();
        var opener = Opener();
        try
        {
            var picks = 0;
            var (window, before) = ui.Invoke(() =>
            {
                opener.OpenTheme("Alpha");
                var w = opener.Windows[0];
                typeof(EditorWindow).GetProperty("OpenPathOverride", All)!.SetValue(w, (Func<string?>)(() => { picks++; return path; }));
                return (w, w.Document);
            });

            ui.Invoke(() =>
            {
                var button = (Button)Find(window, "Edt.Import")!;
                ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
            var end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && ui.Invoke(() => picks) == 0) Thread.Sleep(50);

            Assert.Equal(1, ui.Invoke(() => picks));
            var message = ui.Invoke(() => ((TextBlock)Find(window, "Edt.Status.Message")!).Text);
            Assert.Contains(Path.GetFileName(path), message); // edt.msg.openfail names the file
            ui.Invoke(() =>
            {
                Assert.Same(window, Assert.Single(opener.Windows));
                Assert.Same(before, window.Document);
                return true;
            });
        }
        finally
        {
            ui.Invoke(() => { opener.CloseAll(); return true; });
            File.Delete(path);
        }
    }

    [Fact]
    public void EditorDeleteSelect_LoadTheme_Dialog_ThemeFilesFromLibraryFolder()
    {
        var themes = LibraryFolders.DefaultThemesDir;
        var sized = Path.Combine(themes, ThemeLibrary.ResolutionFolderName(320, 240));
        var expected = Directory.Exists(sized) ? sized : Directory.Exists(themes) ? themes : Path.GetTempPath();
        using var ui = new UiSession();
        var opener = Opener();
        try
        {
            var (filter, folder) = ui.Invoke(() =>
            {
                opener.OpenTheme("Alpha");
                var create = typeof(EditorWindow).GetMethod("CreateImportDialog", All);
                Assert.True(create is not null, "seam missing: internal OpenFileDialog CreateImportDialog() on EditorWindow");
                var dialog = (Microsoft.Win32.OpenFileDialog)create!.Invoke(opener.Windows[0], null)!;
                return (dialog.Filter, dialog.InitialDirectory);
            });

            const string types = "theme.json;*.openturzx;*.otheme;*.zip;*.turtheme";
            Assert.Equal(types + "|" + types + "|All files (*.*)|*.*", filter);
            Assert.Equal(expected, folder);
        }
        finally
        {
            ui.Invoke(() => { opener.CloseAll(); return true; });
        }
    }

    private static EditorWindowOpener Opener()
    {
        EditorDocument Doc() => new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
        return new EditorWindowOpener(() => null, _ => Doc(), Doc, new FakeDialogService()) { CarriedStateFilter = _ => WindowState.Normal, BeforeShow = UiSession.PlaceOffscreen };
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }
}
