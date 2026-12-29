// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.App.Editor;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T447: SetBackgroundVideo with a frame-0 still asset (VM level, one undo step).
public class T447SetBackgroundVideoStillTests
{
    private sealed class Clock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero); }

    private sealed class Clip : IClipboardStore
    {
        private string? _t;
        public void SetText(string text) => _t = text;
        public string? GetText() => _t;
    }

    private sealed class MemFs : IEditorFileSystem
    {
        private readonly Dictionary<string, byte[]> _f = new(StringComparer.Ordinal);
        public bool Exists(string path) => _f.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => _f[path];
        public void WriteAllBytes(string path, byte[] bytes) => _f[path] = bytes;
        public void Replace(string sourcePath, string destinationPath) { _f[destinationPath] = _f[sourcePath]; _f.Remove(sourcePath); }
        public void Delete(string path) => _f.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) { }
    }

    private static (EditorViewModel Vm, EditorDocument Doc) Create()
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "T447", Canvas = new OpenCanvas { Width = 480, Height = 1920 } }, new Clock());
        var fs = new MemFs();
        var save = new SaveService(fs, new AutosaveService(fs, new Clock(), "work/recovery"));
        return (new EditorViewModel(doc, new ClipboardService(new Clip()), save, new ViewTransform(), "theme"), doc);
    }

    private static readonly byte[] Vb = { 1, 2, 3 };
    private static readonly byte[] Sb = { 0x89, 0x50, 0x4E, 0x47, 9 };

    private static OpenVideoElement Video(EditorDocument doc) => Assert.IsType<OpenVideoElement>(Assert.Single(doc.Model.Elements));

    [Fact]
    public void T447_WithStill_SetsStill_TwoAssets()
    {
        var (vm, doc) = Create();
        vm.SetBackgroundVideo("clip.mp4", Vb, "clip.still.png", Sb);
        var v = Video(doc);
        Assert.Equal("clip.mp4", v.Source);
        Assert.Equal("clip.still.png", v.Still);
        Assert.Equal(2, doc.Model.Assets.Count);
        Assert.Equal(Sb, doc.Model.Assets["clip.still.png"]);
    }

    [Fact]
    public void T447_WithStill_OneUndoRemovesAll()
    {
        var (vm, doc) = Create();
        vm.SetBackgroundVideo("clip.mp4", Vb, "clip.still.png", Sb);
        Assert.True(doc.History.Undo());
        Assert.Empty(doc.Model.Assets);
        Assert.Empty(doc.Model.Elements);
    }

    [Fact]
    public void T447_SecondCall_ReplacesVideoAndStill()
    {
        var (vm, doc) = Create();
        vm.SetBackgroundVideo("a.mp4", Vb, "a.still.png", Sb);
        vm.SetBackgroundVideo("b.mp4", Vb, "b.still.png", Sb);
        var v = Video(doc);
        Assert.Equal("b.mp4", v.Source);
        Assert.Equal("b.still.png", v.Still);
    }

    [Fact]
    public void T447_ExistingAssetNames_NoDuplicateNoThrow()
    {
        var (vm, doc) = Create();
        vm.SetBackgroundVideo("clip.mp4", Vb, "clip.still.png", Sb);
        vm.SetBackgroundVideo("clip.mp4", Vb, "clip.still.png", Sb);
        Assert.Equal(2, doc.Model.Assets.Count);
        Assert.Equal("clip.still.png", Video(doc).Still);
    }

    [Fact]
    public void T447_NullStill_OldBehaviour()
    {
        var (vm, doc) = Create();
        vm.SetBackgroundVideo("clip.mp4", Vb, null, null);
        Assert.Null(Video(doc).Still);
        Assert.Single(doc.Model.Assets);
    }
}
