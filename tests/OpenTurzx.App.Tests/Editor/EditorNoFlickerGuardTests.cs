// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Linq;
using System.Windows;
using System.Windows.Threading;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Views;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// S15 P12 guard: opening the editor must not flash the sample panel (it stays Collapsed until the toggle is invoked).
[Collection("Views")]
public class EditorNoFlickerGuardTests
{
    private sealed class GuardClock : IEditorClock { public System.DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, System.TimeSpan.Zero); }

    private static FrameworkElement? FindId(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && System.Windows.Automation.AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var c in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var h = FindId(c, id);
            if (h is not null) return h;
        }
        return null;
    }

    [Fact]
    public void Opening_editor_keeps_sample_panel_collapsed()
    {
        using var ui = new UiSession();
        var doc = new EditorDocument(new OpenThemeDocument { Name = "Guard", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new GuardClock());
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { opener.OpenTheme("Alpha"); return true; });
        var w = ui.Invoke(() => opener.Windows.ToList()).Single();
        try
        {
            var before = ui.Invoke(() => FindId(w, "Edt.Sample.Panel")?.Visibility);
            Assert.Equal(Visibility.Collapsed, before);
            var after = ui.Invoke(() =>
            {
                w.Left = StudioTestHost.OffscreenCoord;
                w.Top = StudioTestHost.OffscreenCoord;
                w.Show();
                w.UpdateLayout();
                w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                return FindId(w, "Edt.Sample.Panel")?.Visibility;
            });
            Assert.Equal(Visibility.Collapsed, after);
        }
        finally
        {
            ui.Invoke(() => { w.Close(); return true; });
        }
    }
}
