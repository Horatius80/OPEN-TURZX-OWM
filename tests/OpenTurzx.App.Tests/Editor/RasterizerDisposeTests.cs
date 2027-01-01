// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T1245: every closed preview window must end its text drawing thread.
[Collection("Views")]
public sealed class RasterizerDisposeTests
{
    private sealed class FixedEditorClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    [Fact]
    public void ClosedPreviewWindow_StopsItsTextRasterizer()
    {
        using var ui = new UiSession();
        var model = new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 }, Elements = new List<OpenElement>() };
        var window = (PreviewWindow)ui.ShowOffscreen(() => new PreviewWindow(new EditorDocument(model, new FixedEditorClock())));
        Assert.NotNull(window.Text.Draw("a", "Segoe UI", 12, 0xFFFFFFFF));

        ui.Invoke(() =>
        {
            window.Close();
            return true;
        });

        Assert.Throws<ObjectDisposedException>(() => window.Text.Draw("a", "Segoe UI", 12, 0xFFFFFFFF));
    }
}
