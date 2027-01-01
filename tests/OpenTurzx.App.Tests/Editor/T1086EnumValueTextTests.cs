// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Editor;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Editor;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

// T1086: enum values in the properties pane show edt.val.* texts; the model keeps the raw value.
[Collection("Views")]
public class T1086EnumValueTextTests
{
    private sealed class Clock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);
    }

    [Theory]
    [InlineData("bar", "direction", "ltr|rtl|ttb|btt")]
    [InlineData("chart", "newestSide", "left|right")]
    [InlineData("hand", "part", "hour|minute|second")]
    [InlineData("video", "fit", "fill|contain|cover|stretch")]
    [InlineData("video", "turn", "0|90|180|270")]
    [InlineData("weather", "field", "text|temperature|feels|min|max|condition|humidity|pressure|clouds|visibility|windSpeed|gust|windDir|beaufort|sunrise|sunset|rain1h|aqi|pm25|moonPhase|moonIllum|moonAge|city")]
    [InlineData("label", "font.align", "right|center|left")]
    public void EnumCombo_ShowsTranslatedTexts_AndWritesRawWithOneUndoStep(string kind, string prop, string values)
    {
        var raw = values.Split('|');
        var loc = Loc("cs");
        var expected = raw.Select(v => prop == "turn" ? v + "°"
            : loc.Get("edt.val." + prop.ToLowerInvariant() + "." + v.ToLowerInvariant())).ToArray();
        using var ui = new UiSession();
        var (window, doc, id) = Show(ui, kind, loc);
        ui.Invoke(() =>
        {
            var combo = Assert.IsType<ComboBox>(Find(window, "Edt.Prop." + prop));
            Assert.Equal(expected, combo.Items.Cast<object>().Select(o => o.ToString()!).ToArray());
            var before = Raw(doc, id, prop);
            int target = Array.IndexOf(raw, before) == 1 ? 0 : 1;
            combo.SelectedIndex = target;
            Assert.Equal(raw[target], Raw(doc, id, prop));
            doc.History.Undo();
            Assert.Equal(before, Raw(doc, id, prop));
            Assert.False(doc.History.CanUndo);
            return true;
        });
    }

    [Theory]
    [Trait("Category", "Screenshots")]
    [InlineData("bar", ThemeMode.Dark)]
    [InlineData("bar", ThemeMode.Light)]
    [InlineData("weather", ThemeMode.Dark)]
    [InlineData("weather", ThemeMode.Light)]
    public void Shot_EnumValues_Cs(string kind, ThemeMode mode)
    {
        using var ui = new UiSession();
        var (window, _, _) = Show(ui, kind, Loc("cs"));
        ui.Invoke(() =>
        {
            ThemeManager.Apply(mode, window.Resources);
            window.UpdateLayout();
            var root = (FrameworkElement)window.Content;
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            var dir = Environment.GetEnvironmentVariable("OPENTURZX_SCREENSHOT_DIR") ?? Path.Combine(Path.GetTempPath(), "openturzx-shots");
            Directory.CreateDirectory(dir);
            using var s = File.Create(Path.Combine(dir, $"T1086-{kind}-cs-{mode.ToString().ToLowerInvariant()}.png"));
            png.Save(s);
            return true;
        });
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return d!.FullName;
    }

    private static LocalizationService Loc(string tag) =>
        new(new LocalizationOptions { ShippedDir = Path.Combine(Root(), "lang"), Setting = tag });

    private static (Window Window, EditorDocument Doc, string Id) Show(UiSession ui, string kind, LocalizationService loc)
    {
        EditorDocument? doc = null;
        string id = string.Empty;
        var w = ui.ShowOffscreen(() =>
        {
            doc = new EditorDocument(new OpenThemeDocument { Name = "Test", Canvas = new OpenCanvas { Width = 320, Height = 240 } }, new Clock());
            var el = ElementFactory.Create(doc, kind) ?? throw new InvalidOperationException("No element for kind " + kind);
            doc.Model.Elements = new List<OpenElement> { el };
            id = el.Id;
            doc.Selection.SelectOnly(id);
            var win = new EditorWindow(doc, "pp") { Loc = loc };
            win.UpdateLayout();
            return win;
        });
        return (w, doc!, id);
    }

    private static string Raw(EditorDocument doc, string id, string prop) => doc.Find(id) switch
    {
        OpenBarElement b => b.Direction,
        OpenChartElement c => c.NewestSide,
        OpenHandElement h => h.Part,
        OpenVideoElement v => prop == "fit" ? v.Fit : v.Turn.ToString(System.Globalization.CultureInfo.InvariantCulture),
        OpenWeatherElement w => w.Field,
        OpenLabelElement l => l.Font.Align,
        _ => throw new InvalidOperationException(),
    };

    private static FrameworkElement? Find(DependencyObject root, string id)
    {
        if (root is FrameworkElement fe && AutomationProperties.GetAutomationId(fe) == id) return fe;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            var hit = Find(child, id);
            if (hit is not null) return hit;
        }
        return null;
    }
}
