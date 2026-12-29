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
using AutomationProperties = System.Windows.Automation.AutomationProperties;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Mockups;

// S26 "Settings fan mapping (option B)" + S29 option C, rendered from the REAL SettingsView (no drawn mockups).
// Left column: "Jednotky sítě" row under "Síťové rozhraní" (S29 C); the 4 fan rows collapse into ONE "Ventilátory" row
// with a "Nastavit…" button (S21.BtnBlue, the "Stáhnout log" look); rows below re-flow upward on the 55 px pitch.
// Popup: real WPF Border (Brush.Popup.Bg / Brush.Popup.Border, same header/footer look as the S25d picker) placed
// right of the button, inside the window. It is an in-window overlay so PrintWindow-style composition captures it.
// On demand only: set OPENTURZX_SCREENSHOT_DIR=<dir>; dotnet test tests\OpenTurzx.App.Tests --filter Category=Screenshots
[Collection("Views")]
[Trait("Category", "Screenshots")]
public class OwmS26FanMappingShotTests
{
    private const string EnvVar = "OPENTURZX_SCREENSHOT_DIR";
    private const string Lang = "cs";
    private const string UnitLabel = "Jednotky sítě";
    private const string SelectedUnit = "KiB/s (bajty)";
    private const double RowPitch = 55;
    private const double RowThreshold = 90;
    private const double ModelThreshold = 530;
    private const double ModelShift = -110; // 4 fan rows -> 1 row (-165) + unit row (+55)
    private const double LeftColumnLimit = 470; // divider at Canvas.Left 470; right column is untouched
    private const string BtnId = "Set.Fans.Button";
    private const double PopupLeft = 268;
    private const double PopupTop = 372;

    // APPROVED role-first logic (docs/specs/S26-fans.md): theme object (left label) + combo of detected sensors.
    private static readonly (string Object, string Selected)[] Rows =
    {
        ("CPU ventilátor", "CPU Fan · 1450 RPM"),
        ("CPU OPT", "CPU OPT · 1300 RPM"),
        ("Čerpadlo", "Pump Fan · 2650 RPM"),
        ("Skříň 1", "System Fan #1 · 980 RPM"),
        ("Skříň 2", "System Fan #2 · 1010 RPM"),
        ("Skříň 3", "Nepřiřazeno"),
    };

    // Sensor names exactly as the hardware reports them (no invented numbering), each with live RPM. No GPU row.
    private static readonly string[] Sensors =
    {
        "Nepřiřazeno", "CPU Fan · 1450 RPM", "CPU OPT · 1300 RPM", "Pump Fan · 2650 RPM",
        "System Fan #1 · 980 RPM", "System Fan #2 · 1010 RPM", "System Fan #3 · 720 RPM",
    };

    private const int DropDownRow = 5; // "Skříň 3" (index 5): its dropdown is composited below the combo

    [Fact]
    public void Render_S26_Fan_Role_First_V2_Light_Popup_Open_Cs_1140x800()
    {
        var path = OutputPath("s26-fans-role-light-v2.png");
        var bmp = Capture(ThemeMode.Light);
        Save(bmp, path);
        Assert.True(new FileInfo(path).Length > 0, "Light PNG must be written and non-empty.");
    }

    [Fact]
    public void Render_S26_Fan_Role_First_V2_Dark_Popup_Open_Cs_1140x800()
    {
        var path = OutputPath("s26-fans-role-dark-v2.png");
        var bmp = Capture(ThemeMode.Dark);
        Save(bmp, path);
        Assert.True(new FileInfo(path).Length > 0, "Dark PNG must be written and non-empty.");
    }

