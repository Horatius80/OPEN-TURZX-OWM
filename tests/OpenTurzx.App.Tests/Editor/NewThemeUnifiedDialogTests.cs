// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenTurzx.App.Editor.Dialogs;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T063 slice A RED: unified new-theme dialog = Name + size + orientation, no background colour field.
[Collection("Views")]
public class NewThemeUnifiedDialogTests
{
    private sealed record Outcome(bool? Result, string? Name, int W, int H, string? Error, bool Open, bool HasColor, bool HasSwatch, bool HasName);

    private static FrameworkElement? FindById(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var hit = FindById(VisualTreeHelper.GetChild(root, i), id);
            if (hit is not null) return hit;
        }
        return null;
    }

    private static void Flush(Window w) => w.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void Invoke(Window w, string id)
    {
        var el = FindById(w, id);
        Assert.NotNull(el);
        var p = UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Invoke) as IInvokeProvider;
        Assert.NotNull(p);
        p!.Invoke();
        Flush(w);
    }

    private static void SetName(Window w, string value)
    {
        var el = FindById(w, "Edt.Dlg.NewTheme.Name");
        Assert.NotNull(el);
        var p = UIElementAutomationPeer.CreatePeerForElement(el)?.GetPattern(PatternInterface.Value) as IValueProvider;
        Assert.NotNull(p);
        p!.SetValue(value);
    }

    // Recursively collects every element in the visual tree (used to prove no free size inputs exist).
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            foreach (var d in Descendants(VisualTreeHelper.GetChild(root, i)))
                yield return d;
    }

    // Runs one dialog session off-screen; device statics are saved and restored.
    private static Outcome Run(int devW, int devH, IEnumerable<string>? existing, string? name, bool vertical, string button, bool useDefaultCtor = false)
    {
        using var ui = new UiSession();
        return ui.Invoke(() =>
        {
            var saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);
            try
            {
                NewThemeDialog.DeviceName = "TURZX"; NewThemeDialog.DeviceW = devW; NewThemeDialog.DeviceH = devH;
                var w = useDefaultCtor ? new NewThemeDialog() : new NewThemeDialog(existing!);
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = StudioTestHost.OffscreenCoord; w.Top = StudioTestHost.OffscreenCoord;
                w.Show(); Flush(w);
                try
                {
                    if (name is not null) SetName(w, name);
                    if (vertical) ((RadioButton)w.FindName("OrientV")).IsChecked = true;
                    Invoke(w, button);
                    return new Outcome(w.Result, w.ThemeName, w.ThemeWidth, w.ThemeHeight,
                        (w.FindName("ErrText") as TextBlock)?.Text, w.IsLoaded,
                        FindById(w, "Edt.Dlg.NewTheme.Color") is not null, w.FindName("Swatch") is not null,
                        FindById(w, "Edt.Dlg.NewTheme.Name") is not null);
                }
                finally { w.Close(); }
            }
            finally { (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = saved; }
        });
    }

    [Fact]
    public void NewThemeUnified_has_name_box_and_no_colour_field()
    {
        var o = Run(1920, 480, new string[0], "Alpha", false, "Edt.Dlg.NewTheme.Cancel");
        Assert.True(o.HasName, "Edt.Dlg.NewTheme.Name missing.");
        Assert.False(o.HasColor, "Colour field must be gone.");
        Assert.False(o.HasSwatch, "Swatch must be gone.");
    }

    [Fact]
    public void NewThemeUnified_Ok_returns_name_and_horizontal_size()
    {
        var o = Run(1920, 480, new[] { "Other" }, "Alpha", false, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal<bool?>(true, o.Result);
        Assert.Equal("Alpha", o.Name);
        Assert.Equal((1920, 480), (o.W, o.H));
    }

    [Fact]
    public void NewThemeUnified_Vertical_swaps_to_lo_by_hi()
    {
        var o = Run(1920, 480, new string[0], "Alpha", true, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal((480, 1920), (o.W, o.H));
    }

    [Fact]
    public void NewThemeUnified_portrait_device_default_orientation_is_vertical()
    {
        var o = Run(480, 1920, null, "Alpha", false, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal<bool?>(true, o.Result);
        Assert.Equal((480, 1920), (o.W, o.H));
    }

    [Fact]
    public void NewThemeUnified_square_device_gives_square()
    {
        var o = Run(480, 480, new string[0], "Alpha", false, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal((480, 480), (o.W, o.H));
    }

    [Fact]
    public void NewThemeUnified_Cancel_sets_false_and_no_name()
    {
        var o = Run(1920, 480, new string[0], "Alpha", false, "Edt.Dlg.NewTheme.Cancel");
        Assert.Equal<bool?>(false, o.Result);
        Assert.True(string.IsNullOrEmpty(o.Name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    [InlineData("name.")]
    [InlineData("name ")]
    [InlineData("CON")]
    [InlineData("COM1")]
    public void NewThemeUnified_invalid_name_blocks_Ok_and_shows_error(string name)
    {
        var o = Run(1920, 480, new string[0], name, false, "Edt.Dlg.NewTheme.Ok");
        Assert.NotEqual<bool?>(true, o.Result);
        Assert.True(o.Open, "Dialog must stay open on invalid name.");
        Assert.False(string.IsNullOrWhiteSpace(o.Error), "Error text expected.");
    }

    [Fact]
    public void NewThemeUnified_duplicate_name_case_insensitive_blocks_Ok()
    {
        var o = Run(1920, 480, new[] { "Alpha" }, "aLPHA", false, "Edt.Dlg.NewTheme.Ok");
        Assert.NotEqual<bool?>(true, o.Result);
        Assert.False(string.IsNullOrWhiteSpace(o.Error));
    }

    [Fact]
    public void NewThemeUnified_default_ctor_has_empty_existing_list()
    {
        var o = Run(1920, 480, null, "Alpha", false, "Edt.Dlg.NewTheme.Ok", useDefaultCtor: true);
        Assert.Equal<bool?>(true, o.Result);
        Assert.Equal("Alpha", o.Name);
    }

    [Fact]
    public void NewThemeUnified_null_existing_list_does_not_throw()
    {
        var o = Run(1920, 480, null, "Alpha", false, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal("Alpha", o.Name);
    }

    // ---- T631 TEST-PACK #34: pin user-decisions.md:40 Q6 (2026-12-12 R4c) -------------------------
    // Canvas size is FIXED to the device resolution; H/V swap only exchanges width and height.
    // There is no free size input in the dialog. The per-device-resolution storage folder layout
    // (<W>x<H> subfolder under the library root, user-decisions.md:136, 2026-12-19) is deliberately
    // NOT pinned here: that is product work T738/T739 and must not be locked by a test.

    [Fact]
    public void NewThemeUnified_fixed_canvas_has_no_free_size_input()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);
            try
            {
                NewThemeDialog.DeviceName = "TURZX"; NewThemeDialog.DeviceW = 1920; NewThemeDialog.DeviceH = 480;
                var w = new NewThemeDialog(new string[0]);
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = StudioTestHost.OffscreenCoord; w.Top = StudioTestHost.OffscreenCoord;
                w.Show(); Flush(w);
                try
                {
                    var sizeInputs = Descendants(w)
                        .OfType<TextBox>()
                        .Where(t => !ReferenceEquals(t, w.FindName("NameBox")))
                        .ToList();
                    Assert.Empty(sizeInputs);

                    var numericInputs = Descendants(w)
                        .OfType<TextBox>()
                        .Where(t => t.Name is "WidthBox" or "HeightBox" or "SizeBox")
                        .ToList();
                    Assert.Empty(numericInputs);
                }
                finally { w.Close(); }
            }
            finally { (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = saved; }
        });
    }

    [Fact]
    public void NewThemeUnified_device_label_shows_device_resolution()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var saved = (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH);
            try
            {
                NewThemeDialog.DeviceName = "TURZX"; NewThemeDialog.DeviceW = 1280; NewThemeDialog.DeviceH = 720;
                var w = new NewThemeDialog(new string[0]);
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = StudioTestHost.OffscreenCoord; w.Top = StudioTestHost.OffscreenCoord;
                w.Show(); Flush(w);
                try
                {
                    var label = (TextBlock)w.FindName("DeviceLabel");
                    Assert.Equal("TURZX - 1280 x 720", label.Text);
                }
                finally { w.Close(); }
            }
            finally { (NewThemeDialog.DeviceName, NewThemeDialog.DeviceW, NewThemeDialog.DeviceH) = saved; }
        });
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(800, 480)]
    [InlineData(1920, 1080)]
    public void NewThemeUnified_canvas_size_follows_device_resolution(int devW, int devH)
    {
        // Horizontal: long side wide. Vertical: long side tall. Either way the canvas is exactly the device resolution.
        var h = Run(devW, devH, new string[0], "Alpha", false, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal((devW, devH), (h.W, h.H));

        var v = Run(devW, devH, new string[0], "Alpha", true, "Edt.Dlg.NewTheme.Ok");
        Assert.Equal((Math.Min(devW, devH), Math.Max(devW, devH)), (v.W, v.H));
    }

    [Fact]
    public void NewThemeUnified_H_and_V_swap_width_and_height()
    {
        // Same device, same name, orientation flipped: the two axes exchange, area is unchanged.
        var h = Run(1920, 480, new string[0], "Alpha", false, "Edt.Dlg.NewTheme.Ok");
        var v = Run(1920, 480, new string[0], "Alpha", true, "Edt.Dlg.NewTheme.Ok");

        Assert.Equal(h.W, v.H);
        Assert.Equal(h.H, v.W);
        Assert.Equal(h.W * (long)h.H, v.W * (long)v.H);
    }
}
