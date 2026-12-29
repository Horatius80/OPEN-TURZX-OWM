// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T45d RED: every app exit path (ExitCompleted before Shutdown(0): tray Exit, pipe EXIT, installer; and SessionEnding
// after FlushNow) force-closes all editors via EditorWindowOpener.CloseAll on the UI thread. No UnsavedPromptDialog ever.
// Seam named here (missing = RED): internal static void OpenTurzx.App.App.CloseAllEditorsOnExit(System.Windows.Window? mainWindow)
//   => (mainWindow as MainWindow)?.EditorOpener?.CloseAll(); called by the ExitCompleted lambda (before Shutdown(0))
//   and by Adapters onSessionEnd (after FlushNow). Process-level EXIT with a dirty editor is not feasible headless.
[Collection("Views")]
public class T45dExitPathsCloseEditorsTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private sealed class MemFs : IEditorFileSystem
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Exists(string path) => Files.ContainsKey(path);
        public byte[] ReadAllBytes(string path) => Files[path];
        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void Replace(string s, string d) { Files[d] = Files[s]; Files.Remove(s); }
        public void Delete(string path) => Files.Remove(path);
        public IReadOnlyList<string> ListFiles(string folder, string searchPattern) => Array.Empty<string>();
        public void CreateDirectory(string path) { }
    }

    private sealed class Clock : IEditorClock
    {
        private DateTimeOffset _now = new(2026, 11, 26, 0, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow { get { _now = _now.AddSeconds(61); return _now; } }
    }

    private const string RecoveryDir = @"C:\t45d-memory\recovery";

    private static EditorDocument NewDocument() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new Clock());

    private static MethodInfo? Seam() =>
        typeof(OpenTurzx.App.App).GetMethod("CloseAllEditorsOnExit", All, null, new[] { typeof(Window) }, null);

    private sealed record Ctx(UiSession Ui, Window Main, EditorWindowOpener Opener, MemFs Mem, int[] Prompts);

    // Real MainWindow after dirtyCount + cleanCount OpenNew calls: one editor window (user decision 2026-12-26), dirty when dirtyCount > 0 (in-memory autosave, prompt counter answers Discard).
    private static Ctx Open(UiSession ui, int dirtyCount, int cleanCount = 0)
    {
        var settings = DeviceViewTests.BoundSettings(sleep: false);
        var (main, _, _, _, _) = DeviceViewTests.ShowBoundDetail(ui, settings);
        var opener = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        typeof(MainWindow).GetProperty("EditorOpener", All)!.SetValue(main, opener);
        var mem = new MemFs();
        var prompts = new int[1];
        ui.Invoke(() =>
        {
            for (int i = 0; i < dirtyCount + cleanCount; i++) opener.OpenNew();
            foreach (var w in opener.Windows)
            {
                typeof(EditorWindow).GetField("_autosave", All)!.SetValue(w, new AutosaveService(mem, new Clock(), RecoveryDir));
                typeof(EditorWindow).GetProperty("UnsavedChoiceOverride", All)!.SetValue(w, (Func<int>)(() => { prompts[0]++; return 2; }));
                if (dirtyCount > 0)
                {
                    var vm = (EditorViewModel)typeof(EditorWindow).GetField("_vm", All)!.GetValue(w)!;
                    vm.MenuCommands["Add.Text"]!.Execute(null);
                }
            }
            return true;
        });
        return new Ctx(ui, main, opener, mem, prompts);
    }

    private static void Exit(Ctx c, Window? main)
    {
        var m = Seam();
        Assert.True(m is not null, "seam missing: internal static void OpenTurzx.App.App.CloseAllEditorsOnExit(Window?)");
        c.Ui.Invoke(() => { m!.Invoke(null, new object?[] { main }); c.Main.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); return true; });
    }

    [Fact]
    public void Seam_ExistsStaticVoid_TakingWindow()
    {
        var m = Seam();
        Assert.True(m is not null, "seam missing: OpenTurzx.App.App.CloseAllEditorsOnExit(Window?)");
        Assert.True(m!.IsStatic);
        Assert.Equal(typeof(void), m.ReturnType);
    }

    [Fact]
    public void ExitPath_SingleDirtyEditor_AfterThreeOpenNew_Closed_NoPrompt_ListEmpty_RecoveryKept()
    {
        using var ui = new UiSession();
        var c = Open(ui, dirtyCount: 3);
        Assert.Equal(1, ui.Invoke(() => c.Opener.Windows.Count));
        Exit(c, c.Main);
        Assert.Equal(0, ui.Invoke(() => c.Opener.Windows.Count));
        Assert.Equal(0, c.Prompts[0]);
        Assert.Equal(1, c.Mem.Files.Keys.Count(k => k.StartsWith(RecoveryDir, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ExitPath_SingleDirtyEditor_AfterTwoOpenNew_Closed_NoPrompt()
    {
        using var ui = new UiSession();
        var c = Open(ui, dirtyCount: 1, cleanCount: 1);
        Exit(c, c.Main);
        Assert.Equal(0, ui.Invoke(() => c.Opener.Windows.Count));
        Assert.Equal(0, c.Prompts[0]);
    }

    [Fact]
    public void ExitPath_ZeroEditors_NoOp_AndRepeatedCallSafe()
    {
        using var ui = new UiSession();
        var c = Open(ui, dirtyCount: 0);
        Exit(c, c.Main);
        Exit(c, c.Main);
        Assert.Equal(0, ui.Invoke(() => c.Opener.Windows.Count));
        Assert.Equal(0, c.Prompts[0]);
    }

    [Fact]
    public void ExitPath_NullMainWindow_NoThrow_EditorsUntouched()
    {
        using var ui = new UiSession();
        var c = Open(ui, dirtyCount: 1);
        Exit(c, null);
        Assert.Equal(1, ui.Invoke(() => c.Opener.Windows.Count));
        Assert.Equal(0, c.Prompts[0]);
        Exit(c, c.Main); // cleanup
        Assert.Equal(0, ui.Invoke(() => c.Opener.Windows.Count));
    }

    [Fact]
    public void ExitPath_MainWindowWithoutEditorOpener_NoThrow()
    {
        using var ui = new UiSession();
        var c = Open(ui, dirtyCount: 0);
        typeof(MainWindow).GetProperty("EditorOpener", All)!.SetValue(c.Main, null);
        Exit(c, c.Main);
        Assert.Equal(0, c.Prompts[0]);
    }

    // Wiring pins (source text): no headless seam can raise Application.Exit/SessionEnding through the real composition.
    private static string RepoSrc(string rel)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", rel))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", rel));
    }

    [Fact]
    public void Wiring_ExitCompleted_ClosesEditorsBeforeShutdown()
    {
        var src = RepoSrc(@"OpenTurzx.App\App.xaml.cs");
        var call = src.IndexOf("CloseAllEditorsOnExit", StringComparison.Ordinal);
        var shut = src.IndexOf("Shutdown(0)", StringComparison.Ordinal);
        Assert.True(call >= 0, "App.xaml.cs ExitCompleted must call CloseAllEditorsOnExit");
        Assert.True(shut >= 0 && call < shut, "CloseAllEditorsOnExit must precede Shutdown(0)");
    }

    [Fact]
    public void Wiring_SessionEnding_ClosesEditorsAfterFlushNow()
    {
        var src = RepoSrc(@"OpenTurzx.App\Shell\Adapters.cs");
        var at = src.IndexOf("onSessionEnd = ", StringComparison.Ordinal);
        Assert.True(at >= 0);
        var stmt = src.Substring(at, src.IndexOf("AppDomain.CurrentDomain.ProcessExit +=", at, StringComparison.Ordinal) - at);
        var flush = stmt.IndexOf("FlushNow()", StringComparison.Ordinal);
        var close = stmt.IndexOf("CloseAllEditorsOnExit", StringComparison.Ordinal);
        Assert.True(flush >= 0 && close > flush, "SessionEnding handler must call CloseAllEditorsOnExit after FlushNow");
    }
}
