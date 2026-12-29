// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S14 U11 (RED). Spec docs/specs/S14-visual-design.md sec 2.3 (Device: cards, live preview card, grouped detail).
// Tier-1 per R1: off-screen non-activating window on an STA dispatcher, read through the WPF visual tree.
// Fakes reused from DeviceViewTests helpers. No input emulation.
[Collection("Views")]
public class S14DeviceStyleTests
{
    // 88inch sample panel is 480x1920 (portrait).
    private const double PanelAspect = 480d / 1920d;

    private static readonly string[] PrimaryDetailIds =
    {
        "DevDetail.Name",
        "DevDetail.Brightness",
        "DevDetail.Sleep.Enabled",
        "DevDetail.Display.Rotation",
        "DevDetail.Theme.Active",
        "DevDetail.Schedule",
    };

    // S09 Dev.* and Preview.Live ids that must survive the S14 restyle unchanged.
    private static readonly string[] S09DeviceIds =
    {
        "Dev.List",
        "Dev.Row.0",
        "Dev.Row.0.Name",
        "Dev.Row.0.State",
        "Dev.Row.0.Select",
        "Preview.Live",
        "Preview.Live.State",
    };

    [Fact]
    public void S14_U11_DeviceRows_AreCardsWithNameAndStatusChip()
    {
        using var ui = new UiSession();
        var (window, _) = DeviceViewTests.ShowDevices(ui, Sample());

        var r = ui.Invoke(() =>
        {
            var card = window.TryFindResource("Style.Card") as Style;
            var chip = window.TryFindResource("Style.Chip") as Style;
            var name = DeviceViewTests.FindElement(window, "Dev.Row.0.Name");
            var state = DeviceViewTests.FindElement(window, "Dev.Row.0.State");
            return (
                CardExists: card is not null,
                ChipExists: chip is not null,
                NameFound: name is not null,
                StateFound: state is not null,
                NameInCard: name is not null && HasAncestorStyle(name, card),
                StateInChip: state is not null && HasAncestorStyle(state, chip));
        });

        Assert.True(r.CardExists, "Style.Card must resolve in window resources (S14 2.2).");
        Assert.True(r.ChipExists, "Style.Chip must resolve in window resources (S14 2.2).");
        Assert.True(r.NameFound && r.StateFound, "Dev.Row.0.Name and Dev.Row.0.State must exist.");
        Assert.True(r.NameInCard, "Device row name must sit inside a Style.Card card (S14 2.3 device cards).");
        Assert.True(r.StateInChip, "Device row status must be a Style.Chip chip (S14 2.3 device cards).");
    }

