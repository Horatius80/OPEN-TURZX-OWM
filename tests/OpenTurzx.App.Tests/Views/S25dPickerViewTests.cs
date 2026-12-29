// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App;
using OpenTurzx.App.Dialogs;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S25d per-card device picker view contract (docs/specs/S25d-sysinfo-device-picker.md, "View contract (CEO 2026-11-19)").
// RED on purpose: SysInfoView has no funnel buttons, hidden-count badges, popups, checklist items, reset links,
// empty-state lines and no sysinfo.fans.driverHint tooltip yet.
// Interaction only through UIA patterns (Invoke for buttons, Toggle for checklist items) on an off-screen 1140x800
// MainWindow (UiSession.ShowOffscreen). No input APIs, no screen capture.
// Storage disks used by the fixture: C -> "disk:1A2B3C4D", D -> "disk:2B3C4D5E", E -> "disk:3C4D5E6F".
[Collection("Views")]
[Trait("Category", "Views/S25d")]
public class S25dPickerViewTests
{
    private const string PageId = "SysInfo.Page";
    private const string StorageCardId = "SysInfo.Card.Storage";
    private const string FansCardId = "SysInfo.Card.Fans";
    private const string FilterPrefix = "SysInfo.Filter.";
    private const string BadgePrefix = "SysInfo.FilterBadge.";
    private const string PopupPrefix = "SysInfo.FilterPopup.";
    private const string ItemPrefix = "SysInfo.FilterItem.";
    private const string RowPrefix = "SysInfo.Row.";
    private const string ResetPrefix = "SysInfo.FilterReset.";
    private const string EmptyPrefix = "SysInfo.EmptyState.";
    private const string Storage = "Storage";
    private const string Fans = "Fans";
    private const string Network = "Network";
    private const double PopupGap = 8;
    private const double PopupWidth = 300;
    private const double PopupHeight = 150;
    private const string DiskA = "disk:1A2B3C4D";
    private const string DiskB = "disk:2B3C4D5E";
    private const string DiskC = "disk:3C4D5E6F";
    private const string DiskCName = "C: Test SSD C 1TB";
    private const string MinusSign = "−";
    private const string BadgeMinusOne = MinusSign + "1";
    private const string BadgeMinusTwo = MinusSign + "2";
    private const string BadgeMinusThree = MinusSign + "3";
    private const string TooltipTwoHidden = "Skryto: 2";
    private const string EmptyTextCs = "Všechna zařízení jsou skryta"; // lang key sysinfo.filter.allHidden (cs)
    private const string DriverHintCs =
        "Pro čtení ventilátorů je potřeba ovladač (LibreHardwareMonitor). Stažení a instalaci najdete v Nastavení.";

    // ---- 1. Three funnel buttons at the strip right end (Storage, Network, Fans) ----

    [Fact]
    public void Strips_ShowThreeFunnelButtons_ForStorageNetworkAndFans()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        var buttons = ui.Invoke(() => new[] { "Storage", "Network", "Fans" }
            .Select(c => Find(window, FilterPrefix + c))
            .ToList());

