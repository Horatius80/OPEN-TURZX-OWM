// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using System.Windows;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T843: Closed disposes the window's text rasterizer; a RefreshAll queued before the close must be a no-op.
[Collection("Views")]
public class T843RefreshAfterCloseTests
{
    private sealed class FixedClock : IEditorClock { public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero); }

    [Fact]
    public void RefreshAll_AfterClose_DoesNotThrow()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() =>
        {
            var doc = new EditorDocument(new OpenThemeDocument { Name = "T843", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());
            var element = ElementFactory.Create(doc, "label") ?? throw new InvalidOperationException("label");
            ((OpenLabelElement)element).Text = "Hello";
            doc.Model.Elements = new List<OpenElement> { element };
            var w = new EditorWindow(doc, "t843");
            w.UpdateLayout();
            return (Window)w;
        });

        ui.Invoke(() =>
        {
            window.Close();
            window.Close(); // a second Close stays harmless
            var refresh = typeof(EditorWindow).GetMethod("RefreshAll", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Assert.Null(Record.Exception(() => refresh.Invoke(window, null)));
            return true;
        });
    }
}
