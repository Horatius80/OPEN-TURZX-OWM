// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Linq;
using System.Text.Json;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// A19 (E24) and R03 (sec 7): atomic save, byte-identical re-save, unknown property preservation.
public class EditorFilesTests
{
    private const string ThemePath = @"C:\themes\a.otheme";
    private const string RecoveryFolder = @"C:\recovery";

    [Fact]
    public void A19_SaveReopenSave_SecondFileIsByteIdentical()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        var saver = new SaveService(fs, new AutosaveService(fs, clock, RecoveryFolder));
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");

        SaveResult first = saver.Save(doc, ThemePath, "key-1");
        Assert.True(first.Success, first.Error);
        Assert.True(fs.Files.ContainsKey(ThemePath));
        byte[] firstBytes = fs.Files[ThemePath];
        Assert.NotEmpty(firstBytes);

        EditorDocument? reopened = new EditorFiles(fs, clock).Open(ThemePath);
        Assert.NotNull(reopened);
        Assert.Equal(2, EditorTestKit.Count(reopened!));

        SaveResult second = saver.Save(reopened!, ThemePath, "key-1");
        Assert.True(second.Success, second.Error);
        Assert.Equal(firstBytes, fs.Files[ThemePath]);
    }

    [Fact]
    public void A19_ForcedWriteFailure_LeavesOriginalBytesUnchanged()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        byte[] original = { 0x50, 0x4B, 0x03, 0x04, 0x01, 0x02 };
        fs.Files[ThemePath] = original;
        fs.FailWritesContaining = ".tmp";
        var saver = new SaveService(fs, new AutosaveService(fs, clock, RecoveryFolder));
        EditorDocument doc = EditorTestKit.NewDoc(clock, "a", "b");

        SaveResult result = saver.Save(doc, ThemePath, "key-2");

        Assert.Single(fs.AttemptedWrites);
        Assert.Contains(".tmp", fs.AttemptedWrites[0]);
        Assert.False(result.Success);
        Assert.Equal(original, fs.Files[ThemePath]);
        Assert.DoesNotContain(ThemePath, fs.WrittenPaths);
    }

    [Fact]
    public void R03_UnknownPropertiesAndTheirOrderSurviveEditAndSave()
    {
        var clock = new FakeClock();
        var fs = new FakeEditorFileSystem();
        string extended = "{\"x-vendor\":{\"z\":1,\"a\":2},\"x-note\":\"n\"," + EditorTestKit.Label("a").Substring(1);
        EditorDocument doc = EditorTestKit.NewDocFrom(clock, extended, EditorTestKit.Label("b"));
        var saver = new SaveService(fs, new AutosaveService(fs, clock, RecoveryFolder));
        doc.Execute(new AddElementCommand(EditorTestKit.LabelElement("c")));

        SaveResult saved = saver.Save(doc, ThemePath, "key-3");
        Assert.True(saved.Success, saved.Error);

        EditorDocument? reopened = new EditorFiles(fs, clock).Open(ThemePath);
        Assert.NotNull(reopened);
        Assert.Equal(3, EditorTestKit.Count(reopened!));

        OpenElement? a = reopened!.Find("a");
        Assert.NotNull(a);
        JsonElement raw = a?.Raw is { ValueKind: JsonValueKind.Object } r ? r : default;
        Assert.Equal(JsonValueKind.Object, raw.ValueKind);

        // ED5: every unknown property keeps its value and the relative order of unknown keys.
        Assert.Equal(ExpectedUnknownOrder, UnknownNames(raw));
        Assert.True(raw.TryGetProperty("x-vendor", out JsonElement vendor));
        Assert.Equal(new[] { "z", "a" }, vendor.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(1, vendor.GetProperty("z").GetInt32());
        Assert.Equal(2, vendor.GetProperty("a").GetInt32());
        Assert.Equal("n", raw.GetProperty("x-note").GetString());

        // Planted negative: writer output of a doc whose unknown keys are swapped must fail the same ED5 check.
        string swapped = "{\"x-note\":\"n\",\"x-vendor\":{\"z\":1,\"a\":2}," + EditorTestKit.Label("a").Substring(1);
        EditorDocument swappedDoc = EditorTestKit.NewDocFrom(clock, swapped, EditorTestKit.Label("b"));
        fs.Files[SwappedPath] = EditorTestKit.SaveBytes(swappedDoc);
        JsonElement swappedRaw = ReopenElementRaw(fs, clock, SwappedPath, "a");
        Assert.NotEqual(ExpectedUnknownOrder, UnknownNames(swappedRaw));
        Assert.Equal(new[] { "x-note", "x-vendor" }, UnknownNames(swappedRaw));
    }

    private static readonly string[] ExpectedUnknownOrder = { "x-vendor", "x-note" };
    private const string SwappedPath = @"C:\themes\swapped.otheme";

    // Unknown properties are the x-* keys; known S03 keys are excluded from the order check (ED5).
    private static string[] UnknownNames(JsonElement raw) =>
        raw.EnumerateObject().Select(p => p.Name).Where(n => n.StartsWith("x-", StringComparison.Ordinal)).ToArray();

    private static JsonElement ReopenElementRaw(FakeEditorFileSystem fs, FakeClock clock, string path, string id)
    {
        EditorDocument? reopened = new EditorFiles(fs, clock).Open(path);
        Assert.NotNull(reopened);
        OpenElement? element = reopened!.Find(id);
        Assert.NotNull(element);
        JsonElement raw = element?.Raw is { ValueKind: JsonValueKind.Object } r ? r : default;
        Assert.Equal(JsonValueKind.Object, raw.ValueKind);
        return raw;
    }
}