        Assert.Equal(3, buttons.Count);
        foreach (var button in buttons)
        {
            Assert.NotNull(button);
            Assert.IsAssignableFrom<ButtonBase>(button!);
        }
    }

    // ---- 2. Badge "−2" + tooltip "Skryto: 2" when two storage devices are unchecked ----

    [Fact]
    public void Badge_ShowsMinusTwoWithTooltip_WhenTwoDisksHidden()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskB)), "SysInfo.FilterItem for disk D not found");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskC)), "SysInfo.FilterItem for disk E not found");

        var badge = ui.Invoke(() => Find(window, BadgePrefix + Storage));
        Assert.NotNull(badge);
        Assert.Equal(Visibility.Visible, ui.Invoke(() => badge!.Visibility));
        Assert.Equal(BadgeMinusTwo, ui.Invoke(() => TextOf(badge!)));
        Assert.Equal(TooltipTwoHidden, ui.Invoke(() => ToolTipOf(badge!)));

        var radii = ui.Invoke(() => Descendants(badge!).OfType<Border>().Select(b => b.CornerRadius.TopLeft).ToList());
        Assert.Contains(3.0, radii);
    }

    // ---- 3. No badge when nothing is hidden ----

    [Fact]
    public void Badge_IsAbsentOrCollapsed_WhenNothingHidden()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        var filter = ui.Invoke(() => Find(window, FilterPrefix + Storage));
        Assert.NotNull(filter);

        var shown = ui.Invoke(() => BadgeVisible(window, Storage));
        Assert.False(shown);
    }

    // ---- 4. Popup lists one item per device with live value; unchecking an item hides its row ----

    [Fact]
    public void Popup_ListsOneItemPerDisk_WithLiveValue_AndUncheckHidesRow()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        var popup = ui.Invoke(() => Find(window, PopupPrefix + Storage));
        Assert.NotNull(popup);

        var itemIds = ui.Invoke(() => Descendants(popup!).OfType<FrameworkElement>()
            .Select(e => AutomationProperties.GetAutomationId(e))
            .Where(id => id.StartsWith(ItemPrefix, StringComparison.Ordinal))
            .ToList());
        Assert.Equal(
            new[] { ItemPrefix + DiskA, ItemPrefix + DiskB, ItemPrefix + DiskC }.OrderBy(x => x),
            itemIds.OrderBy(x => x));

        var itemA = ui.Invoke(() => Find(window, ItemPrefix + DiskA));
        Assert.NotNull(itemA);
        var itemTexts = ui.Invoke(() => TextBlocksOf(itemA!));
        Assert.Contains(DiskCName, itemTexts);
        // Live value in the popup item must equal the value text shown on the disk's row (same formatting).
        var rowA = ui.Invoke(() => Find(window, RowPrefix + DiskA));
        Assert.NotNull(rowA);
        var rowATexts = ui.Invoke(() => TextBlocksOf(rowA!));
        var liveValues = itemTexts.Where(t => t != DiskCName).ToList();
        Assert.NotEmpty(liveValues);
        Assert.Single(liveValues);
        Assert.Contains(liveValues[0], rowATexts);

        var rowBefore = ui.Invoke(() => Find(window, RowPrefix + DiskB));
        Assert.NotNull(rowBefore);
        Assert.Equal(ToggleState.On, ui.Invoke(() => StateOf(window, ItemPrefix + DiskB)));

        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskB)), "SysInfo.FilterItem for disk D not invokable");
        Assert.Equal(ToggleState.Off, ui.Invoke(() => StateOf(window, ItemPrefix + DiskB)));

        var rowAfter = ui.Invoke(() => Find(window, RowPrefix + DiskB));
        Assert.True(rowAfter is null || rowAfter.Visibility != Visibility.Visible, "row of unchecked disk D still visible");
        Assert.Equal(BadgeMinusOne, ui.Invoke(() => BadgeText(window, Storage)));
    }

    // ---- 5. Reset link restores automatic visibility ----

    [Fact]
    public void Reset_RestoresAuto_ClearsBadgeAndRechecksItems()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskB)), "SysInfo.FilterItem for disk D not found");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskC)), "SysInfo.FilterItem for disk E not found");
        Assert.Equal(BadgeMinusTwo, ui.Invoke(() => BadgeText(window, Storage)));

        Assert.True(ui.Invoke(() => ClickButton(window, ResetPrefix + Storage)), "SysInfo.FilterReset.Storage not found or not invokable");

        Assert.False(ui.Invoke(() => BadgeVisible(window, Storage)));
        Assert.Equal(ToggleState.On, ui.Invoke(() => StateOf(window, ItemPrefix + DiskA)));
        Assert.Equal(ToggleState.On, ui.Invoke(() => StateOf(window, ItemPrefix + DiskB)));
        Assert.Equal(ToggleState.On, ui.Invoke(() => StateOf(window, ItemPrefix + DiskC)));
    }

    // ---- 6. Empty-state line when every storage device is hidden ----

    [Fact]
    public void EmptyState_ShownWithText_WhenAllDisksHidden()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskA)), "SysInfo.FilterItem for disk C not found");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskB)), "SysInfo.FilterItem for disk D not found");
        Assert.True(ui.Invoke(() => ToggleItem(window, ItemPrefix + DiskC)), "SysInfo.FilterItem for disk E not found");
        Assert.Equal(BadgeMinusThree, ui.Invoke(() => BadgeText(window, Storage)));

        var empty = ui.Invoke(() => Find(window, EmptyPrefix + Storage));
        Assert.NotNull(empty);
        Assert.Equal(Visibility.Visible, ui.Invoke(() => empty!.Visibility));
        var text = ui.Invoke(() => string.Concat(TextBlocksOf(empty!)));
        Assert.Equal(EmptyTextCs, text);
    }

    // ---- 7. FANS strip title tooltip = sysinfo.fans.driverHint when there are no fan sensors ----

    [Fact]
    public void FansTitle_HasDriverHintTooltip_WhenNoFanSensors()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: false));

        var fans = ui.Invoke(() => Find(window, FansCardId));
        Assert.NotNull(fans);
        var tooltips = ui.Invoke(() => Descendants(fans!).OfType<FrameworkElement>()
            .Select(f => f.ToolTip)
            .OfType<string>()
            .ToList());
        Assert.Contains(DriverHintCs, tooltips);
    }

    // ---- helpers ----

    // ---- 5. Popup opens on the side with more space (USER 2026-11-19; CEO rule) ----
    // spaceAbove = funnel top (window coords) - 8; spaceBelow = window content height - funnel bottom - 8.
    // Open on the side with MORE space (tie -> below). Right edge aligned to funnel.
    // Callback: first point = chosen side, second point = other side.

    [Fact]
    public void Popup_StorageNearTopOfWindow_OpensBelowFunnel_RightAlignedToFunnel()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        var (above, below, target) = ui.Invoke(() => Geometry(window, Storage));
        Assert.True(below > above, $"precondition: Storage funnel should sit near top (spaceAbove {above}, spaceBelow {below})");

        var popup = OpenPopup(ui, window, Storage);
        var placements = PlacementsFor(ui, popup, target);
        Assert.Equal(new Point(target.Width - PopupWidth, target.Height), placements[0].Point);
        Assert.Equal(new Point(target.Width - PopupWidth, -PopupHeight), placements[1].Point);
    }

    [Fact]
    public void Popup_Fans_OpensOnSideWithMoreSpace_RightAlignedToFunnel()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));
        AssertOpensOnSideWithMoreSpace(ui, window, Fans);
    }

    [Fact]
    public void Popup_Network_OpensOnSideWithMoreSpace_RightAlignedToFunnel()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));
        AssertOpensOnSideWithMoreSpace(ui, window, Network);
    }

    [Fact]
    public void Popup_ManyDisks_StaysInsideChosenSideSpace_WithScrollViewer()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 20, adapters: 2, withFans: true));

        var (above, below, _) = ui.Invoke(() => Geometry(window, Storage));
        var expectAbove = above > below; // tie -> below
        var chosenSpace = expectAbove ? above : below;
        OpenPopup(ui, window, Storage);

        var frame = ui.Invoke(() =>
        {
            window.UpdateLayout();
            return Find(window, PopupPrefix + Storage);
        });
        Assert.NotNull(frame);
        var frameHeight = ui.Invoke(() => frame!.ActualHeight);
        Assert.True(frameHeight > 0, "SysInfo.FilterPopup.Storage has no layout height");
        Assert.True(frameHeight <= chosenSpace,
            $"popup height {frameHeight} exceeds chosen-side space {chosenSpace} (spaceAbove {above}, spaceBelow {below})");

        var hasAutoScroll = ui.Invoke(() => Descendants(frame!).OfType<ScrollViewer>()
            .Any(sv => sv.VerticalScrollBarVisibility == ScrollBarVisibility.Auto));
        Assert.True(hasAutoScroll, "no ScrollViewer (VerticalScrollBarVisibility Auto) inside SysInfo.FilterPopup.Storage");
    }

    // ---- 8. Checkbox = effective visibility: all Auto + all active -> checked; auto-hidden (fan 0 RPM) -> unchecked ----

    [Fact]
    public void Checkbox_ShowsEffectiveVisibility_WhenAllAuto()
    {
        using var ui = new UiSession();
        var src = Fixture(disks: 3, adapters: 2, withFans: true);
        src.Set("fan.case2", 0); // inactive fan -> auto-hidden
        var (window, _) = ShowPage(ui, src);

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        var storage = ui.Invoke(() => ItemStates(window, PopupPrefix + Storage));
        Assert.Equal(3, storage.Count);
        Assert.All(storage, s => Assert.True(s.Checked == true, $"{s.Id} IsChecked={s.Checked} (all disks active, Auto)"));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Fans)), "SysInfo.Filter.Fans not found or not invokable");
        var fans = ui.Invoke(() => ItemStates(window, PopupPrefix + Fans));
        Assert.True(fans.Count > 1, "no fan items in SysInfo.FilterPopup.Fans");
        var notChecked = fans.Where(s => s.Checked != true).ToList();
        Assert.True(notChecked.Count == 1,
            $"expected only the 0 RPM fan unchecked, got {notChecked.Count}: {string.Join(", ", notChecked.Select(n => n.Id + "=" + n.Checked))}");
        Assert.Equal(false, notChecked[0].Checked);
    }

    // ---- 8b. Popup is built at view build (before telemetry); after telemetry + open, the user must see the effective state ----

    [Fact]
    public void Checkbox_StaleAtBuild_ShowsActiveFansAfterTelemetry_WhenPopupOpened()
    {
        using var ui = new UiSession();
        var src = Fixture(disks: 3, adapters: 2, withFans: true);
        SetFans(src, 0); // inactive at view build -> fan popup items built unchecked
        var (window, tick) = ShowPage(ui, src);

        ui.Invoke(() =>
        {
            SetFans(src, 1000); // devices become active
            tick.Fire();
            window.UpdateLayout();
            return true;
        });

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Fans)), "SysInfo.Filter.Fans not found or not invokable");
        var fans = ui.Invoke(() => ItemStates(window, PopupPrefix + Fans));
        Assert.True(fans.Count > 1, "no fan items in SysInfo.FilterPopup.Fans");
        Assert.All(fans, f => Assert.True(f.Checked == true, $"{f.Id} IsChecked={f.Checked} (fan is active now, Auto)"));
    }

    // ---- 7. Checked popup checkbox draws a visible tick in Light and Dark (S25d dark tick bug) ----

    [Fact]
    public void FilterPopup_CheckedItemTick_IsVisible_InLightAndDark()
    {
        // Light first: a Dark failure with a passing Light proves the Light tick passed.
        foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
        {
            var (ratio, tick, box) = MaxTickContrast(mode);
            Assert.True(ratio >= 3.0, $"{mode}: tick contrast {ratio:F2} (tick #{tick} on box #{box})");
        }
    }

    private static readonly string[] FanKeys ={ "cpu.fan", "gpu.fan", "fan.cpuopt", "fan.pump", "fan.case1", "fan.case2" };

    private static void SetFans(FakeSysInfoSource src, int rpm)
    {
        foreach (var key in FanKeys)
        {
            src.Set(key, rpm);
        }
    }

    // ---- 9. Fan item label = the card row label (SysInfo.Row.<id>), not the raw key ----

    [Fact]
    public void FanItemLabel_EqualsCardRowLabel_NotRawKey()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Fans)), "SysInfo.Filter.Fans not found or not invokable");
        var items = ui.Invoke(() =>
        {
            var popup = Find(window, PopupPrefix + Fans);
            return popup is null
                ? new List<(string Key, string? Name, bool HasRow, List<string> RowTexts)>()
                : ItemsOf(popup).Select(c =>
                {
                    var key = AutomationProperties.GetAutomationId(c).Substring(ItemPrefix.Length);
                    var name = Descendants(c).OfType<TextBlock>().Where(t => Grid.GetColumn(t) == 0).Select(t => t.Text).FirstOrDefault();
                    var row = Find(window, RowPrefix + key);
                    var rowTexts = row is null
                        ? new List<string>()
                        : Descendants(row).OfType<TextBlock>().Where(t => t.Visibility == Visibility.Visible).Select(t => t.Text).ToList();
                    return (Key: key, Name: name, HasRow: row is not null, RowTexts: rowTexts);
                }).ToList();
        });

        Assert.NotEmpty(items);
        foreach (var item in items)
        {
            Assert.True(item.HasRow, $"no card row SysInfo.Row.{item.Key} for fan item {item.Key}");
            Assert.NotEqual(item.Key, item.Name);
            Assert.Contains(item.Name, item.RowTexts);
        }
    }

    // ---- 10. Scrollbar has its own column: with 20 disks no value reaches past the ScrollViewer viewport ----

    [Fact]
    public void Scrollbar_NeverCoversValues_WithTwentyDisks()
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 20, adapters: 2, withFans: true));

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        var metrics = ui.Invoke(() =>
        {
            window.UpdateLayout();
            var frame = Find(window, PopupPrefix + Storage);
            var scroll = frame is null ? null : Descendants(frame).OfType<ScrollViewer>().FirstOrDefault();
            if (frame is null || scroll is null)
            {
                return (Viewport: 0.0, ScrollLeft: double.NaN, Rights: new List<(string Id, double Right)>());
            }

            scroll.UpdateLayout();
            var rights = ItemsOf(frame).Select(c =>
            {
                var value = Descendants(c).OfType<TextBlock>().First(t => Grid.GetColumn(t) == 1);
                var p = value.TransformToAncestor(scroll).Transform(new Point(value.ActualWidth, 0));
                return (Id: AutomationProperties.GetAutomationId(c), Right: p.X);
            }).ToList();
            // Real app theme (ThemeManager.Apply -> Themes/Controls.xaml global ScrollViewer style) is applied by ShowPage.
            var sb = Descendants(scroll).OfType<ScrollBar>().FirstOrDefault(b => b.Orientation == Orientation.Vertical);
            var sbLeft = sb is null || sb.Visibility != Visibility.Visible
                ? double.NaN
                : sb.TransformToAncestor(scroll).Transform(new Point(0, 0)).X;
            return (Viewport: scroll.ViewportWidth, ScrollLeft: sbLeft, Rights: rights);
        });

        Assert.True(metrics.Viewport > 0, "no ScrollViewer with a viewport inside SysInfo.FilterPopup.Storage");
        Assert.Equal(20, metrics.Rights.Count);
        Assert.False(double.IsNaN(metrics.ScrollLeft),
            "no visible vertical ScrollBar inside SysInfo.FilterPopup.Storage (20 disks must overflow)");
        foreach (var r in metrics.Rights)
        {
            Assert.True(r.Right <= metrics.Viewport,
                $"{r.Id}: value right edge {r.Right} beyond viewport {metrics.Viewport} (scrollbar covers value)");
            Assert.True(r.Right <= metrics.ScrollLeft,
                $"{r.Id}: value right edge {r.Right} beyond visible ScrollBar left edge {metrics.ScrollLeft} (scrollbar overlays value)");
        }
    }

    private static List<CheckBox> ItemsOf(DependencyObject root) =>
        Descendants(root).OfType<CheckBox>().Where(c => AutomationProperties.GetAutomationId(c).StartsWith(ItemPrefix, StringComparison.Ordinal)).ToList();

    private static List<(string Id, bool? Checked)> ItemStates(Window window, string popupId)
    {
        var popup = Find(window, popupId);
        return popup is null
            ? new List<(string Id, bool? Checked)>()
            : ItemsOf(popup).Select(c => (Id: AutomationProperties.GetAutomationId(c), Checked: c.IsChecked)).ToList();
    }

    private static void AssertOpensOnSideWithMoreSpace(UiSession ui, Window window, string card)
    {
        var (above, below, target) = ui.Invoke(() => Geometry(window, card));
        var expectAbove = above > below; // tie -> below
        var chosenY = expectAbove ? -PopupHeight : target.Height;
        var otherY = expectAbove ? target.Height : -PopupHeight;

        var popup = OpenPopup(ui, window, card);
        var placements = PlacementsFor(ui, popup, target);
        Assert.True(placements[0].Point.Y == chosenY,
            $"{card}: spaceAbove {above}, spaceBelow {below}; first point Y {placements[0].Point.Y}, expected {chosenY}");
        Assert.Equal(target.Width - PopupWidth, placements[0].Point.X);
        Assert.Equal(otherY, placements[1].Point.Y);
        Assert.Equal(target.Width - PopupWidth, placements[1].Point.X);
    }

    private static Popup OpenPopup(UiSession ui, Window window, string card)
    {
        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + card)), $"SysInfo.Filter.{card} not found or not invokable");
        var popup = ui.Invoke(() => Find(window, PopupPrefix + card)?.Parent as Popup);
        Assert.NotNull(popup);
        return popup!;
    }

    private static CustomPopupPlacement[] PlacementsFor(UiSession ui, Popup popup, Size target)
    {
        Assert.Equal(PlacementMode.Custom, ui.Invoke(() => popup.Placement));
        var callback = ui.Invoke(() => popup.CustomPopupPlacementCallback);
        Assert.NotNull(callback);
        var placements = ui.Invoke(() => callback!(new Size(PopupWidth, PopupHeight), target, new Point(0, 0)));
        Assert.Equal(2, placements.Length);
        return placements;
    }

    // Funnel geometry in window coordinates: (spaceAbove, spaceBelow, funnel size).
    private static (double Above, double Below, Size Target) Geometry(Window window, string card)
    {
        var funnel = Find(window, FilterPrefix + card);
        Assert.NotNull(funnel);
        var r = funnel!.TransformToAncestor(window).TransformBounds(new Rect(0, 0, funnel.ActualWidth, funnel.ActualHeight));
        var contentHeight = (window.Content as FrameworkElement)?.ActualHeight ?? window.ActualHeight;
        return (r.Top - PopupGap, contentHeight - r.Bottom - PopupGap, new Size(funnel.ActualWidth, funnel.ActualHeight));
    }

    private static bool ClickButton(Window window, string id)
    {
        var el = Find(window, id);
        var invoke = el is null ? null : UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        if (invoke is null)
        {
            return false;
        }

        invoke.Invoke();
        window.UpdateLayout();
        return true;
    }

    private static bool ToggleItem(Window window, string id)
    {
        var el = Find(window, id);
        var toggle = el is null ? null : UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
        if (toggle is null)
        {
            return false;
        }

        toggle.Toggle();
        window.UpdateLayout();
        return true;
    }

    private static ToggleState? StateOf(Window window, string id)
    {
        var el = Find(window, id);
        var toggle = el is null ? null : UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Toggle) as IToggleProvider;
        return toggle?.ToggleState;
    }

    // Same mechanism as S25bSysInfoLayoutTests.UseCsLanguage: shipped lang dir, Setting = cs.
    private static void UseCsLanguage()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        InfoLoc.Shared = new LocalizationService(
            new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
    }

    private static FrameworkElement? BadgeOf(Window window, string card) => Find(window, BadgePrefix + card);

    private static bool BadgeVisible(Window window, string card)
    {
        var badge = BadgeOf(window, card);
        return badge is not null && badge.Visibility == Visibility.Visible;
    }

    private static string? BadgeText(Window window, string card)
    {
        var badge = BadgeOf(window, card);
        return badge is null ? null : string.Concat(TextBlocksOf(badge));
    }

    private static string? ToolTipOf(DependencyObject d) =>
        Descendants(d).OfType<FrameworkElement>().Select(f => f.ToolTip).OfType<string>().FirstOrDefault();

    private static string TextOf(DependencyObject d) => string.Concat(TextBlocksOf(d));

    private static List<string> TextBlocksOf(DependencyObject d) =>
        Descendants(d).OfType<TextBlock>().Select(t => t.Text).ToList();

    private static FrameworkElement? Find(DependencyObject root, string id) =>
        Descendants(root).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == id);

    // Logical + visual walk; also descends into Popup.Child so popup-hosted checklist items are reachable.
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var seen = new HashSet<DependencyObject>();
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (!seen.Add(d))
            {
                continue;
            }

            yield return d;
            foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
            {
                stack.Push(child);
            }

            if (d is Visual v)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(v); i++)
                {
                    stack.Push(VisualTreeHelper.GetChild(v, i));
                }
            }

            if (d is Popup p && p.Child is { } popupChild)
            {
                stack.Push(popupChild);
            }
        }
    }

    // Opens the Storage popup and returns the best tick-vs-box WCAG contrast of the checked item (disk C) in the given mode.
    // Tick = visible Path with a SolidColorBrush Fill/Stroke inside the CheckBox template; box = nearest ancestor Border
    // with a SolidColorBrush Background. Returns ratio 0 and "none" when no tick candidate exists.
    private static (double Ratio, string Tick, string Box) MaxTickContrast(ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, _) = ShowPage(ui, Fixture(disks: 3, adapters: 2, withFans: true), mode);

        Assert.True(ui.Invoke(() => ClickButton(window, FilterPrefix + Storage)), "SysInfo.Filter.Storage not found or not invokable");
        return ui.Invoke(() => TickContrast(window, ItemPrefix + DiskA));
    }

    private static (double Ratio, string Tick, string Box) TickContrast(Window window, string id)
    {
        var cb = CheckBoxOf(window, id);
        Assert.NotNull(cb);
        Assert.True(cb!.IsChecked == true, $"{id} is not checked (IsChecked={cb.IsChecked})");
        cb.ApplyTemplate();

        var best = (Ratio: 0.0, Tick: "none", Box: "none");
        foreach (var shape in VisualDescendants(cb).OfType<System.Windows.Shapes.Path>())
        {
            if (shape.Visibility != Visibility.Visible)
            {
                continue;
            }

            var tick = SolidColorOf(shape.Fill) ?? SolidColorOf(shape.Stroke);
            if (tick is null)
            {
                continue;
            }

            var boxBorder = AncestorBoxBorder(shape);
            var box = boxBorder is null ? null : SolidColorOf(boxBorder.Background);
            if (box is null)
            {
                continue;
            }

            var ratio = ContrastRatio(tick.Value, box.Value);
            if (ratio > best.Ratio)
            {
                best = (ratio, ArgbHex(tick.Value), ArgbHex(box.Value));
            }
        }
        return best;
    }

    private static CheckBox? CheckBoxOf(Window window, string id)
    {
        var el = Find(window, id);
        return el as CheckBox ?? (el is null ? null : Descendants(el).OfType<CheckBox>().FirstOrDefault());
    }

    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in VisualDescendants(child))
            {
                yield return d;
            }
        }
    }

    private static Border? AncestorBoxBorder(DependencyObject d)
    {
        for (DependencyObject? p = VisualTreeHelper.GetParent(d); p is not null; p = VisualTreeHelper.GetParent(p))
        {
            if (p is Border b && SolidColorOf(b.Background) is not null)
            {
                return b;
            }
        }
        return null;
    }

    private static Color? SolidColorOf(Brush? brush) => (brush as SolidColorBrush)?.Color;

    // WCAG 2.x contrast ratio between two sRGB colours (alpha ignored).
    private static double ContrastRatio(Color a, Color b)
    {
        var la = RelativeLuminance(a);
        var lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    private static string ArgbHex(Color c) => $"{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static (Window Window, FakeTick Tick) ShowPage(UiSession ui, FakeSysInfoSource src, ThemeMode mode = ThemeMode.Light)
    {
        var devices = new[] { new DeviceInfo("dev-1", "Panel A", DeviceConnectionState.Connected, 0) };
        var tick = new FakeTick();
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(
                new DeviceListViewModel(new FakeDeviceSource(devices), new FakeDialogService()),
                new ThemeLibraryViewModel(new FakeDeviceSource(devices), new FakeThemeLibrary(), new FakeDialogService()),
                new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService()),
                new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService()))
            { Width = 1140, Height = 800 };
            OpenTurzx.App.Shell.ThemeManager.Apply(mode, w.Resources);
            w.DeviceVisibilityStore = new FakeSettings();
            // Force cs so cs strings (empty state, driver hint) are deterministic; must precede AttachInfo.
            UseCsLanguage();
            w.AttachInfo(src, tick);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.SysInfo");
        ui.Invoke(() =>
        {
            tick.Fire();
            window.UpdateLayout();
            return true;
        });
        Assert.NotNull(ui.Invoke(() => Find(window, PageId)));
        return (window, tick);
    }

    // Base telemetry (CPU, GPU, RAM); storage disks, network adapters and fan sensors are injected by Fixture().
    private static FakeSysInfoSource Fixture(int disks, int adapters, bool withFans)
    {
        var s = new FakeSysInfoSource();
        s.Set("cpu.model.full", "AMD Ryzen 9 9950X 16-Core Processor");
        s.Set("cpu.model", "Ryzen 9 9950X");
        s.Set("cpu.load", 3);
        s.Set("cpu.clock", 4136);
        s.Set("cpu.temp", 47);

        s.Set("gpu.model.full", "NVIDIA GeForce RTX 4080 SUPER");
        s.Set("gpu.load", 0);
        s.Set("gpu.clock", 2595);
        s.Set("gpu.temp", 31);
        s.Set("gpu.power", 58);
        s.Set("gpu.mem.used", 2048);
        s.Set("gpu.mem.free", 6144);

        s.Set("ram.total.gb", 16);
        s.Set("ram.used.gb", 24.8);
        s.Set("ram.modules", "4× G.SKILL 16 GB DDR5 3600 {rated:6000}");

        if (withFans)
        {
            s.Set("cpu.fan", 1180);
            s.Set("gpu.fan", 1100);
            s.Set("fan.cpuopt", 1250);
            s.Set("fan.pump", 2650);
            s.Set("fan.case1", 820);
            s.Set("fan.case2", 815);
        }

        string[] serials = { "1A2B3C4D", "2B3C4D5E", "3C4D5E6F" };
        for (int i = 0; i < disks; i++)
        {
            var letter = ((char)('C' + i)).ToString();
            s.Drives.Add(letter);
            var serial = i < serials.Length ? serials[i] : $"{0xB0000000u + (uint)i:X8}";
            s.Set("disk.info", $"Test SSD {letter} 1TB|NVMe|1000204886016|{i + 1}|{serial}", letter);
            s.Set("disk.temp", 35 + i, (i + 1).ToString());
            s.Set("disk.volume.used", 40 + i, letter);
        }

        var names = Enumerable.Range(1, adapters).Select(n => $"Adapter {n}").ToArray();
        s.Set("net.adapters", string.Join("\n", names.Select((name, idx) =>
            name + "|Ethernet|2500000000|{1000000" + (idx + 1) + "-0000-0000-0000-000000000000}|00112233445" + (idx + 1))));
        for (int i = 0; i < names.Length; i++)
        {
            s.Set("net.down", 100 + i * 10, names[i]);
            s.Set("net.up", 10 + i, names[i]);
        }

        return s;
    }

    private sealed class FakeSettings : IAppSettingsStore
    {
        private readonly Dictionary<string, string> _values = new();

        public int WriteCount { get; private set; }

        public string? Read(string key) => _values.TryGetValue(key, out var v) ? v : null;

        public void Write(string key, string value)
        {
            _values[key] = value;
            WriteCount++;
        }
    }

    private sealed class FakeSysInfoSource : IInfoTelemetrySource
    {
        private readonly Dictionary<string, object?> _values = new();

        public List<string> Drives { get; } = new();
        public bool SafeMode { get; set; }
        public bool Fahrenheit { get; set; }
        IReadOnlyList<string> IInfoTelemetrySource.FixedDrives => Drives;

        public void Set(string key, object? value, string sub = "") => _values[key + "|" + sub] = value;

        public object? Get(string key, string sub = "") =>
            _values.TryGetValue(key + "|" + sub, out var v) ? v : null;

        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }

    private sealed class FakeTick : IUiTick
    {
        public event EventHandler? Tick;

        public void Fire() => Tick?.Invoke(this, EventArgs.Empty);
    }
}
