// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T534 (S50 E24): Save (3-way choice) through the real EditorWindow, then reopen in a fresh window and compare.
// OLD behaviour: ThemeStudio SaveChoiceDialog.cs (0 = cancel, 1 = save, 2 = save and apply), MainViewModel.cs SaveWithChoice.
// The modal dialog is replaced by SaveChoiceOverride, the file picker by SavePathOverride.
[Collection("Views")]
[Trait("Category", "E2E")]
public class E24SaveReopenE2ETests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Fixture(bool withElements = true)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = "E2E24", Canvas = new OpenCanvas { Width = 320, Height = 240 }, Background = "#FF101010" }, new FixedClock());
        if (!withElements) return doc;
        Add("label", 10, 10);
        Add("label", 40, 90);
        Add("datetime", 10, 170);
        return doc;

        void Add(string kind, int x, int y)
        {
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException(kind);
            el.X = x; el.Y = y; el.Visible = true;
            if (el is OpenLabelElement t) t.Text = "Uložit žluťoučký";
            doc.Execute(new AddElementCommand(el));
        }
    }

    // EditorE2EKit.OpenEditor opens the theme under key "E2E" (already has a file). E24 needs a never-saved
    // theme (empty key), so Save asks for the path: same as the app's File.New / import windows.
    private static (EditorWindow Window, EditorWindowOpener Opener) OpenUnsaved(UiSession ui, EditorDocument doc)
    {
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenDocument(doc); return true; });
        return (ui.Invoke(() => opener.Windows.Single()), opener);
    }

    // What the window saw: how often each seam ran, and what it reported.
    private sealed class Seen
    {
        public int ChoiceAsked, PathAsked, Applied, Notices;
        public bool FileExistedOnApply;
        public readonly List<string> Messages = new();
    }

    private static Seen Arm(UiSession ui, EditorWindow w, int choice, string path)
    {
        var seen = new Seen();
        ui.Invoke(() =>
        {
            w.SaveChoiceOverride = () => { seen.ChoiceAsked++; return choice; };
            w.SavePathOverride = () => { seen.PathAsked++; return path; };
            w.ShowNoticeOverride = _ => seen.Notices++;
            w.ApplyTheme = () => { seen.Applied++; seen.FileExistedOnApply = File.Exists(path); return null; };
            EditorE2EKit.Vm(w).MessageRaised += (key, _) => seen.Messages.Add(key);
            return true;
        });
        return seen;
    }

    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static T Find<T>(Window w, string id) where T : FrameworkElement =>
        (T)(EditorE2EKit.FindById(w, id) ?? throw new InvalidOperationException($"AutomationId '{id}' not found."));

    private static void ClickSave(UiSession ui, EditorWindow w) => EditorE2EKit.Invoke(ui, w, "Edt.Save");

    private static string StatusText(UiSession ui, EditorWindow w) => ui.Invoke(() => { Drain(w); return Find<TextBlock>(w, "Edt.Status.Message").Text; });

    private static string SavedText(UiSession ui, EditorWindow w, string path) =>
        ui.Invoke(() => w.Loc!.Get("edt.msg.saved").Replace("{file}", Path.GetFileName(path)));

    private static bool AtSavedPoint(UiSession ui, EditorDocument doc) => ui.Invoke(() => doc.History.IsAtSavedPoint);

    private static OpenThemeDocument LoadFile(string path)
    {
        using var fs = File.OpenRead(path);
        return OpenThemeLoader.Load(fs);
    }

    // Every public property of every element (runtime type), in order.
    // Except Raw: the parsed source JSON kept for round-trip (a never-saved element only has kind + id there).
    // What the file itself holds is checked byte for byte in E24_Second_Save_Is_ByteIdentical.
    private static string[] Elements(OpenThemeDocument m) =>
        m.Elements.Select(e =>
        {
            var json = JsonSerializer.SerializeToNode(e, e.GetType())!.AsObject();
            json.Remove("Raw");
            return e.GetType().Name + " " + json.ToJsonString();
        }).ToArray();

    private static void AssertSameTheme(OpenThemeDocument expected, OpenThemeDocument actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal((expected.Canvas.Width, expected.Canvas.Height), (actual.Canvas.Width, actual.Canvas.Height));
        Assert.Equal(expected.Background, actual.Background);
        Assert.Equal(expected.Elements.Count, actual.Elements.Count);
        foreach (var (e, a) in Elements(expected).Zip(Elements(actual))) Assert.Equal(e, a); // per element: readable diff
    }

    private static void Cleanup(UiSession ui, EditorWindowOpener? opener, string dir, params Window?[] extra)
    {
        EditorE2EKit.CloseAll(ui, opener, extra);
        Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void E24_SaveChoice_Cancel_Writes_Nothing_And_Keeps_Dirty()
    {
        var dir = EditorE2EKit.TempDir();
        var path = Path.Combine(dir, "e24.otheme");
        using var ui = new UiSession();
        var doc = Fixture();
        var (w, opener) = OpenUnsaved(ui, doc);
        try
        {
            var seen = Arm(ui, w, 0, path);
            Assert.False(AtSavedPoint(ui, doc));
            var before = StatusText(ui, w);

            ClickSave(ui, w);

            Assert.Equal(1, seen.ChoiceAsked);
            Assert.Equal(0, seen.PathAsked);
            Assert.Equal(0, seen.Applied);
            Assert.False(File.Exists(path));
            Assert.Empty(Directory.GetFileSystemEntries(dir));
            Assert.False(AtSavedPoint(ui, doc));
            Assert.Equal(before, StatusText(ui, w));
        }
        finally { Cleanup(ui, opener, dir); }
    }

    [Fact]
    public void E24_SaveChoice_Save_Writes_File_Msg_Saved_And_Reopen_Equal()
    {
        var dir = EditorE2EKit.TempDir();
        var path = Path.Combine(dir, "e24.otheme");
        using var ui = new UiSession();
        var doc = Fixture();
        var (w, opener) = OpenUnsaved(ui, doc);
        Window? reopened = null;
        try
        {
            var seen = Arm(ui, w, 1, path);
            Assert.False(AtSavedPoint(ui, doc));

            ClickSave(ui, w);

            Assert.Equal(1, seen.ChoiceAsked);
            Assert.Equal(1, seen.PathAsked);
            Assert.Equal(0, seen.Applied);
            Assert.Equal(0, seen.Notices);
            Assert.True(File.Exists(path));
            Assert.True(AtSavedPoint(ui, doc));
            var text = SavedText(ui, w, path);
            Assert.Contains("e24.otheme", text);
            Assert.Equal(text, StatusText(ui, w));
            AssertSameTheme(doc.Model, LoadFile(path));

            var (w2, doc2) = EditorE2EKit.ReopenAndLoad(ui, path);
            reopened = w2;
            Assert.NotSame(w, w2);
            AssertSameTheme(doc.Model, doc2.Model);
            Assert.Equal(3, doc2.Model.Elements.Count);
            Assert.Equal("Uložit žluťoučký", Assert.IsType<OpenLabelElement>(doc2.Model.Elements[1]).Text);
        }
        finally { Cleanup(ui, opener, dir, reopened); }
    }

    [Fact]
    public void E24_SaveChoice_SaveAndApply_Choice_2_Saves_And_Applies()
    {
        var dir = EditorE2EKit.TempDir();
        var path = Path.Combine(dir, "e24.otheme");
        using var ui = new UiSession();
        var doc = Fixture();
        var (w, opener) = OpenUnsaved(ui, doc);
        try
        {
            var seen = Arm(ui, w, 2, path);

            ClickSave(ui, w);

            Assert.Equal(1, seen.ChoiceAsked);
            Assert.Equal(1, seen.PathAsked);
            Assert.Equal(1, seen.Applied);
            Assert.True(seen.FileExistedOnApply, "Apply ran before the file was written.");
            Assert.True(AtSavedPoint(ui, doc));
            Assert.Equal(SavedText(ui, w, path), StatusText(ui, w));
            AssertSameTheme(doc.Model, LoadFile(path));
        }
        finally { Cleanup(ui, opener, dir); }
    }

    [Fact]
    public void E24_Second_Save_Is_ByteIdentical()
    {
        var dir = EditorE2EKit.TempDir();
        var path = Path.Combine(dir, "e24.otheme");
        var sub = Path.Combine(dir, "sub");
        Directory.CreateDirectory(sub);
        var copy = Path.Combine(sub, "e24.otheme");
        using var ui = new UiSession();
        var (w, opener) = OpenUnsaved(ui, Fixture());
        Window? reopened = null;
        try
        {
            var seen = Arm(ui, w, 1, path);
            ClickSave(ui, w);
            var first = File.ReadAllBytes(path);
            Assert.NotEmpty(first);

            ClickSave(ui, w);
            Assert.Equal(2, seen.ChoiceAsked);
            Assert.Equal(1, seen.PathAsked); // the second Save reuses the file
            Assert.Equal(first, File.ReadAllBytes(path));

            // A19 at window level: save, reopen, save again.
            var (w2, _) = EditorE2EKit.ReopenAndLoad(ui, path);
            reopened = w2;
            EditorE2EKit.SaveTo(ui, w2, copy);
            Assert.Equal(first, File.ReadAllBytes(copy));
        }
        finally { Cleanup(ui, opener, dir, reopened); }
    }

    [Fact]
    public void E24_Save_Reopen_Window_Png()
    {
        var dir = EditorE2EKit.TempDir();
        var path = Path.Combine(dir, "e24.otheme");
        using var ui = new UiSession();
        var (w, opener) = OpenUnsaved(ui, Fixture());
        Window? reopened = null;
        try
        {
            Arm(ui, w, 1, path);
            ClickSave(ui, w);
            var before = Capture(ui, w, "e24-saved");

            var (w2, _) = EditorE2EKit.ReopenAndLoad(ui, path);
            reopened = w2;
            var after = Capture(ui, w2, "e24-reopened");

            Assert.True(before.Distinct().Count() > 1, "Canvas is a flat colour.");
            Assert.Equal(before, after);
        }
        finally { Cleanup(ui, opener, dir, reopened); }
    }

    // Writes <name>-window.png and <name>-canvas.png; returns the canvas pixels.
    private static uint[] Capture(UiSession ui, Window w, string name)
    {
        var dir = EditorE2EKit.EvidenceDir("E24");
        ui.Invoke(() => { Drain(w); return true; });
        var window = EditorE2EKit.CaptureWindowPng(ui, w, Path.Combine(dir, name + "-window.png"));
        Assert.True(new FileInfo(window).Length > 0);
        return ui.Invoke(() =>
        {
            var src = (BitmapSource)Find<Image>(w, "Edt.Canvas").Source;
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            using (var fs = File.Create(Path.Combine(dir, name + "-canvas.png"))) enc.Save(fs);
            var px = new uint[src.PixelWidth * src.PixelHeight];
            src.CopyPixels(px, src.PixelWidth * 4, 0);
            return px;
        });
    }

    // The original save refuses an empty list (docs/audits/R4c-behaviour.md A-132; UD R4c Q1 "orig checks").
    // Old Theme Studio saved a colour-only theme; ours follows the original.
    [Fact]
    public void E24_Save_Empty_Theme_Refused()
    {
        var dir = EditorE2EKit.TempDir();
        var path = Path.Combine(dir, "e24.otheme");
        using var ui = new UiSession();
        var doc = Fixture(withElements: false);
        var (w, opener) = OpenUnsaved(ui, doc);
        try
        {
            var seen = Arm(ui, w, 2, path);
            var saved = AtSavedPoint(ui, doc);

            ClickSave(ui, w);

            Assert.Equal(1, seen.ChoiceAsked);
            Assert.Equal(new[] { "edt.msg.save.empty" }, seen.Messages);
            Assert.Equal(1, seen.Notices);
            Assert.Equal(0, seen.PathAsked);
            Assert.Equal(0, seen.Applied);
            Assert.False(File.Exists(path));
            Assert.Equal(saved, AtSavedPoint(ui, doc));
        }
        finally { Cleanup(ui, opener, dir); }
    }
}
