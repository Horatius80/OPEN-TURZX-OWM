// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T52 RED (manifest work/ceo/T52-manifest.md + CEO decisions): two separate toolbar toggles.
// Edt.Tb.Data.SampleToggle = sample DATA (VM SampleData, default ON, OFF -> HideData on the render data).
// Edt.Tb.Data.SamplePanel  = floating sample panel (icon-only, glyph U+E9E9 in Studio.IconFont), independent of SampleData.
// Render-data seam (binding note): EditorWindow must expose the IRenderData it passed to the last
// _renderer.Render call as a member named LastRenderData (property or field, any visibility).
[Collection("Views")]
public class T52SampleToggleSplitTests
{
    private const string DataId = "Edt.Tb.Data.SampleToggle";
    private const string PanelBtnId = "Edt.Tb.Data.SamplePanel";
    private const string PanelId = "Edt.Sample.Panel";

    private static void Idle(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static (EditorWindow W, EditorViewModel Vm) Open(UiSession ui)
    {
        var editor = new EditorWindowOpener(() => null, _ => Doc(), () => Doc(), new FakeDialogService()) { BeforeShow = UiSession.PlaceOffscreen };
        ui.Invoke(() => { editor.OpenTheme("Alpha"); return true; });
        var w = Assert.Single(ui.Invoke(() => editor.Windows.ToList()));
        var vm = ui.Invoke(() => w.DataContext as EditorViewModel);
        Assert.NotNull(vm);
        return (w, vm!);
    }

    private static EditorDocument Doc() =>
        new(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 1920, Height = 480 } }, new Fixed());

    private sealed class Fixed : IEditorClock { public DateTimeOffset UtcNow => new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero); }

    private static ToggleButton? Btn(UiSession ui, EditorWindow w, string id) =>
        ui.Invoke(() => LayoutChecker.Descendants(w).OfType<ToggleButton>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == id));

    private static void Click(UiSession ui, EditorWindow w, string id)
    {
        var b = Btn(ui, w, id);
        Assert.NotNull(b);
        ui.Invoke(() => { b!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Idle(w); return true; });
    }

    private static Visibility? PanelVis(UiSession ui, EditorWindow w) =>
        ui.Invoke(() => LayoutChecker.Descendants(w).OfType<FrameworkElement>().FirstOrDefault(e => AutomationProperties.GetAutomationId(e) == PanelId)?.Visibility);

    private static bool PanelOpen(UiSession ui, EditorWindow w) => PanelVis(ui, w) == Visibility.Visible;

    private static object? RenderData(UiSession ui, EditorWindow w) =>
        ui.Invoke(() =>
        {
            const BindingFlags F = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var p = typeof(EditorWindow).GetProperty("LastRenderData", F);
            var f = typeof(EditorWindow).GetField("LastRenderData", F);
            Assert.True(p is not null || f is not null, "EditorWindow must expose LastRenderData (IRenderData of the last canvas render)");
            return p is not null ? p.GetValue(w) : f!.GetValue(w);
        });

    private static bool Hidden(object? data) => data is OptionsRenderData o && o.Options.HideData;

    [Fact]
    public void Toolbar_HasTwoSeparateToggles_InOrder()
    {
        using var ui = new UiSession();
        var (w, _) = Open(ui);
        var data = Btn(ui, w, DataId);
        var panel = Btn(ui, w, PanelBtnId);
        Assert.NotNull(data);
        Assert.NotNull(panel);
        Assert.NotSame(data, panel);
        var nameP = ui.Invoke(() => AutomationProperties.GetName(panel!));
        Assert.False(string.IsNullOrWhiteSpace(nameP), "panel button needs a localised name");
        Assert.NotEqual(ui.Invoke(() => AutomationProperties.GetName(data!)), nameP);
        var order = ui.Invoke(() => LayoutChecker.Descendants(w).OfType<ButtonBase>().Select(b => AutomationProperties.GetAutomationId(b)).ToList());
        int i = order.IndexOf(DataId), j = order.IndexOf(PanelBtnId), k = order.IndexOf("Edt.Tb.Data.Preview");
        Assert.True(i >= 0 && j == i + 1 && k == j + 1, $"order Sample,SamplePanel,Preview got {i},{j},{k}");
    }

    [Fact]
    public void PanelButton_Glyph_E9E9_InStudioIconFont()
    {
        using var ui = new UiSession();
        var (w, _) = Open(ui);
        var panel = Btn(ui, w, PanelBtnId);
        Assert.NotNull(panel);
        var tb = ui.Invoke(() => LayoutChecker.Descendants(panel!).OfType<TextBlock>().FirstOrDefault(t => t.Text.Length == 1 && t.Text[0] >= ''));
        Assert.NotNull(tb);
        Assert.Equal('', ui.Invoke(() => tb!.Text[0]));
        Assert.Equal("Segoe Fluent Icons, Segoe MDL2 Assets", ui.Invoke(() => tb!.FontFamily.Source));
    }

    [Fact]
    public void NewEditor_SampleDataOn_PanelClosed_DataToggleChecked()
    {
        using var ui = new UiSession();
        var (w, vm) = Open(ui);
        Assert.True(ui.Invoke(() => vm.SampleData), "old default: sample data ON");
        Assert.True(ui.Invoke(() => Btn(ui, w, DataId)!.IsChecked == true));
        Assert.False(ui.Invoke(() => Btn(ui, w, PanelBtnId)!.IsChecked == true));
        Assert.False(PanelOpen(ui, w));
    }

    [Fact]
    public void DataToggle_FlipsSampleData_DoesNotOpenPanel()
    {
        using var ui = new UiSession();
        var (w, vm) = Open(ui);
        Click(ui, w, DataId);
        Assert.False(ui.Invoke(() => vm.SampleData));
        Assert.False(ui.Invoke(() => Btn(ui, w, DataId)!.IsChecked == true));
        Assert.False(PanelOpen(ui, w), "SampleToggle no longer opens the panel");
        Click(ui, w, DataId);
        Assert.True(ui.Invoke(() => vm.SampleData));
        Assert.False(PanelOpen(ui, w));
    }

    [Fact]
    public void PanelToggle_OpensAndCloses_SampleDataUnchanged_BothDirections()
    {
        using var ui = new UiSession();
        var (w, vm) = Open(ui);
        Click(ui, w, PanelBtnId);
        Assert.True(PanelOpen(ui, w));
        Assert.True(ui.Invoke(() => Btn(ui, w, PanelBtnId)!.IsChecked == true));
        Assert.True(ui.Invoke(() => vm.SampleData));
        Click(ui, w, PanelBtnId);
        Assert.False(PanelOpen(ui, w));
        Assert.False(ui.Invoke(() => Btn(ui, w, PanelBtnId)!.IsChecked == true));
        Click(ui, w, DataId);
        Click(ui, w, PanelBtnId);
        Assert.True(PanelOpen(ui, w), "panel can open with sample data OFF");
        Assert.False(ui.Invoke(() => vm.SampleData));
    }

    [Fact]
    public void SampleOn_RenderData_NoHideData()
    {
        using var ui = new UiSession();
        var (w, _) = Open(ui);
        Click(ui, w, DataId);
        Click(ui, w, DataId);
        var d = RenderData(ui, w);
        Assert.NotNull(d);
        Assert.False(Hidden(d));
    }

    [Fact]
    public void SampleOff_RenderData_UsesHideData()
    {
        using var ui = new UiSession();
        var (w, _) = Open(ui);
        Click(ui, w, DataId);
        var d = RenderData(ui, w);
        Assert.IsType<OptionsRenderData>(d);
        Assert.True(((OptionsRenderData)d!).Options.HideData);
    }

    [Fact]
    public void PanelToggle_DoesNotChangeRenderHideData()
    {
        using var ui = new UiSession();
        var (w, _) = Open(ui);
        Click(ui, w, DataId);
        Click(ui, w, PanelBtnId);
        Assert.True(Hidden(RenderData(ui, w)));
    }
}
