// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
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

// T535 (S50 E25): Save As / name rules / protected folder through the real EditorWindow toolbar button.
// OLD behaviour: ThemeStudio MainViewModel.cs:289-312 (Save: theme name = saved file name, :306) and
// MainViewModel.Settings.cs:67 CheckSaveTarget + AppSettings.cs:177 IsProtected (TURZX-V3.09-ENG refused).
[Collection("Views")]
[Trait("Category", "E2E")]
public class E25SaveAsNamesE2ETests
{
    private const string Background = "#FF123456";
    private const string BadName = "edt.msg.save.badname";

    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
    }

    // What the window saw through its seams.
    private sealed class Seen
    {
        public int PathAsked, Notices;
        public readonly List<string> Messages = new();
    }

    private static string Shot(string name) => Path.Combine(EditorE2EKit.EvidenceDir("E25"), name);

    private static EditorDocument Fixture(string? name)
    {
        var doc = new EditorDocument(new OpenThemeDocument { Name = name!, Background = Background, Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new Clock());
        var label = (OpenLabelElement)ElementFactory.Create(doc, "label")!;
        label.X = 40; label.Y = 60; label.Visible = true; label.Text = "E25";
        doc.Execute(new AddElementCommand(label));
        return doc;
    }

    // Never-saved window (no file yet) with every modal seam armed before anything can save or close.
    private static void WithEditor(string? name, string path, Action<UiSession, EditorWindow, EditorDocument, Seen> body)
    {
        using var ui = new UiSession();
        var doc = Fixture(name);
        var previousAdd = EditorWindow.LibraryAdd;
        EditorWindow.LibraryAdd = _ => ("fake-id", null); // a new theme must never reach the real user library
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        try
        {
            ui.Invoke(() => { opener.OpenDocument(doc); return true; });
            var w = ui.Invoke(() => opener.Windows.Single());
            var seen = new Seen();
            ui.Invoke(() =>
            {
                w.ShowNoticeOverride = _ => seen.Notices++;
                w.SaveChoiceOverride = () => 0;
                w.UnsavedChoiceOverride = () => 1; // discard
                w.SavePathOverride = () => { seen.PathAsked++; return path; };
                EditorE2EKit.Vm(w).MessageRaised += (key, _) => seen.Messages.Add(key);
                return true;
            });
            body(ui, w, doc, seen);
        }
        finally
        {
            EditorE2EKit.CloseAll(ui, opener);
            EditorWindow.LibraryAdd = previousAdd;
        }
    }

    private static void WithTempDir(Action<string> body)
    {
        var dir = EditorE2EKit.TempDir();
        try { body(dir); }
        finally { Directory.Delete(dir, true); }
    }

    private static void ClickSaveAs(UiSession ui, EditorWindow w) => EditorE2EKit.Invoke(ui, w, "Edt.SaveAs");

    private static OpenThemeDocument LoadFile(string path)
    {
        using var fs = File.OpenRead(path);
        return OpenThemeLoader.Load(fs);
    }

    private static void CanvasPng(UiSession ui, EditorWindow w, string name) =>
        ui.Invoke(() =>
        {
            w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var source = (BitmapSource)((Image)EditorE2EKit.FindById(w, "Edt.Canvas")!).Source;
            Assert.Equal((320, 240), (source.PixelWidth, source.PixelHeight));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(source));
            using var fs = File.Create(Shot(name));
            enc.Save(fs);
            return true;
        });

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a:b")]
    public void E25_SaveAs_Bad_Name_Shows_Notice_And_Writes_Nothing(string? name) => WithTempDir(dir =>
    {
        var path = Path.Combine(dir, "bad.otheme");
        WithEditor(name, path, (ui, w, doc, seen) =>
        {
            ClickSaveAs(ui, w);

            Assert.Equal(1, seen.PathAsked);
            Assert.Equal(new[] { BadName }, seen.Messages.ToArray());
            Assert.Equal(1, seen.Notices);
            Assert.False(File.Exists(path));
            Assert.Equal("", ui.Invoke(() => EditorE2EKit.Vm(w).ThemePath));
            if (name == "a:b")
                EditorE2EKit.CaptureWindowPng(ui, w, Shot("e25-badname-window.png"));
        });
    });

    [Fact]
    public void E25_SaveAs_Writes_New_File_And_Reopens_Equal() => WithTempDir(dir =>
    {
        var path = Path.Combine(dir, "my-new-theme.otheme");
        WithEditor("E2E", path, (ui, w, doc, seen) =>
        {
            ClickSaveAs(ui, w);

            Assert.True(File.Exists(path));
            Assert.Equal(1, seen.PathAsked);
            Assert.Equal(0, seen.Notices);
            // "saved" is shown by the window itself (not raised by the view model): read the status strip.
            Assert.Empty(seen.Messages);
            Assert.Equal(
                ui.Invoke(() => w.Loc!.Get("edt.msg.saved").Replace("{file}", Path.GetFileName(path))),
                ui.Invoke(() => ((TextBlock)EditorE2EKit.FindById(w, "Edt.Status.Message")!).Text));
            Assert.Equal(path, ui.Invoke(() => EditorE2EKit.Vm(w).ThemePath));
            EditorE2EKit.CaptureWindowPng(ui, w, Shot("e25-saved-window.png"));
            CanvasPng(ui, w, "e25-saved-canvas.png");

            var (reopened, loaded) = EditorE2EKit.ReopenAndLoad(ui, path);
            try
            {
                Assert.NotSame(w, reopened);
                Assert.Equal(Background, loaded.Model.Background);
                var label = Assert.IsType<OpenLabelElement>(Assert.Single(loaded.Model.Elements));
                Assert.Equal((40, 60, "E25"), ((int)label.X, (int)label.Y, label.Text));
                Assert.Equal(ui.Invoke(() => doc.Model.Name), loaded.Model.Name);
                EditorE2EKit.CaptureWindowPng(ui, reopened, Shot("e25-reopened-window.png"));
                CanvasPng(ui, reopened, "e25-reopened-canvas.png");
            }
            finally
            {
                ui.Invoke(() => { reopened.UnsavedChoiceOverride = () => 1; return true; });
                EditorE2EKit.CloseAll(ui, null, reopened);
            }
        });
    });

    // T749: OLD MainViewModel.cs:306 sets theme name = saved file name without extension.
    [Fact]
    public void E25_SaveAs_Reopened_Name_Is_File_Name() => WithTempDir(dir =>
    {
        var path = Path.Combine(dir, "my-new-theme.otheme");
        WithEditor("E2E", path, (ui, w, doc, seen) =>
        {
            ClickSaveAs(ui, w);

            Assert.True(File.Exists(path));
            Assert.Equal("my-new-theme", LoadFile(path).Name);
        });
    });
}
