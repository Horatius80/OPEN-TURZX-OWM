// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S27 look-picks item 2 (user: "OK right alignment only device page"; docs/specs/S27-look-picks.md).
// Device MAIN page labels Motivy / Otoceni / Jas: right-aligned toward their controls, label ink right edge to
// control left edge gap <= 12 px and equal across the three labels (+-2 px), ink vertically centred on the control row (+-2 px).
// Settings labels stay left-aligned. RED until the Device main labels get TextAlignment=Right.
// Off-screen, non-activating window; no UIA focus, no input.
[Collection("Views")]
public class S27DeviceLabelAlignTests
{
    private const long Mb = 1024 * 1024;
    private const string DeviceId = "dev-1";
    private const string PageDevice = "Device";
    private const string PageSettings = "Settings";
    private const string MotivyCombo = "DevDetail.Theme.Combo";
    private const string RotationBox = "DevDetail.Display.Rotation";
    private const string BrightnessSlider = "DevDetail.Brightness";
    private const int InkThreshold = 60; // sum of |dR|+|dG|+|dB| against the label surface colour

    [Theory]
    [InlineData(MotivyCombo)]
    [InlineData(RotationBox)]
    [InlineData(BrightnessSlider)]
    public void S27_Device_Label_IsRightAligned(string controlId)
    {
        var m = Measure(controlId);
        Assert.True(m.Align == TextAlignment.Right,
            $"{controlId}: label TextAlignment is {m.Align}, expected Right (label must sit toward its control).");
    }

    [Theory]
    [InlineData(MotivyCombo)]
    [InlineData(RotationBox)]
    [InlineData(BrightnessSlider)]
    public void S27_Device_Label_RightEdgeWithin12pxOfControl(string controlId)
    {
        var m = Measure(controlId);
        Assert.True(m.Gap >= -2 && m.Gap <= 12,
            $"{controlId}: label ink right edge -> control left edge gap {m.Gap:F1} px, expected 0..12 px.");
    }

    [Fact]
    public void S27_Device_Labels_GapToControlEqual_PlusMinus2()
    {
        var gaps = new[] { MotivyCombo, RotationBox, BrightnessSlider }
            .Select(id => (Id: id, Gap: Measure(id).Gap)).ToList();
        double spread = gaps.Max(g => g.Gap) - gaps.Min(g => g.Gap);
        Assert.True(spread <= 2,
            $"label gaps differ by {spread:F1} px ({string.Join(", ", gaps.Select(g => $"{g.Id}={g.Gap:F1}"))}), expected equal +-2 px.");
    }

    [Theory]
    [InlineData(MotivyCombo)]
    [InlineData(RotationBox)]
    [InlineData(BrightnessSlider)]
    public void S27_Device_Label_InkCentredOnControlRow(string controlId)
    {
        var m = Measure(controlId);
        double off = m.InkCentreY - m.CtrlCentreY;
        Assert.True(Math.Abs(off) <= 2,
            $"{controlId}: label ink centre-y {m.InkCentreY:F1} vs control centre-y {m.CtrlCentreY:F1} (offset {off:F1} px), expected +-2 px.");
    }

    [Fact]
    public void S27_Settings_Label_StaysLeftAligned()
    {
        using var ui = new UiSession();
        var win = Build(ui, ThemeMode.Light, PageSettings);
        var align = ui.Invoke(() =>
        {
            var tb = Walk(win).OfType<TextBlock>().FirstOrDefault(t => t.IsVisible && Fold(t.Text) == Fold("Sitove rozhrani"));
            Assert.NotNull(tb); // Settings label must exist before its alignment is read
            return tb!.TextAlignment;
        });
        Assert.Equal(TextAlignment.Left, align);
    }

    // ---- measurement: whole window to a memory buffer, ink scanned in the band left of the control ----

    private sealed record Metrics(TextAlignment Align, double Gap, double InkCentreY, double CtrlCentreY);

