// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.App.Tests.Imaging;

// T1246: clearing the thumbnail cache must end the drawing threads, but never under a running render.
[Collection("Views")] // ThemeThumbnails is shared static state
public sealed class ThemeThumbnailCacheTests
{
    private static void Draw(ThemeThumbnails.SharedRenderer shared) => Assert.NotNull(shared.Text.Draw("a", "Segoe UI", 12, 0xFFFFFFFF));

    [Fact]
    public void ClearCache_StopsAnIdleRenderer()
    {
        var shared = ThemeThumbnails.Rent(NetUnitMode.Bytes);
        Draw(shared);
        ThemeThumbnails.Return(shared);

        ThemeThumbnails.ClearCache();
        Assert.Throws<ObjectDisposedException>(() => Draw(shared));
    }

    [Fact]
    public void ClearCache_LetsARunningRenderFinish()
    {
        var shared = ThemeThumbnails.Rent(NetUnitMode.Bytes);
        ThemeThumbnails.ClearCache();
        Draw(shared);

        var next = ThemeThumbnails.Rent(NetUnitMode.Bytes);
        Assert.NotSame(shared, next);

        ThemeThumbnails.Return(shared);
        Assert.Throws<ObjectDisposedException>(() => Draw(shared));
        Draw(next);
        ThemeThumbnails.Return(next);
    }

    [Fact]
    public void WithoutClear_TheRendererIsShared()
    {
        var first = ThemeThumbnails.Rent(NetUnitMode.Bytes);
        var second = ThemeThumbnails.Rent(NetUnitMode.Bytes);
        ThemeThumbnails.Return(first);
        ThemeThumbnails.Return(second);
        Assert.Same(first, second);
        Draw(first);
    }
}
