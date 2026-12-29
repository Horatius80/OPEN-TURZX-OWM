// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T46 RED: File.Open and File.New replace the editor window in place (new window at the same Left/Top/Width/Height/WindowState,
// old window closes without a second prompt). Seams (missing = RED): internal Func<string?>? OpenPathOverride on EditorWindow
// (replaces OpenFileDialog; null result = picker cancelled); reuses UnsavedChoiceOverride (T45b) and NewDialogFactory (T44).
[Collection("Views")]
public class T46OpenNewReplaceInPlaceTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Doc() =>
        new(new OpenThemeDocument { Name = "Test", Background = "#FF000000", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private static string TurFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "t46-" + Guid.NewGuid().ToString("N") + ".turtheme");
        var ring = new TurthemeArchBar
        {
            TypeName = "ArchBar", Enabled = true, AcceptDataList = new List<string>(),
            MData = new TurthemeMData { DataName = "CPULOAD", QueueLen = 0, ShowUnit = false, Content = null, DataQueue = new List<string>() },
            StartPer = 50, TotalAngel = 270, ArchWidth = 11, Diameter = 100, OwnRevert = true, Round = true, TrBack = true,
            FrontAlpha = 0, BackAlpha = 128, UseBlock = true, SplitBlockWidth = 0, SplitBlankWidth = 0, UseGradient = true,
            GradientColor = new TurthemeColor(null, 0xFF00FF00L, 0, 0),
        };
        using var ms = new MemoryStream();
        TurthemeWriter.Write(new TurthemeTheme("Ring", 960, 320, false, 30, new TurthemeItem[] { ring }), ms, "3.1.1.0");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private sealed class Rig : IDisposable
    {
        public UiSession Ui = new();
        public EditorWindowOpener Opener = null!;
        public EditorWindow Old = null!;
        public EditorDocument OldDoc = null!;
        public List<(double L, double T, double W, double H, WindowState S)> Hooked = new();
        public List<WindowState> FilterArgs = new();
        public int[] Prompts = new int[1];
        public int[] Pickers = new int[1];
        public int[] Dialogs = new int[1];
        public string? SavePath;
        private readonly Action _restoreHooks;

        public Rig(bool dirty, int choice, Func<string?>? picker)
        {
            // T861: the static library hooks outlive the test that set them; the rig runs without them and puts them back.
            var (add, save, reload, freeName, preview) = (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName, EditorWindow.PreviewRefresh);
            _restoreHooks = () => (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName, EditorWindow.PreviewRefresh) = (add, save, reload, freeName, preview);
            (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName, EditorWindow.PreviewRefresh) = (null, null, null, null, null);
            Opener = new EditorWindowOpener(() => null, _ => Doc(), () => Doc(), new FakeDialogService()) { CarriedStateFilter = st => { FilterArgs.Add(st); return WindowState.Normal; }, BeforeShow = w => { Hooked.Add((w.Left, w.Top, w.Width, w.Height, w.WindowState)); UiSession.PlaceOffscreen(w); } };
            Ui.Invoke(() =>
            {
                Opener.OpenTheme("Alpha");
                Old = Opener.Windows[0];
                OldDoc = Old.Document!;
                Old.UnsavedChoiceOverride = () => { Prompts[0]++; return choice; };
                if (picker is not null) Seam(Old, "OpenPathOverride").SetValue(Old, (Func<string?>)(() => { Pickers[0]++; return picker(); }));
                SavePath = Path.Combine(Path.GetTempPath(), "t46-save-" + Guid.NewGuid().ToString("N") + ".otheme");
                Seam(Old, "SavePathOverride").SetValue(Old, (Func<string?>)(() => SavePath));
                Old.Left = -31500; Old.Top = -31400; Old.Width = 1111; Old.Height = 833;
                if (dirty)
                {
                    var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", All)!.GetValue(Old)!;
                    vm.MenuCommands["Add.Text"]!.Execute(null);
                }
                return true;
            });
        }

        public static PropertyInfo Seam(EditorWindow w, string name)
        {
            var p = typeof(EditorWindow).GetProperty(name, All);
            Assert.True(p is not null, "seam missing: internal Func<string?>? " + name + " on EditorWindow");
            return p!;
        }

        public void Click(string id)
        {
            Ui.Invoke(() =>
            {
                var b = (Button)Find(Old, id)!;
                ((IInvokeProvider)new ButtonAutomationPeer(b).GetPattern(PatternInterface.Invoke)!).Invoke();
                return true;
            });
        }

        public void WaitReplaced()
        {
            var end = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < end && !Ui.Invoke(() => Opener.Windows.Count == 1 && !ReferenceEquals(Opener.Windows[0], Old))) Thread.Sleep(50);
        }

        public void WaitQuiet() { Thread.Sleep(800); }

        public (int Count, EditorWindow? Only) State() => Ui.Invoke(() => (Opener.Windows.Count, Opener.Windows.Count == 1 ? Opener.Windows[0] : null));
        public void Dispose()
        {
            try { Ui.Invoke(() => { Opener.CloseAll(); return true; }); Ui.Dispose(); if (SavePath is not null && File.Exists(SavePath)) { File.Delete(SavePath); } }
            finally { _restoreHooks(); }
        }
    }

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (Find(c, id) is { } r) return r;
        return null;
    }

    private static void AssertReplaced(Rig r, string because)
    {
        r.WaitReplaced();
        var (count, only) = r.State();
        Assert.True(count == 1 && only is not null && !ReferenceEquals(only, r.Old), because + ": expected exactly one NEW window, got count=" + count);
        Assert.False(ReferenceEquals(r.Ui.Invoke(() => only!.Document), r.OldDoc), "document must differ from the old one");
    }

    private static void AssertUntouched(Rig r)
    {
        r.WaitQuiet();
        var (count, only) = r.State();
        Assert.Equal(1, count);
        Assert.Same(r.Old, only);
        Assert.Same(r.OldDoc, r.Ui.Invoke(() => r.Old.Document));
    }

    // ---- Open ----

    [Fact]
    public void Open_CleanDocument_NoPrompt_ReplacedInPlace()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(false, 2, () => f);
            r.Click("Edt.Import");
            AssertReplaced(r, "Open on clean doc");
            Assert.Equal(0, r.Prompts[0]);
            Assert.Equal(1, r.Pickers[0]);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Open_Dirty_Cancel_KeepsDocument()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(true, 0, () => f);
            r.Click("Edt.Import");
            AssertUntouched(r);
            Assert.Equal(1, r.Prompts[0]);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Open_Dirty_Discard_Replaces_ExactlyOnePrompt()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(true, 2, () => f);
            r.Click("Edt.Import");
            AssertReplaced(r, "Open dirty+Discard");
            r.WaitQuiet();
            Assert.Equal(1, r.Prompts[0]); // old window closes without a second prompt
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Open_Dirty_Save_SavesThenReplaces_ExactlyOnePrompt()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(true, 1, () => f);
            r.Click("Edt.Import");
            AssertReplaced(r, "Open dirty+Save");
            r.WaitQuiet();
            Assert.Equal(1, r.Prompts[0]);
        }
        finally { File.Delete(f); }
    }

    // T861: a library hook left by an earlier test (main window composed, never closed) must not reach the rig's Save.
    [Fact]
    public void Open_Dirty_Save_IgnoresStaleLibraryHook()
    {
        var f = TurFile();
        var previous = EditorWindow.LibrarySave;
        try
        {
            EditorWindow.LibrarySave = (_, _) => "stale hook from an earlier test";
            using var r = new Rig(true, 1, () => f);
            r.Click("Edt.Import");
            AssertReplaced(r, "Open dirty+Save with stale hook");
        }
        finally
        {
            EditorWindow.LibrarySave = previous;
            File.Delete(f);
        }
    }

    [Fact]
    public void Open_PickerCancelled_NothingHappens_NoPrompt()
    {
        using var r = new Rig(true, 2, () => null);
        r.Click("Edt.Import");
        AssertUntouched(r);
        Assert.Equal(1, r.Pickers[0]);
        Assert.Equal(0, r.Prompts[0]);
    }

    [Fact]
    public void Open_CorruptFile_OldWindowStays()
    {
        var f = Path.Combine(Path.GetTempPath(), "t46-bad-" + Guid.NewGuid().ToString("N") + ".turtheme");
        File.WriteAllBytes(f, new byte[] { 1, 2, 3, 4 });
        try
        {
            using var r = new Rig(false, 2, () => f);
            r.Click("Edt.Import");
            AssertUntouched(r);
            Assert.Equal(1, r.Pickers[0]);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Open_MissingFile_OldWindowStays()
    {
        using var r = new Rig(false, 2, () => Path.Combine(Path.GetTempPath(), "t46-missing-" + Guid.NewGuid().ToString("N") + ".turtheme"));
        r.Click("Edt.Import");
        AssertUntouched(r);
        Assert.Equal(1, r.Pickers[0]);
    }

    [Fact]
    public void Open_CarriesPositionSizeAndState()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(false, 2, () => f);
            r.Click("Edt.Import");
            AssertReplaced(r, "Open geometry");
            Assert.Equal((-31500d, -31400d, 1111d, 833d, WindowState.Normal), r.Hooked[^1]);
            Assert.Equal(WindowState.Normal, r.Opener.LastCarriedState);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Open_CarriesMaximizedState()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(false, 2, () => f);
            // Hidden while maximized so the test window never appears maximized on screen.
            r.Ui.Invoke(() => { r.Old.Hide(); r.Old.WindowState = WindowState.Maximized; return true; });
            var rb = r.Ui.Invoke(() => r.Old.RestoreBounds);
            r.Click("Edt.Import");
            AssertReplaced(r, "Open maximized");
            Assert.Equal((rb.Left, rb.Top, rb.Width, rb.Height, WindowState.Normal), r.Hooked[^1]);
            Assert.Equal(WindowState.Maximized, r.Opener.LastCarriedState);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void Open_MaximizedOld_FilterReceivesMaximized_AndReplaceDoesNotThrow()
    {
        var f = TurFile();
        try
        {
            using var r = new Rig(false, 2, () => f);
            r.Ui.Invoke(() => { r.Old.Hide(); r.Old.WindowState = WindowState.Maximized; return true; });
            var ex = Record.Exception(() => r.Click("Edt.Import"));
            Assert.Null(ex);
            AssertReplaced(r, "Open maximized no crash");
            Assert.Equal(new[] { WindowState.Maximized }, r.FilterArgs.ToArray());
        }
        finally { File.Delete(f); }
    }

    // ---- New ----

    private static Func<NewThemeDialog?> Dialog(Rig r, bool ok) => () =>
    {
        r.Dialogs[0]++;
        var d = new NewThemeDialog { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowActivated = false };
        d.Loaded += (_, _) =>
        {
            ((TextBox)d.FindName("NameBox")).Text = "NewT"; // Q2=B: OK rejects an empty theme name
            var btn = (Button)d.FindName(ok ? "OkBtn" : "CancelBtn");
            ((IInvokeProvider)new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke)!).Invoke();
        };
        return d;
    };

    private static Rig NewRig(bool dirty, int choice, bool dialogOk)
    {
        var r = new Rig(dirty, choice, null);
        r.Ui.Invoke(() => { r.Old.NewDialogFactory = Dialog(r, dialogOk); return true; });
        return r;
    }

    [Fact]
    public void New_CleanDocument_NoPrompt_ReplacedInPlace()
    {
        using var r = NewRig(false, 2, true);
        r.Click("Edt.New");
        AssertReplaced(r, "New on clean doc");
        Assert.Equal(0, r.Prompts[0]);
        Assert.Equal(1, r.Dialogs[0]);
    }

    [Fact]
    public void New_Dirty_Cancel_KeepsDocument()
    {
        using var r = NewRig(true, 0, true);
        r.Click("Edt.New");
        AssertUntouched(r);
        Assert.Equal(1, r.Prompts[0]);
    }

    [Fact]
    public void New_Dirty_Discard_Replaces_ExactlyOnePrompt()
    {
        using var r = NewRig(true, 2, true);
        r.Click("Edt.New");
        AssertReplaced(r, "New dirty+Discard");
        r.WaitQuiet();
        Assert.Equal(1, r.Prompts[0]);
    }

    [Fact]
    public void New_Dirty_Save_SavesThenReplaces_ExactlyOnePrompt()
    {
        using var r = NewRig(true, 1, true);
        r.Click("Edt.New");
        AssertReplaced(r, "New dirty+Save");
        r.WaitQuiet();
        Assert.Equal(1, r.Prompts[0]);
    }

    [Fact]
    public void New_DialogCancelled_NothingHappens()
    {
        using var r = NewRig(false, 2, false);
        r.Click("Edt.New");
        AssertUntouched(r);
        Assert.Equal(1, r.Dialogs[0]);
    }

    [Fact]
    public void New_CarriesPositionSizeAndState()
    {
        using var r = NewRig(false, 2, true);
        r.Click("Edt.New");
        AssertReplaced(r, "New geometry");
        Assert.Equal((-31500d, -31400d, 1111d, 833d, WindowState.Normal), r.Hooked[^1]);
        Assert.Equal(WindowState.Normal, r.Opener.LastCarriedState);
    }
}
