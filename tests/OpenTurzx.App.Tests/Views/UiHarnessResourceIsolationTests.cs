// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T840: windows of own-thread sessions must not receive the app thread's resource-change tree walks,
// which read Application.Resources.MergedDictionaries while the app thread may still be mutating it.
[Collection("Views")]
public sealed class UiHarnessResourceIsolationTests
{
    private const string ProbeKey = "T840.Probe";

    [Fact]
    public void OwnThreadWindow_ShownOffscreen_GetsNoAppResourceBroadcast()
    {
        using var app = UiSession.OnApplicationThread();
        using var own = new UiSession();
        app.Invoke(() => System.Windows.Application.Current.Resources[ProbeKey] = "a");

        var window = own.ShowOffscreen(() => new Window { Width = 100, Height = 100 });
        AssertNoBroadcast(app, own, window);
    }

    [Fact]
    public void OwnThreadWindow_NeverShown_GetsNoAppResourceBroadcast()
    {
        using var app = UiSession.OnApplicationThread();
        using var own = new UiSession();
        app.Invoke(() => System.Windows.Application.Current.Resources[ProbeKey] = "a");

        var window = own.Invoke(() => new Window());
        try
        {
            AssertNoBroadcast(app, own, window);
        }
        finally
        {
            own.Invoke<object?>(() => { window.Close(); return null; });
        }
    }

    private static void AssertNoBroadcast(UiSession app, UiSession own, Window window)
    {
        var before = own.Invoke(() =>
        {
            window.SetResourceReference(FrameworkElement.TagProperty, ProbeKey);
            return window.Tag;
        });
        Assert.Equal("a", before);

        app.Invoke(() => System.Windows.Application.Current.Resources[ProbeKey] = "b");

        Assert.Equal("a", own.Invoke(() => window.Tag));
    }
}
