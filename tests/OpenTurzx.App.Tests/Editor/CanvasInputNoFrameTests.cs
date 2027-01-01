// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// R8-A1: a selection that holds an id which no longer exists in the document has no frame;
// the pointer entry points must not throw on it. Driven through EditorWindow.CanvasInput (theme canvas pixels).
[Collection("Views")]
public class CanvasInputNoFrameTests
{
    [Fact]
    public void PointerMove_WithUnknownSelectedId_DoesNotThrow()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SelectUnknown(ui, doc);

        ui.Invoke(() =>
        {
            window.CanvasInput.PointerMove(new Point(40, 40), ModifierKeys.None);
            return true;
        });

        Assert.Equal(new[] { "ghost" }, Selected(ui, doc));
    }

    [Fact]
    public void PointerDown_WithUnknownSelectedId_DoesNotThrow()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        SelectUnknown(ui, doc);

        // Empty space: the click starts a rubber band, so no exception is the whole assertion.
        ui.Invoke(() =>
        {
            window.CanvasInput.PointerDown(new Point(40, 40), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(40, 40), ModifierKeys.None);
            return true;
        });
    }

    [Fact]
    public void PointerDown_OnExistingElement_SelectsIt()
    {
        using var ui = new UiSession();
        var (window, doc) = OpenStudioWindow(ui);
        var id = AddImage(ui, doc, "lbl-real", 10, 10, 100, 50);
        SelectUnknown(ui, doc);

        var (x, y) = ui.Invoke(() => ElementGeometry.Origin(doc.Find(id)!));
        ui.Invoke(() =>
        {
            window.CanvasInput.PointerDown(new Point(x + 12, y + 12), MouseButton.Left, ModifierKeys.None);
            window.CanvasInput.PointerUp(new Point(x + 12, y + 12), ModifierKeys.None);
            return true;
        });

        Assert.Equal(new[] { id }, Selected(ui, doc));
    }

    // ---- helpers --------------------------------------------------------------------------------

    private static void SelectUnknown(UiSession ui, EditorDocument doc) =>
        ui.Invoke(() => { doc.Selection.SelectOnly("ghost"); return true; });

    private static IReadOnlyList<string> Selected(UiSession ui, EditorDocument doc) =>
        ui.Invoke(() => (IReadOnlyList<string>)doc.Selection.Ids.ToList());

    private static string AddImage(UiSession ui, EditorDocument doc, string id, int x, int y, int width, int height)
    {
        return ui.Invoke(() =>
        {
            doc.Model.Assets = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["bg.png"] = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=") };
            var el = (OpenImageElement)ElementFactory.Create(doc, "image")!;
            el.Id = id;
            el.X = x;
            el.Y = y;
            el.Width = width;
            el.Height = height;
            el.Source = "bg.png";
            doc.Execute(new AddElementCommand(el));
            return id;
        });
    }

    private static (EditorWindow Window, EditorDocument Document) OpenStudioWindow(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => NewDocument(), () => NewDocument(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() =>
        {
            editor.OpenTheme("Alpha");
            return true;
        });
        var window = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var document = ui.Invoke(() => window.Document);
        Assert.NotNull(document);
        return (window, document!);
    }

    private static EditorDocument NewDocument(int width = 320, int height = 240) =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = width, Height = height } }, new FixedClock());

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }
}
