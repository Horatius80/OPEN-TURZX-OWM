// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Editor;

// T383 (T317 slice 2): editor SubBox (disk sub picker) next to BindingBox. Off-screen, no input emulation.
[Collection("Views")]
public sealed class DiskRebindSubPickerUiTests
{
    private static readonly PropertyInfo SubItemValueProp =
        typeof(EditorWindow).GetNestedType("SubItem", BindingFlags.NonPublic)!.GetProperty("Value")!;

    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    }

    private static EditorDocument Doc() =>
        new(new OpenThemeDocument { Name = "T383", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new FixedClock());

    private static string Ring(EditorDocument doc, string key, string sub)
    {
        OpenElement ring = ElementFactory.Create(doc, "ring")!;
        ring.Binding = new OpenBinding { Key = key, Sub = sub, Max = 100 };
        doc.Model.Elements = new System.Collections.Generic.List<OpenElement> { ring };
        doc.Selection.SelectOnly(ring.Id);
        return ring.Id;
    }

    private static Window Show(UiSession ui, EditorDocument doc, ThemeMode mode = ThemeMode.Dark)
    {
        var opener = new EditorWindowOpener(() => null, _ => doc, () => doc, new FakeDialogService())
        {
            BeforeShow = UiSession.PlaceOffscreen,
        };
        Window? w = null;
        ui.Invoke(() =>
        {
            opener.OpenTheme("t383");
            w = opener.Windows.Single();
            ThemeManager.Apply(mode, w.Resources);
            w.UpdateLayout();
        });
        return w!;
    }

    private static ComboBox SubBox(Window w) => (ComboBox)w.FindName("SubBox")!;
    private static TextBlock SubLabel(Window w) => (TextBlock)w.FindName("SubLabel")!;
    private static ComboBox BindingBox(Window w) => (ComboBox)w.FindName("BindingBox")!;
    private static string Val(object item) => (string)SubItemValueProp.GetValue(item)!;

    private static void SelectLayer(Window w, string id)
    {
        var list = (ListBox)w.FindName("LayersList");
        foreach (var item in list.Items.OfType<ListBoxItem>().ToList())
        {
            item.IsSelected = (string)item.Tag == id;
        }
    }

    // Edge 1a: disk.volume.used -> visible, 14 items C..P, selected == Sub.
    [Fact]
    public void VolumeUsed_SubBoxVisible_14ItemsCtoP_SelectedEqualsSub()
    {
        using var ui = new UiSession();
        var doc = Doc();
        Ring(doc, "disk.volume.used", "E");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            Assert.Equal(Visibility.Visible, box.Visibility);
            Assert.Equal(Visibility.Visible, SubLabel(w).Visibility);
            Assert.Equal(14, box.Items.Count);
            Assert.Equal("CDEFGHIJKLMNOP", string.Concat(box.Items.Cast<object>().Select(Val)));
            Assert.Equal("E", box.SelectedValue);
            w.Close();
            return true;
        });
    }

    // Edge 1b: disk.temp Sub "3" -> 10 items, item "3" selected.
    [Fact]
    public void DiskTemp_Sub3_TenItems_ThreeSelected()
    {
        using var ui = new UiSession();
        var doc = Doc();
        Ring(doc, "disk.temp", "3");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            Assert.Equal(Visibility.Visible, box.Visibility);
            Assert.Equal(10, box.Items.Count);
            Assert.Equal(Enumerable.Range(1, 10).Select(n => n.ToString()), box.Items.Cast<object>().Select(Val));
            Assert.Equal("3", box.SelectedValue);
            w.Close();
            return true;
        });
    }

    // Edge 1c: empty Sub -> entry 0 selected visually, Sub NOT written (CEO override, no undo step).
    [Fact]
    public void EmptySub_EntryZeroSelectedVisually_ButSubNotWritten()
    {
        using var ui = new UiSession();
        var doc = Doc();
        string id = Ring(doc, "disk.temp", "");
        int depthBefore = doc.History.UndoDepth;
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            Assert.Equal(Visibility.Visible, box.Visibility);
            Assert.Equal("1", box.SelectedValue);
            Assert.Equal("", doc.Find(id)!.Binding!.Sub);
            Assert.Equal(depthBefore, doc.History.UndoDepth);
            w.Close();
            return true;
        });
    }

    // Edge 2: non-disk key / no binding -> SubBox + SubLabel Collapsed.
    [Theory]
    [InlineData("cpu.load")]
    [InlineData(null)]
    public void NonDiskOrNoBinding_SubBoxCollapsed(string? key)
    {
        using var ui = new UiSession();
        var doc = Doc();
        OpenElement ring = ElementFactory.Create(doc, "ring")!;
        ring.Binding = key is null ? null : new OpenBinding { Key = key, Sub = "", Max = 100 };
        doc.Model.Elements = new System.Collections.Generic.List<OpenElement> { ring };
        doc.Selection.SelectOnly(ring.Id);
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            Assert.Equal(Visibility.Collapsed, SubBox(w).Visibility);
            Assert.Equal(Visibility.Collapsed, SubLabel(w).Visibility);
            w.Close();
            return true;
        });
    }

    [Fact]
    public void MultiSelection_SubBoxCollapsed()
    {
        using var ui = new UiSession();
        var doc = Doc();
        OpenElement a = ElementFactory.Create(doc, "ring")!;
        a.Binding = new OpenBinding { Key = "disk.temp", Sub = "2", Max = 100 };
        OpenElement b = ElementFactory.Create(doc, "ring")!;
        b.Binding = new OpenBinding { Key = "disk.temp", Sub = "3", Max = 100 };
        doc.Model.Elements = new System.Collections.Generic.List<OpenElement> { a, b };
        doc.Selection.SetIds(new[] { a.Id, b.Id });
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            Assert.Equal(Visibility.Collapsed, SubBox(w).Visibility);
            Assert.Equal(Visibility.Collapsed, SubLabel(w).Visibility);
            w.Close();
            return true;
        });
    }

    // Edge 3: choosing item -> Binding.Sub set, one undo step, Undo restores.
    [Fact]
    public void ChooseItem_SetsSub_OneUndoStep_UndoRestores()
    {
        using var ui = new UiSession();
        var doc = Doc();
        string id = Ring(doc, "disk.volume.used", "C");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            int depthBefore = doc.History.UndoDepth;
            box.SelectedItem = box.Items.Cast<object>().First(i => Val(i) == "G");
            w.UpdateLayout();
            Assert.Equal("G", doc.Find(id)!.Binding!.Sub);
            Assert.Equal(depthBefore + 1, doc.History.UndoDepth);
            doc.History.Undo();
            Assert.Equal("C", doc.Find(id)!.Binding!.Sub);
            w.Close();
            return true;
        });
    }

    // Edge 4: re-choose same key in BindingBox keeps Sub and SubBox still shows it after RefreshAll.
    [Fact]
    public void RechooseSameKey_KeepsSub_SubBoxStillShowsIt()
    {
        using var ui = new UiSession();
        var doc = Doc();
        string id = Ring(doc, "disk.volume.used", "D");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var bbb = BindingBox(w);
            bbb.SelectedItem = "disk.volume.used";
            w.UpdateLayout();
            Assert.Equal("D", doc.Find(id)!.Binding!.Sub);
            var box = SubBox(w);
            Assert.Equal(Visibility.Visible, box.Visibility);
            Assert.Equal("D", box.SelectedValue);
            w.Close();
            return true;
        });
    }

    // Edge 5: SubBox enabled state follows BindingBox.IsEnabled.
    [Fact]
    public void SubBox_EnabledStateFollowsBindingBox()
    {
        using var ui = new UiSession();
        var doc = Doc();
        string id = Ring(doc, "disk.temp", "1");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            var bbb = BindingBox(w);
            Assert.True(bbb.IsEnabled);
            Assert.True(box.IsEnabled);
            // deselect all -> BindingBox disabled; SubBox must follow.
            var list = (ListBox)w.FindName("LayersList");
            foreach (var item in list.Items.OfType<ListBoxItem>()) item.IsSelected = false;
            w.UpdateLayout();
            Assert.False(bbb.IsEnabled);
            Assert.False(box.IsEnabled);
            SelectLayer(w, id);
            w.UpdateLayout();
            Assert.True(bbb.IsEnabled);
            Assert.True(box.IsEnabled);
            w.Close();
            return true;
        });
    }

    // Edge 6: Loc switch en -> cs keeps selection, label becomes localized text.
    [Fact]
    public void LocSwitch_KeepsSelection_LabelLocalized()
    {
        using var ui = new UiSession();
        var doc = Doc();
        Ring(doc, "disk.volume.used", "F");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            var box = SubBox(w);
            var label = SubLabel(w);
            string enLabel = label.Text;
            Assert.Equal("F", box.SelectedValue);
            var win = (EditorWindow)w;
            win.Loc = Loc("cs");
            win.ApplyText();
            win.UpdateLayout();
            Assert.Equal("F", box.SelectedValue);
            Assert.NotEqual(enLabel, label.Text);
            Assert.DoesNotContain("edt.binding.sub", label.Text);
            w.Close();
            return true;
        });
    }

    // SubBox carries the expected AutomationId.
    [Fact]
    public void SubBox_HasAutomationId()
    {
        using var ui = new UiSession();
        var doc = Doc();
        Ring(doc, "disk.temp", "2");
        var w = Show(ui, doc);
        ui.Invoke(() =>
        {
            Assert.Equal("Edt.Binding.Sub", System.Windows.Automation.AutomationProperties.GetAutomationId(SubBox(w)));
            w.Close();
            return true;
        });
    }

    private static LocalizationService Loc(string tag) =>
        new(new LocalizationOptions { ShippedDir = LangDir(), Setting = tag });

    private static string LangDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json"))) return Path.Combine(d.FullName, "lang");
        throw new FileNotFoundException("lang/en.json");
    }
}