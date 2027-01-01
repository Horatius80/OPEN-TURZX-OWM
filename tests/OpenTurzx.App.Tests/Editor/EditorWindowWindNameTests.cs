// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T606: the editor canvas, geometry, sample text and preview window localise the wind direction (UI language).
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using OpenTurzx.App.Imaging;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.App.Tests.Editor;

[Collection("Views")]
public sealed class EditorWindowWindNameTests
{
    private sealed class FixedClock : IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 11, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private static LocalizationService Loc(string tag)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "lang", "en.json")))
                return new(new LocalizationOptions { ShippedDir = Path.Combine(d.FullName, "lang"), Setting = tag });
        throw new FileNotFoundException("lang/en.json");
    }

    private static byte[] Pixels(BitmapSource s)
    {
        var buf = new byte[s.PixelWidth * s.PixelHeight * 4];
        s.CopyPixels(buf, s.PixelWidth * 4, 0);
        return buf;
    }

    private static T Field<T>(EditorWindow w, string name) =>
        (T)typeof(EditorWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w)!;

    [Theory]
    [InlineData("cs", "SV")]
    [InlineData("en", "NE")]
    public void Editor_LocalisesWindDirection_WithUiLanguage(string tag, string expected)
    {
        using var ui = new UiSession();
        var loc = Loc(tag);
        var model = new OpenThemeDocument { Name = "T606", Canvas = new OpenCanvas { Width = 320, Height = 120 } };
        var doc = new EditorDocument(model, new FixedClock());
        doc.Model.Elements = new List<OpenElement>
        {
            new OpenWeatherElement
            {
                Id = "wx1", Title = "Weather", X = 10, Y = 10, Visible = true, Field = "summary", Unit = "",
                Font = new OpenFont { Family = "Segoe UI", Fallback = Array.Empty<string>(), Size = 24, Color = "#FFFFFFFF" },
            },
        };
        var editor = (EditorWindow)ui.ShowOffscreen(() => new EditorWindow(doc, "t606") { Loc = loc });

        var (geometry, text, canvas, wanted) = ui.Invoke(() =>
        {
            ((Slider)editor.FindName("ScrubSlider")).Value = 600;
            var context = (RenderGeometryContext)typeof(EditorWindow)
                .GetMethod("GeometryContext", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, null)!;
            var telemetry = Field<TelemetrySampleSource>(editor, "_telemetry");
            var renderer = new PreviewRenderer(new WicImageDecoder(), new WpfTextRasterizer())
            { WindNameSource = loc.WindName, CultureSource = () => editor.UiCulture()! };
            var frame = renderer.Render(doc.Model, editor.LastRenderData!, editor.PreviewLocalNow());
            return (context.WindName?.Invoke("NE"), telemetry.GetText("weather.text"),
                Pixels((BitmapSource)((Image)editor.FindName("CanvasImage")).Source),
                MemoryMarshal.AsBytes(frame.Pixels.AsSpan()).ToArray());
        });

        Assert.Equal(expected, geometry);
        Assert.Contains(expected + "2" + loc.Get("data.weather.level.label"), text);
        Assert.Equal(wanted, canvas);

        UiNavigation.InvokeControl(ui, editor, "Edt.Tb.Data.Preview");
        var shown = ui.Invoke(() =>
        {
            var preview = editor.OwnedWindows.OfType<PreviewWindow>().Single();
            preview.Refresh();
            return Pixels(preview.LastFrame!);
        });
        Assert.Equal(wanted, shown);
    }
}
