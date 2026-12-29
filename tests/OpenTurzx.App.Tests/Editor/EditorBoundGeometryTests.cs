// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T729 (S50 row E18): editor geometry must measure bound elements with the render data the canvas shows.
// The selection box covered only "4." of "4.80G" because CanvasInput/overlay measured with Data=null.
[Collection("Views")]
public class EditorBoundGeometryTests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 12, 19, 0, 0, 0, TimeSpan.Zero); }

    private const string Lbl = "lbl";

    private static EditorDocument NewDoc()
    {
        var label = (OpenLabelElement)(OpenThemeLoader.CreateDefault("label", Lbl) ?? throw new InvalidOperationException("no label default"));
        label.X = 20;
        label.Y = 20;
        label.Binding = null;
        return new EditorDocument(new OpenThemeDocument
        {
            Name = "Geom729",
            Canvas = new OpenCanvas { Width = 320, Height = 240 },
            Background = "#FF101010",
            Assets = new Dictionary<string, byte[]>(),
            Elements = new OpenElement[] { label },
        }, new FixedClock());
    }

    [Fact]
    public void Selection_Measures_Bound_Label_With_Render_Data_Not_Null()
    {
        var doc = NewDoc();
        using var ui = new UiSession();
        var (w, opener) = Editor.E2E.EditorE2EKit.OpenEditor(ui, doc);
        try
        {
            // Bind the label to the sample source exactly like the E18 picker does, then let the canvas render.
            ui.Invoke(() =>
            {
                var label = (OpenLabelElement)doc.Find(Lbl)!;
                label.Binding = new OpenBinding { Key = "cpu.clock.ghz", Sub = "", Min = 0, Max = 100 };
                return true;
            });
            ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); return true; });
            ui.Invoke(() =>
            {
                var list = (ListBox)Editor.E2E.EditorE2EKit.FindById(w, "Edt.Layers")!;
                list.UnselectAll();
                foreach (var item in list.Items.OfType<ListBoxItem>().Where(i => (string)i.Tag == Lbl).ToList())
                    item.IsSelected = true;
                return true;
            });
            ui.Invoke(() => { w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); return true; });

            var frame = ui.Invoke(() => w.LastRenderData is { } data
                ? OpenTurzx.Core.Render.RenderGeometry.Box((OpenLabelElement)doc.Find(Lbl)!,
                    new OpenTurzx.Core.Render.RenderGeometryContext(
                        new OpenTurzx.App.Imaging.WpfTextRasterizer(), data, w.PreviewLocalNow())).W
                : throw new InvalidOperationException("no render data"));

            // The selection frame is measured through CanvasInput, which must receive the same render data.
            var selFrame = ui.Invoke(() => w.CanvasInput.SelectionFrame()?.Width);
            Assert.NotNull(selFrame);
            Assert.Equal(frame, selFrame!.Value);
            Assert.True(frame > 0, "bound label must measure wider than the null-data '--' fallback");
        }
        finally
        {
            Editor.E2E.EditorE2EKit.CloseAll(ui, opener, w);
        }
    }
}