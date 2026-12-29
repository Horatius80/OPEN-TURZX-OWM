// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor.E2E;

// T540 (S50 E30): unsaved prompt on close, window close paths, autosave recovery through the real EditorWindow.
// OLD behaviour: ThemeStudio MainWindow.xaml.cs Closing -> MainViewModel.ConfirmUnsaved (Save / Discard / Cancel).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E30UnsavedCloseE2ETests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
    private const string RecoveryDir = @"C:\t540-memory\recovery"; // in-memory only

    private sealed class MemFs : IEditorFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Exists(string path) => Files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void Replace(string sourcePath, string destinationPath)
        {
            Files[destinationPath] = Files[sourcePath];
            Files.Remove(sourcePath);
        }
        public void Delete(string path) => Files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) =>
            Files.Keys.Where(k => string.Equals(Path.GetDirectoryName(k), folder, StringComparison.OrdinalIgnoreCase)
                && k.EndsWith(searchPattern.TrimStart('*'), StringComparison.OrdinalIgnoreCase)).ToList();
        public void CreateDirectory(string path) { }
    }

    private sealed class AdvancingClock : IEditorClock
    {
        private DateTimeOffset _now = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow { get { _now = _now.AddSeconds(61); return _now; } }
    }

    private sealed class Probe
    {
        public int Prompts;
        public int Choice;
        public int Closed;
        public int Notices;
        public MemFs Fs = new();
    }

    private sealed record Ctx(UiSession Ui, EditorWindow W, Probe P, string Dir);

    private static void Drain(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Guard(UiSession ui, EditorWindow w, Probe p) => ui.Invoke(() =>
    {
        // Seams and in-memory autosave are installed before any dirty edit, save or close.
        w.ShowNoticeOverride = _ => p.Notices++;
        w.SaveChoiceOverride = () => 0;
        w.UnsavedChoiceOverride = () => { p.Prompts++; return p.Choice; };
        typeof(EditorWindow).GetField("_autosave", NP)!.SetValue(w, new AutosaveService(p.Fs, new AdvancingClock(), RecoveryDir));
        typeof(EditorWindow).GetMethod("RefreshAll", NP)!.Invoke(w, null);
        w.Closed += (_, _) => p.Closed++;
        return true;
    });

    // A never-saved document (ThemePath empty). The kit's OpenEditor passes a theme key, which would count as saved.
    private static (EditorWindow W, EditorWindowOpener Opener) OpenUnsaved(UiSession ui)
    {
        var doc = new EditorDocument(
            new OpenThemeDocument { Name = "E2E", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new AdvancingClock());
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenDocument(doc); return true; });
        return (ui.Invoke(() => opener.Windows.ToList().Last()), opener);
    }

    private static void WithEditor(Action<Ctx> body)
    {
        using var ui = new UiSession();
        var (w, opener) = OpenUnsaved(ui);
        var dir = EditorE2EKit.TempDir();
        var p = new Probe();
        try
        {
            Guard(ui, w, p);
            Assert.Equal(string.Empty, ui.Invoke(() => EditorE2EKit.Vm(w).ThemePath));
            body(new Ctx(ui, w, p, dir));
        }
        finally
        {
            p.Choice = 2;
            EditorE2EKit.CloseAll(ui, opener, w);
            try { Directory.Delete(dir, true); } catch (IOException) { /* temp cleanup only */ }
        }
    }

    private static void Menu(Ctx c, string command) => c.Ui.Invoke(() =>
    {
        EditorE2EKit.Vm(c.W).MenuCommands[command]!.Execute(null);
        Drain(c.W);
        return true;
    });

    private static void MakeContent(Ctx c)
    {
        Menu(c, "Background.Transparent");
        Menu(c, "Add.Text");
    }

    private static void CloseViaX(UiSession ui, Window w) => ui.Invoke(() =>
    {
        w.Close(); // what X / Alt+F4 does
        Drain(w);
        return true;
    });

    private static void ForceClose(Ctx c) => c.Ui.Invoke(() => { c.W.ForceClose(); Drain(c.W); return true; });

    private static bool Dirty(UiSession ui, EditorWindow w) => ui.Invoke(() => EditorE2EKit.Vm(w).IsDirty);
    private static int UndoDepth(Ctx c) => c.Ui.Invoke(() => c.W.Document!.History.UndoDepth);
    private static bool Visible(Ctx c) => c.Ui.Invoke(() => c.W.IsVisible);

    private static string StateLabel(Ctx c) => c.Ui.Invoke(() =>
    {
        Drain(c.W);
        return ((TextBlock)EditorE2EKit.FindById(c.W, "Edt.State")!).Text;
    });

    private static bool RecoverEnabled(UiSession ui, EditorWindow w) => ui.Invoke(() =>
    {
        Drain(w);
        return EditorE2EKit.FindById(w, "Edt.Recover")!.IsEnabled;
    });

    // Raw is the loader's source JSON, not edited state: compare the typed model properties only.
    private static string Typed(object element)
    {
        var node = JsonSerializer.SerializeToNode(element, element.GetType())!.AsObject();
        Assert.True(node.Remove("Raw"), "element has no Raw property");
        return element.GetType().Name + node.ToJsonString();
    }

    private static string Snapshot(EditorDocument d) =>
        $"{d.Model.Background}|{d.Model.Canvas.Width}x{d.Model.Canvas.Height}\n" + string.Join("\n", d.Model.Elements.Select(Typed));

    private static string Snapshot(Ctx c) => c.Ui.Invoke(() => Snapshot(c.W.Document!));

    private static void Capture(UiSession ui, EditorWindow w, string tag)
    {
        ui.Invoke(() => { Drain(w); return true; });
        var dir = EditorE2EKit.EvidenceDir("E30");
        var win = EditorE2EKit.CaptureWindowPng(ui, w, Path.Combine(dir, $"e30-{tag}-window.png"));
        var canvas = EditorE2EKit.CapturePng(ui, ui.Invoke(() => EditorE2EKit.FindById(w, "Edt.Canvas"))!, Path.Combine(dir, $"e30-{tag}-canvas.png"));
        Assert.True(new FileInfo(win).Length > 0 && new FileInfo(canvas).Length > 0, "empty PNG evidence");
    }

    private static string SaveOnCloseRoundTrip(Ctx c, string file, bool alreadySaved)
    {
        var path = Path.Combine(c.Dir, file);
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => path; return true; });
        var expected = Snapshot(c);
        if (!alreadySaved) Assert.False(File.Exists(path));
        var before = alreadySaved ? File.ReadAllText(path) : null;
        c.P.Choice = 1;
        CloseViaX(c.Ui, c.W);
        Assert.Equal(1, c.P.Prompts);
        Assert.Equal(1, c.P.Closed);
        Assert.Equal(0, c.P.Notices);
        Assert.True(File.Exists(path), "Save on close did not write " + path);
        if (before is not null) Assert.NotEqual(before, File.ReadAllText(path));

        var (again, doc) = EditorE2EKit.ReopenAndLoad(c.Ui, path);
        var p2 = new Probe();
        try
        {
            Guard(c.Ui, again, p2);
            Assert.Equal(expected, c.Ui.Invoke(() => Snapshot(doc)));
            Assert.False(Dirty(c.Ui, again));
            Capture(c.Ui, again, "reopened-" + Path.GetFileNameWithoutExtension(file));
            CloseViaX(c.Ui, again);
            Assert.Equal(0, p2.Prompts);
            Assert.Equal(1, p2.Closed);
        }
        finally
        {
            p2.Choice = 2;
            EditorE2EKit.CloseAll(c.Ui, null, again);
        }
        return path;
    }

    [Fact]
    public void Save_OnClose_NeverSavedTheme_WritesFileThenCloses_AndReopensEqual() => WithEditor(c =>
    {
        MakeContent(c);
        Assert.True(Dirty(c.Ui, c.W));
        Capture(c.Ui, c.W, "dirty");
        SaveOnCloseRoundTrip(c, "first.otheme", alreadySaved: false);
    });

    [Fact]
    public void Save_OnClose_SavedThenEdited_UpdatesFile_AndStateLabelFollowsDirty() => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "again.otheme");
        var dirtyText = StateLabel(c);
        EditorE2EKit.SaveTo(c.Ui, c.W, path);
        Assert.False(Dirty(c.Ui, c.W));
        var cleanText = StateLabel(c);
        Assert.NotEqual(dirtyText, cleanText);
        Capture(c.Ui, c.W, "saved");
        Menu(c, "Add.Text");
        Assert.True(Dirty(c.Ui, c.W));
        Assert.Equal(dirtyText, StateLabel(c));
        SaveOnCloseRoundTrip(c, "again.otheme", alreadySaved: true);
    });

    [Fact]
    public void Discard_ClosesWithoutWriting_ExactlyOnePrompt() => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "kept.otheme");
        EditorE2EKit.SaveTo(c.Ui, c.W, path);
        var before = File.ReadAllBytes(path);
        Menu(c, "Add.Text");
        c.P.Choice = 2;
        CloseViaX(c.Ui, c.W);
        Assert.Equal(1, c.P.Prompts);
        Assert.Equal(1, c.P.Closed);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(c.Dir, "*.otheme"));
    });

    [Fact]
    public void Cancel_KeepsWindowDirtyAndUndo_PromptsAgain_ThenDiscardCloses() => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "never.otheme");
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => path; return true; });
        var depth = UndoDepth(c);
        var model = Snapshot(c);
        Assert.True(depth > 0);
        c.P.Choice = 0;
        CloseViaX(c.Ui, c.W);
        Assert.Equal((1, 0), (c.P.Prompts, c.P.Closed));
        Assert.True(Visible(c));
        Assert.True(Dirty(c.Ui, c.W));
        Assert.Equal(depth, UndoDepth(c));
        Assert.Equal(model, Snapshot(c));
        CloseViaX(c.Ui, c.W);
        Assert.Equal((2, 0), (c.P.Prompts, c.P.Closed));
        c.P.Choice = 2;
        CloseViaX(c.Ui, c.W);
        Assert.Equal((3, 1), (c.P.Prompts, c.P.Closed));
        Assert.False(File.Exists(path));
    });

    [Fact]
    public void Save_OnClose_UnwritablePath_WindowStaysOpenAndDirty() => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "blocked.otheme");
        Directory.CreateDirectory(path); // a directory occupies the file name
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => path; return true; });
        c.P.Choice = 1;
        CloseViaX(c.Ui, c.W);
        Assert.Equal((1, 0), (c.P.Prompts, c.P.Closed));
        Assert.True(Visible(c));
        Assert.True(Dirty(c.Ui, c.W));
        Assert.False(File.Exists(path));
    });

    [Fact]
    public void Save_OnClose_ThemeWithoutElements_Refused_WithNotice() => WithEditor(c =>
    {
        Menu(c, "Background.Transparent");
        Assert.True(Dirty(c.Ui, c.W));
        var path = Path.Combine(c.Dir, "empty.otheme");
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => path; return true; });
        c.P.Choice = 1;
        CloseViaX(c.Ui, c.W);
        Assert.Equal((1, 0), (c.P.Prompts, c.P.Closed));
        Assert.Equal(1, c.P.Notices);
        Assert.True(Visible(c));
        Assert.True(Dirty(c.Ui, c.W));
        Assert.False(File.Exists(path));
    });

    [Fact]
    public void CleanWindow_ClosesWithoutPrompt_AndWritesNoRecovery() => WithEditor(c =>
    {
        Assert.False(Dirty(c.Ui, c.W));
        CloseViaX(c.Ui, c.W);
        Assert.Equal((0, 1), (c.P.Prompts, c.P.Closed));
        Assert.Empty(c.P.Fs.Files);
    });

    [Fact]
    public void ForceClose_Clean_NoPromptNoRecovery() => WithEditor(c =>
    {
        ForceClose(c);
        Assert.Equal((0, 1), (c.P.Prompts, c.P.Closed));
        Assert.Empty(c.P.Fs.Files);
    });

    [Fact]
    public void ForceClose_Dirty_WritesOneSnapshot_AndRecoverRestoresIt() => WithEditor(c =>
    {
        Assert.False(RecoverEnabled(c.Ui, c.W));
        MakeContent(c);
        var expected = Snapshot(c);
        Capture(c.Ui, c.W, "forceclose-dirty");
        ForceClose(c);
        Assert.Equal((0, 1), (c.P.Prompts, c.P.Closed));
        var file = Assert.Single(c.P.Fs.Files.Keys);
        Assert.EndsWith(".otheme", file);

        var (next, opener) = OpenUnsaved(c.Ui);
        var p2 = new Probe { Fs = c.P.Fs };
        EditorDocument? recovered = null;
        try
        {
            Guard(c.Ui, next, p2);
            c.Ui.Invoke(() => { next.DocumentRequested = (d, _) => recovered = d; return true; });
            Assert.True(RecoverEnabled(c.Ui, next));
            EditorE2EKit.Invoke(c.Ui, next, "Edt.Recover");
            Assert.NotNull(recovered);
            Assert.Equal(expected, c.Ui.Invoke(() => Snapshot(recovered!)));
        }
        finally
        {
            p2.Choice = 2;
            EditorE2EKit.CloseAll(c.Ui, opener, next);
        }
    });

    private static AutosaveService Autosave(EditorWindow w) =>
        (AutosaveService)typeof(EditorWindow).GetField("_autosave", NP)!.GetValue(w)!;

    private static string Key(EditorWindow w) => (string)typeof(EditorWindow).GetField("_recoveryKey", NP)!.GetValue(w)!;

    // Two copies for the window's own key and one for an unrelated key.
    private static void SeedCopies(Ctx c) => c.Ui.Invoke(() =>
    {
        var service = Autosave(c.W);
        Assert.True(service.Tick(Key(c.W), c.W.Document!, true, force: true));
        Assert.True(service.Tick(Key(c.W), c.W.Document!, true, force: true));
        Assert.True(service.Tick("other", c.W.Document!, true, force: true));
        return true;
    });

    private static int Copies(Ctx c, string? key = null) =>
        c.Ui.Invoke(() => Autosave(c.W).RecoveryFiles(key ?? Key(c.W)).Count);

    [Fact]
    public void T1005_Discard_RemovesEveryCopyOfThisKeyOnly() => WithEditor(c =>
    {
        MakeContent(c);
        SeedCopies(c);
        Assert.Equal(2, Copies(c));
        c.P.Choice = 2;
        CloseViaX(c.Ui, c.W);
        Assert.Equal((1, 1), (c.P.Prompts, c.P.Closed));
        Assert.Equal(0, Copies(c));
        Assert.Equal(1, Copies(c, "other"));
    });

    [Fact]
    public void T1005_CancelAndCancelledSave_KeepTheCopies() => WithEditor(c =>
    {
        MakeContent(c);
        SeedCopies(c);
        c.P.Choice = 0;
        CloseViaX(c.Ui, c.W);
        Assert.Equal(2, Copies(c));
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => null; return true; });
        c.P.Choice = 1;
        CloseViaX(c.Ui, c.W);
        Assert.Equal((2, 0), (c.P.Prompts, c.P.Closed));
        Assert.True(Dirty(c.Ui, c.W));
        Assert.Equal(2, Copies(c));
    });

    [Fact]
    public void T1005_Recover_RemovesOnlyTheRestoredCopy_AndTheDocumentIsDirty() => WithEditor(c =>
    {
        MakeContent(c);
        SeedCopies(c);
        c.P.Choice = 2; // T1003: recovery replaces the only editor, so it asks first (discard)
        EditorDocument? recovered = null;
        var (source, before) = c.Ui.Invoke(() =>
        {
            c.W.DocumentRequested = (d, _) => recovered = d;
            typeof(EditorWindow).GetMethod("RefreshAll", NP)!.Invoke(c.W, null);
            return (Autosave(c.W).ListRecovery()[^1].Path, c.P.Fs.Files.Count);
        });
        EditorE2EKit.Invoke(c.Ui, c.W, "Edt.Recover");
        Assert.NotNull(recovered);
        Assert.False(c.Ui.Invoke(() => recovered!.History.IsAtSavedPoint));
        Assert.False(c.P.Fs.Files.ContainsKey(source));
        Assert.Equal(before - 1, c.P.Fs.Files.Count);
        Assert.True(RecoverEnabled(c.Ui, c.W));
    });

    [Fact]
    public void T1005_Recover_CorruptCopy_IsKept_AndNothingOpens() => WithEditor(c =>
    {
        MakeContent(c);
        SeedCopies(c);
        var opened = 0;
        var source = c.Ui.Invoke(() =>
        {
            c.W.DocumentRequested = (_, _) => opened++;
            typeof(EditorWindow).GetMethod("RefreshAll", NP)!.Invoke(c.W, null);
            return Autosave(c.W).ListRecovery()[^1].Path;
        });
        c.P.Fs.Files[source] = "not a theme"u8.ToArray();
        EditorE2EKit.Invoke(c.Ui, c.W, "Edt.Recover");
        Assert.Equal(0, opened);
        Assert.True(c.P.Fs.Files.ContainsKey(source));
        Assert.Equal(3, c.P.Fs.Files.Count);
        var message = c.Ui.Invoke(() =>
            ((TextBlock)((FrameworkElement)c.W.FindName("StatusStrip")).FindName("MessageText")).Text);
        Assert.Contains(Path.GetFileName(source), message);
    });

    private static readonly Type? UnsavedDialog =
        typeof(EditorWindow).Assembly.GetType("OpenTurzx.App.Editor.Dialogs.UnsavedPromptDialog");
    private static Action<Window>? s_dialogAction;
    private static int s_dialogShown;
    private static bool s_hooked;

    private static void Hook()
    {
        if (s_hooked) return;
        s_hooked = true;
        EventManager.RegisterClassHandler(UnsavedDialog!, FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            var act = s_dialogAction; // null outside this class
            if (act is null) return;
            s_dialogShown++;
            var d = (Window)s;
            d.Dispatcher.BeginInvoke(new Action(() => act(d)), DispatcherPriority.Background);
        }));
    }

    // T1004: one test per answer through the seam: 0 stay, 1 save, 2 close without changes, 3 save and apply.
    [Theory]
    [InlineData(0, false, false, 0)]
    [InlineData(1, true, true, 0)]
    [InlineData(2, true, false, 0)]
    [InlineData(3, true, true, 1)]
    public void Answer_HasItsOwnResult(int choice, bool closes, bool writes, int applies) => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "answer.otheme");
        var applied = 0;
        var savedBeforeApply = false;
        var openAtApply = false;
        c.Ui.Invoke(() =>
        {
            c.W.SavePathOverride = () => path;
            c.W.ApplyTheme = () => { applied++; savedBeforeApply = File.Exists(path); openAtApply = c.P.Closed == 0; return null; };
            return true;
        });
        var undo = UndoDepth(c);
        c.P.Choice = choice;
        CloseViaX(c.Ui, c.W);
        Assert.Equal(1, c.P.Prompts);
        Assert.Equal(closes ? 1 : 0, c.P.Closed);
        Assert.Equal(writes, File.Exists(path));
        Assert.Equal(applies, applied);
        if (applies == 1) Assert.True(savedBeforeApply && openAtApply, "order must be save, apply, close");
        if (!closes)
        {
            Assert.True(Dirty(c.Ui, c.W));
            Assert.Equal(undo, UndoDepth(c));
        }
    });

    // T1004: a cancelled file picker or a failed write keeps the editor open and applies nothing.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SaveAndApply_CancelledOrFailedSave_StaysOpen(bool cancelled) => WithEditor(c =>
    {
        MakeContent(c);
        var applied = 0;
        var picks = 0;
        c.Ui.Invoke(() =>
        {
            c.W.SavePathOverride = () => { picks++; return cancelled ? null : c.Dir; }; // a folder cannot be written as a file
            c.W.ApplyTheme = () => { applied++; return null; };
            return true;
        });
        c.P.Choice = 3;
        CloseViaX(c.Ui, c.W);
        Assert.Equal(1, picks);
        Assert.Equal(0, applied);
        Assert.Equal(0, c.P.Closed);
        Assert.True(Visible(c));
        Assert.True(Dirty(c.Ui, c.W));
    });

    [Fact]
    public void SaveAndApply_WithoutApplyTarget_SavesAndCloses() => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "noapply.otheme");
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => path; c.W.ApplyTheme = null; return true; });
        c.P.Choice = 3;
        CloseViaX(c.Ui, c.W);
        Assert.True(File.Exists(path));
        Assert.Equal(1, c.P.Closed);
    });

    // T1082: the theme is saved but the apply fails: the editor stays open.
    [Fact]
    public void SaveAndApply_ApplyError_StaysOpenWithThemeSaved() => WithEditor(c =>
    {
        MakeContent(c);
        var path = Path.Combine(c.Dir, "applyerror.otheme");
        var applied = 0;
        c.Ui.Invoke(() => { c.W.SavePathOverride = () => path; c.W.ApplyTheme = () => { applied++; return "apply failed"; }; return true; });
        c.P.Choice = 3;
        CloseViaX(c.Ui, c.W);
        Assert.Equal(1, applied);
        Assert.True(File.Exists(path));
        Assert.Equal(0, c.P.Closed);
        Assert.True(Visible(c));
    });

    // button: null = X on the dialog (same as Stay).
    [Theory]
    [InlineData("Edt.Dlg.Unsaved.Apply", true, true, 1)]
    [InlineData("Edt.Dlg.Unsaved.Save", true, true, 0)]
    [InlineData("Edt.Dlg.Unsaved.Discard", true, false, 0)]
    [InlineData("Edt.Dlg.Unsaved.Stay", false, false, 0)]
    [InlineData(null, false, false, 0)]
    public void RealDialog_Buttons(string? button, bool closes, bool writes, int applies)
    {
        Assert.NotNull(UnsavedDialog);
        Hook();
        var previous = UiSession.KeepRealUnsavedPrompt;
        UiSession.KeepRealUnsavedPrompt = () => s_dialogAction is not null || previous();
        s_dialogShown = 0;
        var found = true;
        s_dialogAction = d =>
        {
            if (button is null) { d.Close(); return; }
            if (EditorE2EKit.FindById(d, button) is not Button b) { found = false; d.Close(); return; }
            b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, b));
        };
        try
        {
            WithEditor(c =>
            {
                MakeContent(c);
                var path = Path.Combine(c.Dir, "dialog.otheme");
                var applied = 0;
                c.Ui.Invoke(() =>
                {
                    c.W.ApplyTheme = () => { applied++; return null; };
                    c.W.SavePathOverride = () => path;
                    c.W.UnsavedChoiceOverride = null; // the real dialog
                    return true;
                });
                try
                {
                    CloseViaX(c.Ui, c.W);
                    Assert.True(found, "dialog button not found: " + button);
                    Assert.Equal(1, s_dialogShown);
                    Assert.Equal(closes ? 1 : 0, c.P.Closed);
                    Assert.Equal(writes, File.Exists(path));
                    Assert.Equal(applies, applied);
                    if (!closes) Assert.True(Dirty(c.Ui, c.W));
                }
                finally
                {
                    c.Ui.Invoke(() => { c.W.UnsavedChoiceOverride = () => 2; return true; });
                }
            });
        }
        finally
        {
            s_dialogAction = null;
            UiSession.KeepRealUnsavedPrompt = previous;
        }
    }
}
