// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Windows.Input;
using OpenTurzx.App.Editor;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T62c RED: bar properties row knobSize (int 0..8192) + Add.DynamicBar old defaults (knob 20, radius 4, 8x200, border 1).
// Runtime lookup: RED without compile error.
public class KnobSizePropertyRowTests
{
    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 27, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class Fs : IEditorFileSystem
    {
        private readonly Dictionary<string, byte[]> _f = new(StringComparer.Ordinal);
        public bool Exists(string path) => _f.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => _f[path];
        public void WriteAllBytes(string path, byte[] bytes) => _f[path] = bytes;
        public void Replace(string s, string d) { _f[d] = _f[s]; _f.Remove(s); }
        public void Delete(string path) => _f.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) { }
    }

    private sealed class Clip : IClipboardStore
    {
        private string? _t;
        public void SetText(string text) => _t = text;
        public string? GetText() => _t;
    }

    private static (EditorViewModel Vm, EditorDocument Doc) Create()
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "T", Canvas = new OpenCanvas { Width = 480, Height = 1920 }, Elements = new List<OpenElement>() },
            new Clock());
        var fs = new Fs();
        var save = new SaveService(fs, new AutosaveService(fs, new Clock(), "work/recovery"));
        return (new EditorViewModel(doc, new ClipboardService(new Clip()), save, new ViewTransform(), "t.otheme"), doc);
    }

    private static int Knob(OpenElement e)
    {
        var p = typeof(OpenBarElement).GetProperty("KnobSize");
        Assert.True(p is not null, "OpenBarElement.KnobSize (int) does not exist yet");
        return (int)p!.GetValue(e)!;
    }

    private static FieldRow KnobRow()
    {
        IReadOnlyList<FieldRow>? rows = PropertyFieldSpec.Rows("bar");
        Assert.NotNull(rows);
        FieldRow? row = rows!.FirstOrDefault(r => r.Id == "knobSize");
        Assert.True(row is not null, "bar rows have no 'knobSize' row yet");
        return row!;
    }

    [Fact]
    public void Bar_rows_contain_int_knobSize_row_with_range_0_to_8192()
    {
        FieldRow row = KnobRow();
        Assert.Equal(FieldControl.Int, row.Control);
        var bar = new OpenBarElement { Id = "b", Kind = "bar", Direction = "ltr", Length = 200, Thickness = 8 };
        Assert.Equal((0d, 8192d), row.Range(bar));
    }

    [Fact]
    public void Bar_knobSize_row_sits_after_borderWidth()
    {
        IReadOnlyList<string> ids = PropertyFieldSpec.Rows("bar")!.Select(r => r.Id).ToList();
        int b = ids.ToList().IndexOf("borderWidth"), k = ids.ToList().IndexOf("knobSize");
        Assert.True(k >= 0, "no knobSize row");
        Assert.Equal(b + 1, k);
    }

    [Fact]
    public void Set_via_property_command_then_undo_and_save_round_trip()
    {
        var (vm, doc) = Create();
        vm.MenuCommands["Add.StatusBar"]!.Execute(null);
        var bar = (OpenBarElement)doc.Elements[^1];
        Assert.Equal(0, Knob(bar)); // plain bar: no dot

        FieldRow row = KnobRow();
        Assert.Equal("0", PropertyFieldSpec.Read(bar, row));
        doc.Execute(PropertyFieldSpec.Command(bar, row, "14"));
        Assert.Equal(14, Knob(bar));
        Assert.Equal("14", PropertyFieldSpec.Read(bar, row));

        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc.Model, ms);
        OpenThemeDocument back = OpenThemeLoader.Load(new MemoryStream(ms.ToArray()));
        Assert.Equal(14, Knob(back.Elements[^1]));

        Assert.True(doc.History.Undo());
        Assert.Equal(0, Knob(bar));
    }

    [Fact]
    public void Add_DynamicBar_uses_old_defaults()
    {
        var (vm, doc) = Create();
        vm.MenuCommands["Add.DynamicBar"]!.Execute(null);
        var bar = Assert.IsType<OpenBarElement>(doc.Elements[^1]);
        Assert.Equal(20, Knob(bar));
        Assert.Equal(4, bar.CornerRadius);
        Assert.Equal(8, bar.Thickness);
        Assert.Equal(200, bar.Length);
        Assert.Equal(1, bar.BorderWidth);
        Assert.Equal("ltr", bar.Direction);
    }

    [Fact]
    public void Add_StatusBar_has_no_dot()
    {
        var (vm, doc) = Create();
        vm.MenuCommands["Add.StatusBar"]!.Execute(null);
        Assert.Equal(0, Knob(doc.Elements[^1]));
    }
}