    private static Metrics Measure(string controlId)
    {
        using var ui = new UiSession();
        var win = Build(ui, ThemeMode.Light, PageDevice);
        return ui.Invoke(() =>
        {
            var ctrl = Walk(win).OfType<FrameworkElement>()
                .FirstOrDefault(e => e.IsVisible && AutomationProperties.GetAutomationId(e) == controlId);
            Assert.NotNull(ctrl); // control must be found before any pixel is read
            var label = AutomationProperties.GetLabeledBy(ctrl!) as TextBlock;
            Assert.NotNull(label); // label resolved via LabeledBy
            ctrl!.UpdateLayout();
            label!.UpdateLayout();
            ctrl.BringIntoView();
            Pump(win);
            int ww = (int)Math.Ceiling(win.ActualWidth), wh = (int)Math.Ceiling(win.ActualHeight);
            var full = new RenderTargetBitmap(ww, wh, 96, 96, PixelFormats.Pbgra32);
            full.Render(win);
            var all = new byte[ww * wh * 4];
            full.CopyPixels(all, ww * 4, 0);
            var cBox = ctrl.TransformToAncestor(win).TransformBounds(new Rect(0, 0, ctrl.ActualWidth, ctrl.ActualHeight));
            int x0 = Math.Max(0, (int)Math.Floor(cBox.X) - 200);
            int x1 = Math.Min(ww, (int)Math.Floor(cBox.X)); // exclusive: stop at the control left edge
            int y0 = Math.Max(0, (int)Math.Floor(cBox.Y) - 8);
            int y1 = Math.Min(wh, (int)Math.Ceiling(cBox.Bottom) + 8);
            Assert.True(x1 > x0 && y1 > y0, $"{controlId}: scan band {x1 - x0}x{y1 - y0} empty.");
            var bg = Pix(all, ww, x0, y0);
            int minX = int.MaxValue, maxX = -1, minY = int.MaxValue, maxY = -1;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    var p = Pix(all, ww, x, y);
                    int d = Math.Abs(p.R - bg.R) + Math.Abs(p.G - bg.G) + Math.Abs(p.B - bg.B);
                    if (d <= InkThreshold) continue;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            Assert.True(maxX >= 0, $"{controlId}: no label ink found left of the control (band {x0}..{x1}, {y0}..{y1}).");
            return new Metrics(label!.TextAlignment, cBox.X - (maxX + 1), (minY + maxY + 1) / 2.0, cBox.Y + cBox.Height / 2.0);
        });
    }

    private static (byte R, byte G, byte B) Pix(byte[] all, int ww, int x, int y)
    {
        int o = (y * ww + x) * 4;
        // Pbgra32 byte order: B, G, R, A (window is opaque).
        return (all[o + 2], all[o + 1], all[o]);
    }

    // Diacritic-insensitive match so "Sitove rozhrani" finds "Síťové rozhraní".
    private static string Fold(string? s) =>
        new string((s ?? string.Empty).Normalize(NormalizationForm.FormD)
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray())
            .Trim().ToLowerInvariant();

    private static void Pump(Window win)
    {
        win.UpdateLayout();
        win.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject d)
    {
        yield return d;
        int n = VisualTreeHelper.GetChildrenCount(d);
        for (int i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(d, i))) yield return c;
    }

    private static Window Build(UiSession ui, ThemeMode mode, string page)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
        InfoLoc.Shared = loc;
        var storage = new DeviceStorage((long)(66.43 * Mb), (long)(29.72 * Mb), 0, 0, "chs_88inch.dev1_rom1.90");
        var devices = new FakeDeviceSource(new[] { new DeviceInfo(DeviceId, "88inch", DeviceConnectionState.Connected, 0, storage) });
        var store = new FakeDeviceSettingsStore();
        store.Seed(DeviceId, new DeviceSettingsDto("88inch", 10, false, 5, 0, 0, 0, 0, "1.2_ENGv309", Array.Empty<ScheduleRowDto>()));
        var dialogs = new FakeDialogService();
        var list = new DeviceListViewModel(devices, dialogs, store, new FakeLiveDeviceSink(), new FakeDebounceClock());
        var themes = new ThemeLibraryViewModel(devices, new FakeThemeLibrary("1.2_ENGv309"), dialogs);
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var weather = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs);
        var win = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(list, themes, settings, weather, loc) { Width = 1140, Height = 800 };
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        if (page == PageSettings)
        {
            UiNavigation.InvokeControl(ui, win, "Nav.Settings");
            ui.Invoke(() => { Pump(win); return true; });
            return win;
        }
        UiNavigation.InvokeControl(ui, win, "Nav.Device");
        ui.Invoke(() => { list.Select(0); Pump(win); return true; });
        return win;
    }
}
