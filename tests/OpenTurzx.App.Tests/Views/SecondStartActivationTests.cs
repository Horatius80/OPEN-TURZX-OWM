// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T348 (A-002): a second start ends in MainWindowHost.Show(), which must request activation of the existing window.
// The ActivateWindow seam is always replaced before the first Show(): no test performs a real activation.
[Collection("Views")]
public sealed class SecondStartActivationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-t348", Guid.NewGuid().ToString("N"));
    private readonly UiSession _ui = UiSession.OnApplicationThread();
    private readonly List<Window> _activated = new();
    private Window? _window;

    public void Dispose()
    {
        _ui.Invoke(() => { _window?.Hide(); return true; });
        _ui.Dispose();
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private MainWindowHost Host(bool noActivate)
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"schemaVersion":1}""");
        var host = MainWindowHost.Compose(_dir, "en", noActivate: noActivate, autostart: null, devices: null, useRealLibrary: false);
        host.ActivateWindow = _activated.Add;
        return host;
    }

    private Window Show(MainWindowHost host) => _window = _ui.Invoke(() =>
    {
        host.Show();
        return (Window)typeof(MainWindowHost).GetField("_window", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
    });

    [Theory]
    [InlineData("new")]
    [InlineData("visible")]
    [InlineData("hidden")]
    [InlineData("minimized")]
    public void Show_RequestsActivationOfTheHostWindow(string state)
    {
        var host = Host(noActivate: false);
        if (state != "new")
        {
            var first = Show(host);
            _ui.Invoke(() =>
            {
                if (state == "hidden") host.Hide();
                if (state == "minimized") first.WindowState = WindowState.Minimized;
                return true;
            });
            _activated.Clear();
        }

        var window = Show(host);

        Assert.Same(window, Assert.Single(_activated));
        Assert.True(_ui.Invoke(() => window.IsVisible));
        Assert.Equal(WindowState.Normal, _ui.Invoke(() => window.WindowState));
    }

    [Fact]
    public void Show_WithNoActivate_NeverRequestsActivation()
    {
        var host = Host(noActivate: true);

        Show(host);
        var window = Show(host);

        Assert.True(_ui.Invoke(() => window.IsVisible));
        Assert.Empty(_activated);
    }

    // T674: a minimized window must come back through the non-activating path only.
    [Fact]
    public void Show_WithNoActivate_RestoresMinimizedWindowThroughNonActivatingSeam()
    {
        var host = Host(noActivate: true);
        var restored = new List<Window>();
        host.RestoreWindowNoActivate = restored.Add;
        var window = Show(host);
        _ui.Invoke(() => window.WindowState = WindowState.Minimized);

        Show(host);

        Assert.Same(window, Assert.Single(restored));
        // The capturing seam does not restore, so any other restore path would show up here.
        Assert.Equal(WindowState.Minimized, _ui.Invoke(() => window.WindowState));
        Assert.Empty(_activated);
    }

    // T674: the default seam (SW_SHOWNOACTIVATE, never activates) really restores the window.
    [Fact]
    public void Show_WithNoActivate_DefaultRestoreReturnsMinimizedWindowToNormal()
    {
        var host = Host(noActivate: true);
        var window = Show(host);
        _ui.Invoke(() => window.WindowState = WindowState.Minimized);

        Show(host);

        Assert.Equal(WindowState.Normal, _ui.Invoke(() => window.WindowState));
        Assert.Empty(_activated);
    }
}
