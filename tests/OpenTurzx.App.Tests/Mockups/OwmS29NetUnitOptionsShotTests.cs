// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenTurzx.App;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S29 placement options A and C for the network unit combo, rendered from the REAL SettingsView (no drawn mockups).
// A: unit combo (90 px) on the "Karty sítě" row, adapter combo shrinks by 98 px, 8 px gap, zero layout shift.
// C: new row "Jednotky sítě" under "Karty sítě" (full-width combo); rows below shift down by the 55 px row pitch.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS29NetUnitOptionsShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string Lang = "cs";
    private const string UnitLabel = "Jednotky sítě";
    private const string SelectedUnit = "KiB/s (bajty)";
    private const double RowPitch = 55;
    private const double RowThreshold = 90;

    [Fact]
    public void Render_S29_Option_A_Netcard_Row_Unit_Combo_Cs_1140x800()
    {
        var path = OutputPath("s29-option-A-v1.png");
        var bmp = Capture('A');
        Save(bmp, path);
        Assert.True(new FileInfo(path).Length > 0, "Option A PNG must be written and non-empty.");
    }

    [Fact]
    public void Render_S29_Option_C_Units_Row_Cs_1140x800()
    {
        var path = OutputPath("s29-option-C-v1.png");
        var bmp = Capture('C');
        Save(bmp, path);
        Assert.True(new FileInfo(path).Length > 0, "Option C PNG must be written and non-empty.");
    }

    [Fact]
    public void Render_S29_Options_Sheet_A_Beside_C_Cs()
    {
        var path = OutputPath("s29-options-sheet-v1.png");
        var a = Capture('A');
        var c = Capture('C');
        const double gap = 20;
        const double band = 110;
        var w = a.PixelWidth;
        var h = a.PixelHeight;
        var sheet = new RenderTargetBitmap((int)(w * 2 + gap), (int)(h + band), 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)), null, new Rect(0, 0, sheet.PixelWidth, sheet.PixelHeight));
            dc.DrawImage(a, new Rect(0, band, w, h));
            dc.DrawImage(c, new Rect(w + gap, band, w, h));
            DrawLabel(dc, "A", 0, w);
            DrawLabel(dc, "C", w + gap, w);
        }
        sheet.Render(dv);
        Save(sheet, path);
        Assert.Equal((int)(w * 2 + gap), sheet.PixelWidth);
        Assert.True(new FileInfo(path).Length > 0, "Sheet PNG must be written and non-empty.");
    }

    private static void DrawLabel(DrawingContext dc, string text, double x, double cellWidth)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            72, Brushes.Black, 1.0);
        dc.DrawText(ft, new Point(x + (cellWidth - ft.Width) / 2, 15));
    }

    private static string OutputPath(string file)
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir), $"Screenshot renderer is on-demand only: set {EnvVar} to an output directory.");
        Directory.CreateDirectory(dir!);
        return Path.Combine(dir!, file);
    }

    private static void Save(BitmapSource bmp, string path)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static RenderTargetBitmap Capture(char option)
    {
        using var ui = new UiSession();
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        var loc = new OpenTurzx.Core.Localization.LocalizationService(new OpenTurzx.Core.Localization.LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = Lang });
        OpenTurzx.App.Views.InfoLoc.Shared = loc;
        var dialogs = new FakeDialogService();
        var none = new FakeDeviceSource(Array.Empty<DeviceInfo>());
        var settings = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), dialogs);
        var window = ui.ShowOffscreen(() =>
        {
            var w = new MainWindow(new DeviceListViewModel(none, dialogs), new ThemeLibraryViewModel(none, new FakeThemeLibrary(), dialogs),
                settings, new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), dialogs), loc)
            { Width = 1140, Height = 800 };
            ThemeManager.Apply(ThemeMode.Light, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var adapter = Walk(window).OfType<ComboBox>().FirstOrDefault(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "Set.Sensors.Netcard");
            Assert.NotNull(adapter);
            var canvas = (Canvas)adapter!.Parent;
            var netRowLabel = canvas.Children.OfType<TextBlock>().FirstOrDefault(t => Math.Abs(Canvas.GetTop(t) - Canvas.GetTop(adapter)) <= 10 && Canvas.GetLeft(t) < Canvas.GetLeft(adapter));
            Assert.NotNull(netRowLabel);
            var originalWidth = adapter.Width;

            var unit = NewUnitCombo(adapter);
            if (option == 'A')
            {
                // Adapter shrinks by 98 px; unit combo (90 px) sits at the right end of the same row with an 8 px gap.
                adapter.Width = originalWidth - 98;
                Canvas.SetLeft(unit, Canvas.GetLeft(adapter) + adapter.Width + 8);
                Canvas.SetTop(unit, Canvas.GetTop(adapter));
                unit.Width = 90;
                unit.ToolTip = UnitLabel;
                System.Windows.Automation.AutomationProperties.SetName(unit, UnitLabel);
                canvas.Children.Add(unit);
            }
            else
            {
                // Rows at or below the netcard row shift down by one row pitch, then the new row is inserted under it.
                foreach (var el in canvas.Children.OfType<UIElement>().ToList())
                {
                    var top = Canvas.GetTop(el);
                    if (!double.IsNaN(top) && top >= RowThreshold) Canvas.SetTop(el, top + RowPitch);
                }
                var label = new TextBlock { Tag = "LblCol", Style = netRowLabel!.Style, Width = 110, Text = UnitLabel };
                Canvas.SetLeft(label, Canvas.GetLeft(netRowLabel) >= 0 ? Canvas.GetLeft(netRowLabel) : 31);
                Canvas.SetTop(label, Canvas.GetTop(netRowLabel) + RowPitch);
                canvas.Children.Add(label);
                Canvas.SetLeft(unit, Canvas.GetLeft(adapter));
                Canvas.SetTop(unit, Canvas.GetTop(adapter) + RowPitch);
                unit.Width = originalWidth;
                System.Windows.Automation.AutomationProperties.SetName(unit, UnitLabel);
                canvas.Children.Add(unit);
            }

            window.UpdateLayout();
            if (option == 'A')
            {
                Assert.Equal(originalWidth - 98, adapter.ActualWidth, 1);
                Assert.Equal(90, unit.ActualWidth, 1);
            }
            else
            {
                Assert.Equal(originalWidth, unit.ActualWidth, 1);
            }
            Assert.Equal(SelectedUnit, ((ComboBoxItem)unit.SelectedItem).Content);

            var root = (FrameworkElement)window.Content;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            rtb.Freeze();
            return rtb;
        });
    }

    // Real WPF ComboBox with the same Style, FontFamily and FontSize as the "Karty sítě" combo.
    private static ComboBox NewUnitCombo(ComboBox source)
    {
        var unit = new ComboBox
        {
            Tag = "ComboCol",
            Style = source.Style,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize,
            Height = source.Height,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(unit, "Set.Sensors.NetUnit");
        unit.Items.Add(new ComboBoxItem { Content = SelectedUnit, Tag = "bytes" });
        unit.Items.Add(new ComboBoxItem { Content = "Kb/s (bity)", Tag = "bits" });
        unit.SelectedIndex = 0;
        return unit;
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        var n = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(root, i)))
                yield return c;
    }
}
