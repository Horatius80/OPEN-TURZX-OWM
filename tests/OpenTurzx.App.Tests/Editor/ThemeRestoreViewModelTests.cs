// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using OpenTurzx.App.Editor;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T346 (A-141, A-053 logic): Save/SaveAs leave a restore copy; Restore() puts it back and raises Restored. Fake IO only.
public class ThemeRestoreViewModelTests
{
    private const string ThemePath = "t.turtheme";
    private static readonly string CopyPath = Path.Combine("restore", ThemePath);

    private static (EditorViewModel Vm, MemFs Fs, List<string> Restored, List<string> Failures) Make(string themePath = ThemePath)
    {
        var doc = new EditorDocument(
            new OpenThemeDocument
            {
                Name = "Ok",
                Canvas = new OpenCanvas { Width = 480, Height = 1920 },
                Background = "#FF000000",
                Elements = new List<OpenElement> { new OpenImageElement { Kind = "image", Id = "bg", Title = "bg", Source = "bg.png" } },
            },
            new Clock());
        var fs = new MemFs();
        var save = new SaveService(fs, new AutosaveService(fs, new Clock(), "recovery"));
        var vm = new EditorViewModel(doc, new ClipboardService(new Clip()), save, new ViewTransform(), themePath);
        var restored = new List<string>();
        var failures = new List<string>();
        vm.Restored += p => restored.Add(p);
        vm.SaveFailed += e => failures.Add(e);
        return (vm, fs, restored, failures);
    }

    [Fact]
    public void Save_WritesByteIdenticalRestoreCopy()
    {
        var (vm, fs, _, _) = Make();
        Assert.True(vm.Save());
        Assert.Equal(fs.Files[ThemePath], fs.Files[CopyPath]);
    }

    [Fact]
    public void SaveAs_WritesRestoreCopyNextToNewPath()
    {
        var (vm, fs, _, _) = Make();
        string other = Path.Combine("other", "n.turtheme");
        Assert.True(vm.SaveAs(other));
        Assert.Equal(fs.Files[other], fs.Files[Path.Combine("other", "restore", "n.turtheme")]);
    }

    [Fact]
    public void Restore_PutsCopyBack_DiscardsRecovery_AndRaisesRestored()
    {
        var (vm, fs, restored, failures) = Make();
        Assert.True(vm.Save());
        byte[] saved = fs.Files[ThemePath];
        fs.Files[ThemePath] = new byte[] { 1, 2, 3 };
        string recovery = Path.Combine("recovery", ThemePath + "~0000000000000000001.otheme");
        fs.Files[recovery] = new byte[] { 9 };

        Assert.True(vm.Restore());

        Assert.Equal(saved, fs.Files[ThemePath]);
        Assert.Equal(ThemePath, Assert.Single(restored));
        Assert.False(fs.Files.ContainsKey(recovery));
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData(ThemePath)]
    [InlineData("")]
    public void Restore_WithoutCopyOrThemePath_IsFalseAndRaisesNothing(string themePath)
    {
        var (vm, fs, restored, failures) = Make(themePath);
        byte[] original = { 1, 2, 3 };
        fs.Files[ThemePath] = original;

        Assert.False(vm.Restore());

        Assert.Same(original, fs.Files[ThemePath]);
        Assert.Single(fs.Files);
        Assert.Empty(restored);
        Assert.Empty(failures);
    }

    [Fact]
    public void Restore_WriteFailure_RaisesSaveFailed()
    {
        var (vm, fs, restored, failures) = Make();
        byte[] original = { 1, 2, 3 };
        fs.Files[ThemePath] = original;
        fs.Files[CopyPath] = new byte[] { 4, 5, 6 };
        fs.FailWrites = true;

        Assert.False(vm.Restore());

        Assert.Same(original, fs.Files[ThemePath]);
        Assert.Equal("injected write failure", Assert.Single(failures));
        Assert.Empty(restored);
    }

    // T749 characterization: a failed SaveAs after a good Save keeps the old restore copy byte-identical,
    // writes nothing under the new name, rolls back Document.Model.Name, and leaves _themePath on the old path.
    [Fact]
    public void SaveAs_FailureAfterSave_KeepsCopyAndRollsBackName()
    {
        var (vm, fs, _, failures) = Make();
        Assert.True(vm.Save());
        byte[] copyBefore = fs.Files[CopyPath].ToArray();
        string oldName = vm.Document.Model.Name;
        string other = Path.Combine("other", "n.turtheme");
        string newCopy = Path.Combine("other", "restore", "n.turtheme");
        fs.FailWrites = true;

        Assert.False(vm.SaveAs(other));

        Assert.Equal(copyBefore, fs.Files[CopyPath]);
        Assert.False(fs.Files.ContainsKey(other));
        Assert.False(fs.Files.ContainsKey(newCopy));
        Assert.DoesNotContain(fs.Files.Keys, k => k.StartsWith("other", StringComparison.Ordinal));
        Assert.Equal(oldName, vm.Document.Model.Name);
        Assert.Equal("injected write failure", Assert.Single(failures));

        fs.FailWrites = false;
        Assert.True(vm.Save());
        Assert.Equal(fs.Files[ThemePath], fs.Files[CopyPath]);
        Assert.False(fs.Files.ContainsKey(other));
    }

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class Clip : IClipboardStore
    {
        private string? _text;
        public string? GetText() => _text;
        public void SetText(string text) => _text = text;
    }

    private sealed class MemFs : IEditorFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public bool FailWrites { get; set; }
        public bool Exists(string path) => Files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes)
        {
            if (FailWrites) throw new IOException("injected write failure");
            Files[path] = bytes;
        }
        public void Replace(string sourcePath, string destinationPath)
        {
            Files[destinationPath] = Files[sourcePath];
            Files.Remove(sourcePath);
        }
        public void Delete(string path) => Files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) =>
            Files.Keys.Where(k => Path.GetDirectoryName(k) == folder).ToList();
        public void CreateDirectory(string path)
        {
        }
    }
}
