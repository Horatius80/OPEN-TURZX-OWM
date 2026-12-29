// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T536 (S50 E26): File > Open through the real EditorWindow replaces the editor in place.
// OLD behaviour: ThemeStudio MainViewModel.cs:236 Open, :245 OpenPath (status "opened <file>, <count>",
// window title starts with the file name, a bad file only produces a message).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E26OpenReplaceE2ETests
{
    private const string OpenButton = "Edt.Import";
    private const string Stem = "e26-fixture";

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E26"), name);
    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static FrameworkElement? FindLogical(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindLogical(child, id) is { } hit) return hit;
        return null;
    }

    private sealed class Rig : IDisposable
    {
        public readonly UiSession Ui = new();
        public readonly string Dir = EditorE2EKit.TempDir();
        public readonly EditorWindowOpener Opener;
        public readonly EditorWindow Old;
        public readonly EditorDocument OldDoc;
        public int Pickers;
        public int Prompts;

        public Rig()
        {
            (Old, Opener) = EditorE2EKit.OpenEditor(Ui);
            OldDoc = Ui.Invoke(() => Old.Document!);
        }

        // Invokes File > Open on the old window; the picker returns path (null = cancelled).
        public void Open(string? path) => Ui.Invoke(() =>
        {
            Old.ShowNoticeOverride = _ => { };
            // The real picker is modal and pumps messages, so the refresh queued by the toolbar click (OnToolbarClick)
            // runs before the old window closes; the seam must pump too, else that refresh hits a closed window.
            Old.OpenPathOverride = () => { Pickers++; Drain(Old); return path; };
            Old.UnsavedChoiceOverride = () => { Prompts++; return 2; };
            var button = (UIElement)(FindLogical(Old, OpenButton) ?? throw new InvalidOperationException(OpenButton));
            ((IInvokeProvider)UIElementAutomationPeer.CreatePeerForElement(button)!.GetPattern(PatternInterface.Invoke)!).Invoke();
            Drain(Old);
            return true;
        });

        public EditorWindow WaitReplaced()
        {
            var end = DateTime.UtcNow.AddSeconds(5);
            bool Done() => Ui.Invoke(() => Opener.Windows.Count == 1 && !ReferenceEquals(Opener.Windows[0], Old));
            while (DateTime.UtcNow < end && !Done()) Thread.Sleep(50);
            Assert.True(Done(), $"no replacement window; windows={Ui.Invoke(() => Opener.Windows.Count)}, old status='{Status(Ui, Old)}'");
            return Ui.Invoke(() =>
            {
                var w = Opener.Windows[0];
                w.ShowNoticeOverride = _ => { };
                Drain(w);
                return w;
            });
        }

        public void AssertUntouched()
        {
            Thread.Sleep(800);
            Ui.Invoke(() =>
            {
                Assert.Same(Old, Assert.Single(Opener.Windows));
                Assert.True(Old.IsLoaded);
                Assert.Same(OldDoc, Old.Document);
                return true;
            });
        }

        public void Dispose()
        {
            EditorE2EKit.CloseAll(Ui, Opener);
            Ui.Dispose();
            try { Directory.Delete(Dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    private static string Status(UiSession ui, EditorWindow w) => ui.Invoke(() => w.StatusStrip.MessageText.Text);

    private static string Text(UiSession ui, EditorWindow w, string key) => ui.Invoke(() => EditorE2EKit.Vm(w).Lookup!(key));

    private static string Describe(OpenElement e) =>
        $"{e.Kind}|{e.X}|{e.Y}|{e.GetType().GetProperty("Width")?.GetValue(e)}|{e.GetType().GetProperty("Height")?.GetValue(e)}";

    private static string[] Elements(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => w.Document!.Model.Elements.Select(Describe).ToArray());

    // A .turtheme with a text and a bound data element, built by the product editor and converter.
    private static string TurFixture(Rig r)
    {
        var (w, opener) = EditorE2EKit.OpenEditor(r.Ui);
        var otheme = Path.Combine(r.Dir, "source.otheme");
        try
        {
            r.Ui.Invoke(() =>
            {
                w.ShowNoticeOverride = _ => { };
                var vm = EditorE2EKit.Vm(w);
                vm.MenuCommands["Add.Text"]!.Execute(null);
                vm.MenuCommands["Add.Data"]!.Execute(null);
                Drain(w);
                var model = w.Document!.Model;
                model.Name = Stem;
                model.Background = "#FF123456";
                model.Elements[0].X = 20; model.Elements[0].Y = 30;
                model.Elements[1].X = 140; model.Elements[1].Y = 110;
                return true;
            });
            EditorE2EKit.SaveTo(r.Ui, w, otheme);
        }
        finally { EditorE2EKit.CloseAll(r.Ui, opener); }

        var converted = ThemeConverter.Convert(File.ReadAllBytes(otheme), ConvertDirection.OtToTur, new ConvertOptions { InputDirectory = r.Dir });
        Assert.NotNull(converted.OutputBytes);
        var tur = Path.Combine(r.Dir, Stem + ".turtheme");
        File.WriteAllBytes(tur, converted.OutputBytes!);
        return tur;
    }

    // What the file holds, read independently of any window.
    private static string[] InFile(string tur)
    {
        var result = new ImportService(new DiskEditorFileSystem(), new SystemEditorClock()).Import(tur);
        Assert.NotNull(result.Document);
        return result.Document!.Model.Elements.Select(Describe).ToArray();
    }

    [Fact]
    public void E26_Open_ReplacesInPlace_ElementsKindsRects_MatchFile_StatusOpened()
    {
        using var r = new Rig();
        var tur = TurFixture(r);
        var expected = InFile(tur);
        Assert.Equal(2, expected.Length);
        EditorE2EKit.CaptureWindowPng(r.Ui, r.Old, Shot("e26-before-window.png"));

        r.Open(tur);
        var fresh = r.WaitReplaced();

        Assert.Equal(1, r.Pickers);
        Assert.Equal(0, r.Prompts); // clean document: no unsaved prompt
        Assert.False(r.Ui.Invoke(() => r.Old.IsLoaded));
        Assert.NotSame(r.OldDoc, r.Ui.Invoke(() => fresh.Document));
        Assert.Equal(expected, Elements(r.Ui, fresh));
        Assert.Equal(Text(r.Ui, fresh, "edt.msg.opened").Replace("{file}", Stem).Replace("{count}", "2"), Status(r.Ui, fresh));
        EditorE2EKit.CaptureWindowPng(r.Ui, fresh, Shot("e26-after-window.png"));
        EditorE2EKit.CapturePng(r.Ui, r.Ui.Invoke(() => EditorE2EKit.FindById(fresh, "Edt.Canvas")!), Shot("e26-after-canvas.png"));
    }

    [Fact]
    public void E26_Open_DirtyDocument_Proceed_AsksOnce_And_Replaces()
    {
        using var r = new Rig();
        var tur = TurFixture(r);
        r.Ui.Invoke(() => { EditorE2EKit.Vm(r.Old).MenuCommands["Add.Text"]!.Execute(null); Drain(r.Old); return true; });

        r.Open(tur);
        var fresh = r.WaitReplaced();

        Assert.Equal(1, r.Prompts);
        Assert.Equal(InFile(tur), Elements(r.Ui, fresh));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void E26_Open_BadOrMissingFile_ShowsOpenFail_OldWindowStays(bool exists)
    {
        using var r = new Rig();
        var bad = Path.Combine(r.Dir, "bad.turtheme");
        if (exists) File.WriteAllBytes(bad, new byte[] { 1, 2, 3, 4 });

        r.Open(bad);

        r.AssertUntouched();
        Assert.Equal(1, r.Pickers);
        Assert.Equal(0, r.Prompts);
        Assert.Equal(Text(r.Ui, r.Old, "edt.msg.openfail").Replace("{file}", "bad.turtheme"), Status(r.Ui, r.Old));
        EditorE2EKit.CaptureWindowPng(r.Ui, r.Old, Shot($"e26-openfail-{(exists ? "bad" : "missing")}-window.png"));
    }

    [Fact]
    public void E26_Open_PickerCancel_NothingChanges()
    {
        using var r = new Rig();
        r.Ui.Invoke(() => { EditorE2EKit.Vm(r.Old).MenuCommands["Add.Text"]!.Execute(null); Drain(r.Old); return true; });
        var before = Elements(r.Ui, r.Old);
        var status = Status(r.Ui, r.Old);

        r.Open(null);

        r.AssertUntouched();
        Assert.Equal(1, r.Pickers);
        Assert.Equal(0, r.Prompts);
        Assert.Equal(before, Elements(r.Ui, r.Old));
        Assert.Equal(status, Status(r.Ui, r.Old));
    }

    [Fact]
    public void E26_Open_Save_Reopen_FreshWindow_Equals_Opened() => OpenSaveReopen(setBackground: false);

    // T751 workaround ("Set the background"): covers the save -> reopen compare until the defect is fixed.
    [Fact]
    public void E26_Open_SetBackground_Save_Reopen_FreshWindow_Equals_Opened() => OpenSaveReopen(setBackground: true);

    private static void OpenSaveReopen(bool setBackground)
    {
        using var r = new Rig();
        var tur = TurFixture(r);
        r.Open(tur);
        var fresh = r.WaitReplaced();
        var opened = Elements(r.Ui, fresh);
        if (setBackground) r.Ui.Invoke(() => { fresh.Document!.Model.Background = "#FF123456"; return true; });
        var saved = Path.Combine(r.Dir, "saved.otheme");

        var blocked = r.Ui.Invoke(() => $"check={EditorE2EKit.Vm(fresh).ValidateSave()}, name='{fresh.Document!.Model.Name}', background='{fresh.Document.Model.Background}'");
        Assert.True(blocked.StartsWith("check=,", StringComparison.Ordinal), "opened theme cannot be saved: " + blocked);
        EditorE2EKit.SaveTo(r.Ui, fresh, saved);

        var (reopened, doc) = EditorE2EKit.ReopenAndLoad(r.Ui, saved);
        try
        {
            Assert.NotSame(fresh, reopened);
            Assert.Equal(opened, r.Ui.Invoke(() => doc.Model.Elements.Select(Describe).ToArray()));
            Assert.Equal("#FF123456", r.Ui.Invoke(() => doc.Model.Background));
            EditorE2EKit.CaptureWindowPng(r.Ui, reopened, Shot("e26-reopened-window.png"));
        }
        finally { EditorE2EKit.CloseAll(r.Ui, null, reopened); }
    }

    [Fact]
    public void E26_Open_Title_Names_Opened_Theme()
    {
        using var r = new Rig();
        var tur = TurFixture(r);

        r.Open(tur);
        var fresh = r.WaitReplaced();

        Assert.Contains(Stem, r.Ui.Invoke(() => fresh.Title));
    }

    [Fact]
    public void E26_Open_Saved_Otheme_ReplacesInPlace()
    {
        using var r = new Rig();
        TurFixture(r);
        var saved = Path.Combine(r.Dir, "source.otheme"); // written by File.SaveAs inside TurFixture
        string[] expected;
        using (var fs = File.OpenRead(saved)) expected = OpenThemeLoader.Load(fs).Elements.Select(Describe).ToArray();

        r.Open(saved);
        var fresh = r.WaitReplaced();

        Assert.Equal(expected, Elements(r.Ui, fresh));
    }
}