    [Fact]
    public void S14_U11_LivePreview_SitsInCardWithPanelAspectRatio()
    {
        using var ui = new UiSession();
        var (window, list) = DeviceViewTests.ShowDevices(ui, Sample());
        ui.Invoke(() => { list.Select(0); return true; });

        var r = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var card = window.TryFindResource("Style.Card") as Style;
            var preview = DeviceViewTests.FindElement(window, "Preview.Live");
            return (
                Found: preview is not null,
                Width: preview?.ActualWidth ?? 0d,
                Height: preview?.ActualHeight ?? 0d,
                InCard: preview is not null && HasAncestorStyle(preview, card));
        });

        Assert.True(r.Found, "Preview.Live must exist on the device page.");
        Assert.True(r.Width > 0 && r.Height > 0, "Preview.Live must be laid out with non-zero size.");
        Assert.True(r.InCard, "Live preview must sit inside a Style.Card card (S14 2.3).");
        var ratio = r.Width / r.Height;
        Assert.True(
            Math.Abs(ratio - PanelAspect) / PanelAspect <= 0.02,
            $"Preview aspect {ratio:F4} must match 480x1920 panel ({PanelAspect:F4}) within 2% (S14 2.3).");
    }

    [Fact]
    public void S14_U11_DetailForm_GroupedIntoSectionHeaderCards()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = DeviceViewTests.ShowBoundDetail(ui, DeviceViewTests.BoundSettings(sleep: true));

        var r = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var host = window.FindName("DetailHost") as ContentControl;
            var header = window.TryFindResource("Style.SectionHeader") as Style;
            var card = window.TryFindResource("Style.Card") as Style;
            var headers = host is null
                ? new List<TextBlock>()
                : Descendants<TextBlock>(host).Where(t => HasStyle(t.Style, header)).ToList();
            return (
                Found: host is not null,
                Headers: headers.Count,
                Carded: headers.Count(t => HasAncestorStyle(t, card)));
        });

        Assert.True(r.Found, "DetailHost must exist on the device page.");
        Assert.True(r.Headers >= 3, $"Detail form must have >= 3 Style.SectionHeader sections (Display, Power, Themes); found {r.Headers}.");
        Assert.Equal(r.Headers, r.Carded);
    }

    [Fact]
    public void S14_U11_DevicePage_Renders1000x640WithoutClippingPrimaryControls()
    {
        using var ui = new UiSession();
        var (window, _, _, _, _) = DeviceViewTests.ShowBoundDetail(ui, DeviceViewTests.BoundSettings(sleep: true));

        // S09 WIN-FIX clip rule: an element outside the window is OK only when it sits inside a
        // vertical ScrollViewer whose content extent lets the user reach it (needed offset <= ScrollableHeight).
        var rects = ui.Invoke(() =>
        {
            window.Width = 1000;
            window.Height = 640;
            window.UpdateLayout();
            var result = new List<(string Id, bool Found, bool Visible, Rect Bounds, bool Reachable)>();
            foreach (var id in PrimaryDetailIds)
            {
                var el = DeviceViewTests.FindElement(window, id);
                if (el is null)
                {
                    result.Add((id, false, false, Rect.Empty, false));
                    continue;
                }

                var bounds = el.TransformToAncestor(window)
                    .TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                var inWindow = bounds.Left >= -0.5 && bounds.Top >= -0.5 && bounds.Right <= 1000.5 && bounds.Bottom <= 640.5;
                result.Add((id, true, el.IsVisible && el.ActualWidth > 0 && el.ActualHeight > 0, bounds,
                    inWindow || IsReachableByVerticalScroll(el)));
            }

            return result;
        });

        Assert.Equal(PrimaryDetailIds.Length, rects.Count);
        foreach (var (id, found, visible, bounds, reachable) in rects)
        {
            Assert.True(found, $"{id} must be present at 1000x640.");
            Assert.True(visible, $"{id} must be visible with non-zero size at 1000x640.");
            Assert.True(
                reachable,
                $"{id} is clipped at 1000x640 without a reachable vertical ScrollViewer: {bounds}.");
        }
    }

    // True when el lies under a vertical ScrollViewer and the scroll range covers its bottom edge.
    private static bool IsReachableByVerticalScroll(FrameworkElement el)
    {
        var sv = NearestScrollViewer(el);
        if (sv is null || sv.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) return false;
        var b = el.TransformToAncestor(sv).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        var neededOffset = b.Bottom + sv.VerticalOffset - sv.ActualHeight;
        return neededOffset <= sv.ScrollableHeight + 0.5;
    }

    private static ScrollViewer? NearestScrollViewer(DependencyObject d)
    {
        var p = VisualTreeHelper.GetParent(d);
        while (p is not null && p is not ScrollViewer) p = VisualTreeHelper.GetParent(p);
        return p as ScrollViewer;
    }

    [Fact]
    public void S14_U11_S09DeviceIds_StillPresentOnDevicePage()
    {
        using var ui = new UiSession();
        var (window, list) = DeviceViewTests.ShowDevices(ui, Sample());
        ui.Invoke(() => { list.Select(0); return true; });

        var ids = ui.Invoke(() => UiTree.Walk(window).Select(n => n.AutomationId).ToHashSet(StringComparer.Ordinal));

        Assert.Equal(S09DeviceIds.Length, S09DeviceIds.Length);
        foreach (var id in S09DeviceIds)
        {
            Assert.True(ids.Contains(id), $"S09 id {id} must still be present after S14 U11.");
        }
    }

    private static FakeDeviceSource Sample() =>
        new(new DeviceInfo("dev-1", "TURZX 88inch", DeviceConnectionState.Connected, 0));

    private static bool HasStyle(Style? style, Style? target)
    {
        if (target is null)
        {
            return false;
        }

        for (var s = style; s is not null; s = s.BasedOn)
        {
            if (ReferenceEquals(s, target))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAncestorStyle(DependencyObject start, Style? target)
    {
        for (var current = VisualTreeHelper.GetParent(start); current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement fe && HasStyle(fe.Style, target))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T hit)
            {
                yield return hit;
            }

            foreach (var inner in Descendants<T>(child))
            {
                yield return inner;
            }
        }
    }
}
