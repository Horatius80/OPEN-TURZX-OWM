// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Reflection;
using System.Windows;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T1003 (user decision 2026-12-26): only one editor window, own taskbar button, FirstOpened / LastClosed.
[Collection("Views")]
public class T1003SingleEditorWindowTests
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow => new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero); }

    private static EditorDocument Doc(string name) =>
        new(new OpenThemeDocument { Name = name, Background = "#FF000000", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private sealed class Rig : IDisposable
    {
        public readonly UiSession Ui = new();
        public readonly EditorWindowOpener Opener;
        public Window? Main;
        public bool Taskbar;
        public Point Start;
        public int Prompts, First, Last;
        private readonly Action _restoreHooks;

        public Rig()
        {
            var (add, save, reload, freeName, preview) = (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName, EditorWindow.PreviewRefresh);
            _restoreHooks = () => (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName, EditorWindow.PreviewRefresh) = (add, save, reload, freeName, preview);
            (EditorWindow.LibraryAdd, EditorWindow.LibrarySave, EditorWindow.LibraryReload, EditorWindow.LibraryFreeName, EditorWindow.PreviewRefresh) = (null, null, null, null, null);
            Opener = new EditorWindowOpener(() => Main, key => key == "bad" ? throw new InvalidDataException("bad") : Doc(key), () => Doc("New"), new FakeDialogService())
            {
                BeforeShow = w =>
                {
                    Taskbar = w.ShowInTaskbar;
                    Start = new Point(w.Left, w.Top);
                    UiSession.PlaceOffscreen(w);
                },
            };
            Subscribe("FirstOpened", () => First++);
            Subscribe("LastClosed", () => Last++);
        }

        private void Subscribe(string name, Action hit) =>
            typeof(EditorWindowOpener).GetEvent(name)?.AddEventHandler(Opener, new Action<EditorWindow>(_ => hit()));

        public T On<T>(Func<T> f) => Ui.Invoke(f);
        public void On(Action a) => Ui.Invoke(() => { a(); return true; });

        // unsaved = no file path yet, so Save asks for one.
        public EditorWindow Open(int choice, bool dirty, bool unsaved = false) => On(() =>
        {
            if (unsaved) Opener.OpenNew(); else Opener.OpenTheme("Alpha");
            var w = Opener.Windows[0];
            w.UnsavedChoiceOverride = () => { Prompts++; return choice; };
            if (dirty) ((EditorViewModel)typeof(EditorWindow).GetField("_vm", All)!.GetValue(w)!).MenuCommands["Add.Text"]!.Execute(null);
            return w;
        });

        public void Entry(string entry, EditorWindow current)
        {
            switch (entry)
            {
                case "theme": Opener.OpenTheme("Beta"); break;
                case "new": Opener.OpenNew(); break;
                case "newsized": Opener.OpenNew("Sized", 100, 100, "#FF000000"); break;
                case "document": Opener.OpenDocument(Doc("Imported")); break;
                case "restored": Opener.OpenRestoredDocument(Doc("Restored"), "restored.otheme"); break;
                default: current.DocumentRequested!(Doc("Recovered"), null); break;
            }
        }

        public void Dispose()
        {
            try { On(() => { Opener.CloseAll(); Main?.Close(); }); Ui.Dispose(); }
            finally { _restoreHooks(); }
        }
    }

    [Theory]
    [InlineData("theme")]
    [InlineData("new")]
    [InlineData("newsized")]
    [InlineData("document")]
    [InlineData("restored")]
    [InlineData("requested")]
    public void SecondOpen_LeavesExactlyOneWindow_WithTheNewDocument(string entry)
    {
        using var r = new Rig();
        var old = r.Open(choice: 2, dirty: false);
        r.On(() => r.Entry(entry, old));
        var (count, replaced) = r.On(() => (r.Opener.Windows.Count, !ReferenceEquals(r.Opener.Windows[^1], old)));
        Assert.Equal(1, count);
        Assert.True(replaced);
        Assert.Equal((1, 0), (r.First, r.Last));
    }

    [Theory]
    [InlineData("theme")]
    [InlineData("new")]
    [InlineData("newsized")]
    [InlineData("document")]
    [InlineData("restored")]
    public void DirtyEditor_Cancel_KeepsOldDocument(string entry)
    {
        using var r = new Rig();
        var old = r.Open(choice: 0, dirty: true); // T1004: 0 = stay (3 is now save and apply)
        var doc = r.On(() => old.Document);
        r.On(() => r.Entry(entry, old));
        var only = r.On(() => Assert.Single(r.Opener.Windows));
        Assert.Same(old, only);
        Assert.Same(doc, r.On(() => only.Document));
        Assert.Equal(1, r.Prompts);
    }

    [Fact]
    public void DirtyEditor_Discard_LoadsNewDocument()
    {
        using var r = new Rig();
        r.Open(choice: 2, dirty: true);
        r.On(() => r.Opener.OpenTheme("Beta"));
        Assert.Equal("Beta", r.On(() => Assert.Single(r.Opener.Windows).Document!.Model.Name));
        Assert.Equal(1, r.Prompts);
    }

    [Fact]
    public void DirtyEditor_Save_WritesAndLoadsNewDocument()
    {
        using var r = new Rig();
        var old = r.Open(choice: 1, dirty: true, unsaved: true);
        var path = Path.Combine(Path.GetTempPath(), "t1003-" + Guid.NewGuid().ToString("N") + ".otheme");
        try
        {
            r.On(() => typeof(EditorWindow).GetProperty("SavePathOverride", All)!.SetValue(old, (Func<string?>)(() => path)));
            r.On(() => r.Opener.OpenTheme("Beta"));
            Assert.True(File.Exists(path));
            Assert.Equal("Beta", r.On(() => Assert.Single(r.Opener.Windows).Document!.Model.Name));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SameTheme_Minimised_IsRestored_WithoutQuestion()
    {
        using var r = new Rig();
        var old = r.Open(choice: 0, dirty: true); // T1004: 0 = stay (3 is now save and apply)
        r.On(() => old.WindowState = WindowState.Minimized);
        r.On(() => r.Opener.OpenTheme("Alpha"));
        Assert.Same(old, r.On(() => Assert.Single(r.Opener.Windows)));
        Assert.Equal(WindowState.Normal, r.On(() => old.WindowState));
        Assert.Equal(0, r.Prompts);
    }

    [Fact]
    public void LoadError_LeavesCurrentEditorUntouched()
    {
        using var r = new Rig();
        var old = r.Open(choice: 2, dirty: true);
        Assert.Throws<InvalidDataException>(() => r.On(() => r.Opener.OpenTheme("bad")));
        Assert.Same(old, r.On(() => Assert.Single(r.Opener.Windows)));
        Assert.Equal(0, r.Prompts);
    }

    [Fact]
    public void ModalDialogOpen_OnlyBringsForward()
    {
        using var r = new Rig();
        var old = r.Open(choice: 2, dirty: true);
        var (count, same) = r.On(() =>
        {
            var seen = (0, false);
            var d = new Window { Owner = old, Width = 100, Height = 100 };
            UiSession.PlaceOffscreen(d);
            d.Dispatcher.BeginInvoke(new Action(() =>
            {
                try { r.Opener.OpenNew(); seen = (r.Opener.Windows.Count, ReferenceEquals(r.Opener.Windows[0], old)); }
                finally { d.Close(); }
            }));
            d.ShowDialog();
            return seen;
        });
        Assert.Equal(1, count);
        Assert.True(same);
        Assert.Equal(0, r.Prompts);
    }

    [Fact]
    public void Editor_HasTaskbarButton_NoOwner_CentredOnMain_StaysVisibleWhenMainHides()
    {
        using var r = new Rig();
        r.On(() =>
        {
            r.Main = new Window { Width = 800, Height = 600 };
            UiSession.PlaceOffscreen(r.Main);
            r.Main.Show();
        });
        var w = r.Open(choice: 2, dirty: false);
        Assert.True(r.Taskbar);
        Assert.Equal(r.On(() => new Point(-32000 + (800 - w.Width) / 2, -32000 + (600 - w.Height) / 2)), r.Start);
        Assert.Null(r.On(() => w.Owner));
        r.On(() => r.Main!.Hide());
        Assert.True(r.On(() => w.IsVisible));
    }

    [Fact]
    public void Events_FireOnceEach_NotOnReplace()
    {
        using var r = new Rig();
        r.Open(choice: 2, dirty: false);
        r.On(() => r.Opener.OpenNew());
        r.On(() => r.Opener.OpenTheme("Beta"));
        Assert.Equal((1, 0), (r.First, r.Last));
        r.On(() => r.Opener.Windows[0].Close());
        Assert.Equal((1, 1), (r.First, r.Last));
    }
}
