// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T027 RED: AboutWindow dialog flags on the tier-1 STA harness. Window is built (not shown) via ui.Invoke.
[Collection("Views")]
public class AboutWindowViewTests
{
    [Fact]
    public void AboutWindow_DialogFlags_NoTaskbarCenterOwner()
    {
        using var ui = new UiSession();
        var flags = ui.Invoke(() =>
        {
            var window = new AboutWindow();
            return (Taskbar: window.ShowInTaskbar, Startup: window.WindowStartupLocation);
        });

        Assert.False(flags.Taskbar, "AboutWindow must not appear in the taskbar.");
        Assert.Equal(WindowStartupLocation.CenterOwner, flags.Startup);
    }

    // T056 RED: AboutWindow has no button, so Esc must close it directly.
    [Fact]
    public void T056_Esc_ClosesAboutWindow()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new AboutWindow());
        Assert.True(ui.Invoke(() => window.IsVisible), "Precondition: window is shown.");

        ui.Invoke(() =>
        {
            var source = PresentationSource.FromVisual(window);
            Assert.True(source is not null, "Window must have a PresentationSource after Show.");
            window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, Key.Escape)
            {
                RoutedEvent = Keyboard.KeyDownEvent,
            });
            return true;
        });

        var visible = ui.Invoke(() => window.IsVisible);
        Assert.False(visible, "Esc must close AboutWindow (T056).");
    }

    // T983 RED (user decision 2026-12-25, approved picture sheet3.png): the About window uses the shared
    // DialogFrame look instead of the system title bar.
    [Fact]
    public void T983_AboutWindow_UsesDialogFrame()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new AboutWindow());

        var facts = ui.Invoke(() =>
        {
            Assert.True(window.IsVisible, "Precondition: window is shown.");
            var frameButton = CloseButton(window);
            return (Style: window.WindowStyle, Resize: window.ResizeMode, HasClose: frameButton is not null);
        });

        Assert.Equal(WindowStyle.None, facts.Style);
        Assert.Equal(ResizeMode.CanResize, facts.Resize);
        Assert.True(facts.HasClose, "DialogFrame close button (Win.Close) must exist.");
    }

    // T1009 (user decision 2026-12-26): the About rail shows the info glyph.
    [Fact]
    public void T1009_AboutWindow_RailShowsInfoGlyph()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new AboutWindow());

        Assert.True(ui.Invoke(() => HasIconGlyph(window, window, "\uF4A4")), "Rail glyph F4A4 in IconFont expected.");
    }

    private static bool HasIconGlyph(Window window, DependencyObject node, string glyph)
    {
        if (node is TextBlock t && t.Text == glyph && Equals(t.FontFamily, window.FindResource("IconFont"))) return true;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            if (HasIconGlyph(window, System.Windows.Media.VisualTreeHelper.GetChild(node, i), glyph)) return true;
        return false;
    }

    // T983 RED: the frame close button must give the same result as the old system close (no Closing handler -> Close()).
    [Fact]
    public void T983_AboutWindow_CloseButtonCloses()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new AboutWindow());
        Assert.True(ui.Invoke(() => window.IsVisible), "Precondition: window is shown.");

        ui.Invoke(() =>
        {
            var close = CloseButton(window);
            Assert.NotNull(close);
            close!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, close));
        });

        Assert.False(ui.Invoke(() => window.IsVisible), "Win.Close must close AboutWindow like the system close did.");
    }

    private static Button? CloseButton(Window window)
    {
        return Self(window)
            .OfType<Button>()
            .FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == "Win.Close");
    }

    private static IEnumerable<DependencyObject> Self(DependencyObject node)
    {
        yield return node;
        foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            foreach (var nested in Self(child))
                yield return nested;
    }
}