    [Fact]
    public void Render_S26_Fan_Role_First_V2_Light_Dropdown_Skrin3_Cs_1140x800()
    {
        var path = OutputPath("s26-fans-dropdown-light-v2.png");
        var bmp = Capture(ThemeMode.Light, openDropDown: true);
        Save(bmp, path);
        Assert.True(new FileInfo(path).Length > 0, "Dropdown PNG must be written and non-empty.");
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

    private static RenderTargetBitmap Render(FrameworkElement el)
    {
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        rtb.Freeze();
        return rtb;
    }

    private static RenderTargetBitmap Capture(ThemeMode mode, bool openDropDown = false)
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
            ThemeManager.Apply(mode, w.Resources);
            return w;
        });
        UiNavigation.InvokeControl(ui, window, "Nav.Settings");
        return ui.Invoke(() =>
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();

            var adapter = Walk(window).OfType<ComboBox>().FirstOrDefault(c => AutomationProperties.GetAutomationId(c) == "Set.Sensors.Netcard");
            Assert.NotNull(adapter);
            var canvas = (Canvas)adapter!.Parent;
            var netRowLabel = LabelOf(canvas, adapter);
            var cpuFanCombo = ComboById(canvas, "Set.Sensors.CpuFan");
            var fanLabel = LabelOf(canvas, cpuFanCombo);
            var cpuTempCombo = ComboById(canvas, "Set.Sensors.CpuTemp");
            var ramBox = Walk(window).OfType<TextBox>().Single(t => AutomationProperties.GetAutomationId(t) == "Set.Model.Ram");
            var ramTopBefore = Canvas.GetTop(ramBox);

            // 1) Remove the 3 fan rows that collapse into "Ventilátory" (pump, case 1, case 2) and the CPU fan combo.
            foreach (var id in new[] { "Set.Sensors.Pump", "Set.Sensors.CaseFan1", "Set.Sensors.CaseFan2" })
            {
                var combo = ComboById(canvas, id);
                canvas.Children.Remove(LabelOf(canvas, combo));
                canvas.Children.Remove(combo);
            }
            canvas.Children.Remove(cpuFanCombo);

            // 2) Re-flow the left column only (right column and divider untouched).
            foreach (var el in canvas.Children.OfType<UIElement>().ToList())
            {
                var left = Canvas.GetLeft(el);
                var top = Canvas.GetTop(el);
                if (double.IsNaN(left) || double.IsNaN(top) || left >= LeftColumnLimit) continue;
                if (el == fanLabel) Canvas.SetTop(el, top + RowPitch);            // becomes the "Ventilátory" row
                else if (top >= ModelThreshold) Canvas.SetTop(el, top + ModelShift); // model rows move up
                else if (top >= RowThreshold) Canvas.SetTop(el, top + RowPitch);  // S29 C: rows below netcard shift one pitch
            }

            // 3) S29 option C: "Jednotky sítě" row under "Síťové rozhraní" (copies of the real row styles).
            var unitLabel = new TextBlock { Tag = "LblCol", Style = netRowLabel!.Style, Width = 110, Text = UnitLabel };
            Canvas.SetLeft(unitLabel, Canvas.GetLeft(netRowLabel));
            Canvas.SetTop(unitLabel, Canvas.GetTop(netRowLabel) + RowPitch);
            canvas.Children.Add(unitLabel);
            var unit = NewUnitCombo(adapter);
            Canvas.SetLeft(unit, Canvas.GetLeft(adapter));
            Canvas.SetTop(unit, Canvas.GetTop(adapter) + RowPitch);
            unit.Width = adapter.Width;
            AutomationProperties.SetName(unit, UnitLabel);
            canvas.Children.Add(unit);

            // 4) ONE "Ventilátory" row: label from the old CPU fan row, "Nastavit…" button in the combo column.
            fanLabel!.Text = "Ventilátory";
            var button = new Button
            {
                Style = (Style)canvas.FindResource("S21.BtnBlue"),
                FontSize = 12,
                Width = 103,
                Height = 29,
                Content = "Nastavit…",
            };
            AutomationProperties.SetAutomationId(button, BtnId);
            AutomationProperties.SetName(button, "Nastavit…");
            Canvas.SetLeft(button, Canvas.GetLeft(cpuFanCombo));
            Canvas.SetTop(button, Canvas.GetTop(cpuFanCombo) + RowPitch);
            canvas.Children.Add(button);

            // 5) Popup: real Border styled like the S25d picker popup, placed right of the button.
            var frame = BuildPopup(canvas);
            Canvas.SetLeft(frame, PopupLeft);
            Canvas.SetTop(frame, PopupTop);
            Panel.SetZIndex(frame, 50);
            canvas.Children.Add(frame);

            window.UpdateLayout();

            // Assertions: real layout facts, not just a written file.
            Assert.Equal("Ventilátory", fanLabel.Text);
            Assert.Equal("Nastavit…", button.Content);
            Assert.Equal(157.0, Canvas.GetTop(cpuTempCombo)); // 102 + 55 (S29 C shift)
            Assert.Equal(ramTopBefore + ModelShift, Canvas.GetTop(ramBox)); // model rows re-flow upward by 110 px
            Assert.Equal(SelectedUnit, ((ComboBoxItem)unit.SelectedItem).Content);
            Assert.Equal(0, canvas.Children.OfType<ComboBox>().Count(c => new[] { "Set.Sensors.Pump", "Set.Sensors.CaseFan1", "Set.Sensors.CaseFan2", "Set.Sensors.CpuFan" }.Contains(AutomationProperties.GetAutomationId(c))));
            var rowCombos = Walk(frame).OfType<ComboBox>().ToList();
            Assert.Equal(Rows.Length, rowCombos.Count); // no GPU row
            for (var i = 0; i < Rows.Length; i++)
            {
                Assert.Equal(Rows[i].Object, AutomationProperties.GetName(rowCombos[i]));
                Assert.Equal(Rows[i].Selected, rowCombos[i].SelectedItem);
                Assert.Equal(Sensors.Length, rowCombos[i].Items.Count);
            }
            var popupTexts = Walk(frame).OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains("PŘIŘADIT VENTILÁTORY", popupTexts);
            Assert.Contains("Obnovit výchozí", popupTexts);
            Assert.DoesNotContain(popupTexts, t => t.Contains("GPU", StringComparison.OrdinalIgnoreCase));
            Assert.True(frame.ActualWidth > 0 && frame.ActualHeight > 0, "Popup must have a measured size.");
            var origin = frame.TransformToAncestor(window).Transform(new Point(0, 0));
            Assert.True(origin.X >= 0 && origin.Y >= 0 && origin.X + frame.ActualWidth <= window.ActualWidth && origin.Y + frame.ActualHeight <= window.ActualHeight,
                "Popup must stay inside the window.");

            var root = (FrameworkElement)window.Content;
            if (!openDropDown) return Render(root);

            // Dropdown (S28 method): open the Skříň 3 combo, render its popup child and composite it right below the combo.
            var skrin3 = rowCombos[DropDownRow];
            Assert.Equal("Skříň 3", AutomationProperties.GetName(skrin3));
            skrin3.IsDropDownOpen = true;
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            var pop = Walk(skrin3).Concat(Walk(window)).OfType<System.Windows.Controls.Primitives.Popup>()
                .FirstOrDefault(p => p.IsOpen && p.Child is not null)
                ?? throw new InvalidOperationException("Skříň 3 combo: no open dropdown popup after IsDropDownOpen = true.");
            var list = (FrameworkElement)pop.Child;
            list.UpdateLayout();
            var listBmp = Render(list);
            var pageBmp = Render(root); // rendered after opening, so the combo shows its open state
            var comboRect = skrin3.TransformToAncestor(window).TransformBounds(new Rect(0, 0, skrin3.ActualWidth, skrin3.ActualHeight));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(pageBmp, new Rect(0, 0, pageBmp.PixelWidth, pageBmp.PixelHeight));
                dc.DrawImage(listBmp, new Rect(comboRect.Left, comboRect.Bottom, listBmp.PixelWidth, listBmp.PixelHeight));
            }
            var composite = new RenderTargetBitmap(pageBmp.PixelWidth, pageBmp.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            composite.Render(dv);
            composite.Freeze();
            skrin3.IsDropDownOpen = false;
            return composite;
        });
    }

    // Real WPF Border mirroring SysInfoView.BuildPopup: Brush.Popup.Bg / Brush.Popup.Border, uppercase header, footer link.
    private static Border BuildPopup(Canvas canvas)
    {
        var list = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };

        var head = new TextBlock { Text = "PŘIŘADIT VENTILÁTORY", FontSize = 11, Margin = new Thickness(0, 0, 0, 6) };
        head.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFont");
        head.SetResourceReference(TextBlock.ForegroundProperty, "Info.Text");
        list.Children.Add(head);

        var style = (Style)canvas.FindResource("S20.Combo");
        for (var i = 0; i < Rows.Length; i++)
        {
            var (objectName, selected) = Rows[i];
            var label = new TextBlock { Text = objectName, Width = 120, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
            label.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFontRegular");
            label.SetResourceReference(TextBlock.ForegroundProperty, "Info.Text");
            var sensorCombo = new ComboBox
            {
                Style = style,
                Width = 230,
                Height = 26,
                Margin = new Thickness(10, 0, 0, 0),
                FontSize = 13,
                ItemsSource = Sensors,
                SelectedItem = selected,
            };
            AutomationProperties.SetAutomationId(sensorCombo, "Set.Fans.Role." + (i + 1));
            AutomationProperties.SetName(sensorCombo, objectName);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            row.Children.Add(label);
            row.Children.Add(sensorCombo);
            list.Children.Add(row);
        }

        var sep = new Border { Height = 1, Margin = new Thickness(0, 6, 0, 6) };
        sep.SetResourceReference(Border.BackgroundProperty, "Brush.Popup.Border");
        list.Children.Add(sep);
        var reset = new TextBlock { Text = "Obnovit výchozí", FontSize = 13, TextDecorations = TextDecorations.Underline };
        reset.SetResourceReference(TextBlock.FontFamilyProperty, "BodyFontRegular");
        reset.SetResourceReference(TextBlock.ForegroundProperty, "Tok.Accent");
        list.Children.Add(reset);

        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = list };
        frame.SetResourceReference(Border.BackgroundProperty, "Brush.Popup.Bg");
        frame.SetResourceReference(Border.BorderBrushProperty, "Brush.Popup.Border");
        AutomationProperties.SetAutomationId(frame, "Set.Fans.Popup");
        return frame;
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
        AutomationProperties.SetAutomationId(unit, "Set.Sensors.NetUnit");
        unit.Items.Add(new ComboBoxItem { Content = SelectedUnit, Tag = "bytes" });
        unit.Items.Add(new ComboBoxItem { Content = "Kb/s (bity)", Tag = "bits" });
        unit.SelectedIndex = 0;
        return unit;
    }

    private static ComboBox ComboById(Canvas canvas, string id) =>
        canvas.Children.OfType<ComboBox>().Single(c => AutomationProperties.GetAutomationId(c) == id);

    // Row label = left-column TextBlock whose top is within 10 px of the combo's top.
    private static TextBlock LabelOf(Canvas canvas, UIElement combo) =>
        canvas.Children.OfType<TextBlock>().Single(t => Canvas.GetLeft(t) < 100 && Math.Abs(Canvas.GetTop(t) - Canvas.GetTop(combo)) <= 10);

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        var n = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
            foreach (var c in Walk(VisualTreeHelper.GetChild(root, i)))
                yield return c;
    }

}
