// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Linq;
using OpenTurzx.Core.Conversion;
using OpenTurzx.Core.OpenTheme;
using Xunit;

namespace OpenTurzx.Core.Tests.Convert;

public sealed class ConvertV011LossTests
{
    private static byte[] Save(OpenThemeDocument doc)
    {
        using var ms = new MemoryStream();
        OpenThemeWriter.Save(doc, ms);
        return ms.ToArray();
    }

    private static OpenFont TestFont() => new() { Family = "Segoe UI", Fallback = System.Array.Empty<string>(), Size = 18, Align = "left", Color = "#FFFFFF" };

    private static OpenThemeDocument BaseDoc(params OpenElement[] elements) => new()
    {
        SchemaVersion = "1.0",
        Name = "V011LossTest",
        Canvas = new OpenCanvas { Width = 1920, Height = 480 },
        Background = "#000000",
        Elements = elements.ToList(),
    };

    [Fact]
    public void OtToTur_BarAndRingThresholds_EmitLossDiagnostic()
    {
        var bar = new OpenBarElement
        {
            Kind = "bar", Id = "e001", Direction = "ltr", Length = 100, Thickness = 12,
            Thresholds = new OpenThresholds { WarnAt = 70, WarnColor = "#F59E0B", CritAt = 85, CritColor = "#EF4444" },
        };
        var ring = new OpenRingElement
        {
            Kind = "ring", Id = "e002", Diameter = 80, Thickness = 10, Sweep = 360,
            Thresholds = new OpenThresholds { WarnAt = 70, WarnColor = "#F59E0B", CritAt = 85, CritColor = "#EF4444" },
        };

        ConvertResult res = ThemeConverter.Convert(Save(BaseDoc(bar, ring)), ConvertDirection.OtToTur);

        Assert.Equal(ConvertStatus.Warn, res.Status);
        Assert.Equal(2, res.Losses.Count(l => l.Code == "W-LOSS-THRESHOLDS"));
    }

    [Theory]
    [InlineData("forecast3Row")]
    [InlineData("forecast3Col")]
    [InlineData("moonIcon")]
    [InlineData("moonText")]
    [InlineData("moonBoth")]
    public void OtToTur_ForecastAndMoonDisplayModes_DroppedWithLoss(string mode)
    {
        var weather = new OpenWeatherElement
        {
            Kind = "weather", Id = "e001", Field = "text", DisplayMode = mode, Font = TestFont(),
        };

        ConvertResult res = ThemeConverter.Convert(Save(BaseDoc(weather)), ConvertDirection.OtToTur);

        Assert.Equal(ConvertStatus.Warn, res.Status);
        Assert.Equal(0, res.ElementsOut);
        Assert.Contains(res.Losses, l => l.Code == "W-LOSS-WEATHER-MODE");
    }

    [Fact]
    public void OtToTur_WeatherIconModeAndCustomFormat_EmitLossOpt()
    {
        var weather = new OpenWeatherElement
        {
            Kind = "weather", Id = "e001", Field = "text", DisplayMode = "both", Format = "{temp} {hum}%", Font = TestFont(),
        };

        ConvertResult res = ThemeConverter.Convert(Save(BaseDoc(weather)), ConvertDirection.OtToTur);

        Assert.Equal(ConvertStatus.Warn, res.Status);
        Assert.Equal(1, res.ElementsOut);
        Assert.Equal(2, res.Losses.Count(l => l.Code == "W-LOSS-WEATHER-OPT"));
    }

    [Fact]
    public void OtToTur_Layers_EmitLayersLossInsteadOfUnknown()
    {
        var doc = BaseDoc(new OpenLabelElement { Kind = "label", Id = "e001", Text = "Hi", Font = TestFont() });
        doc.Layers = new[] { new OpenLayer { Id = "layer-1", Name = "Texts", Visible = true } };

        ConvertResult res = ThemeConverter.Convert(Save(doc), ConvertDirection.OtToTur);

        Assert.Equal(ConvertStatus.Warn, res.Status);
        Assert.Contains(res.Losses, l => l.Code == "W-LOSS-LAYERS");
        Assert.DoesNotContain(res.Losses, l => l.Code == "W-LOSS-UNKNOWN");
    }

    [Fact]
    public void OtToTur_BundledSilverGadgetsTheme_ConvertsWithoutInternalErrorsAndReportsLosses()
    {
        string themeDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "themes", "4801920", "SilverGadgets"));
        if (!Directory.Exists(themeDir)) return;

        OpenThemeDocument doc = OpenThemeLoader.LoadFolder(themeDir);
        ConvertResult res = ThemeConverter.Convert(Save(doc), ConvertDirection.OtToTur);

        Assert.Equal(ConvertStatus.Warn, res.Status);
        Assert.Empty(res.Errors);
        Assert.NotNull(res.OutputBytes);
        Assert.Contains(res.Losses, l => l.Code == "W-LOSS-LAYERS");
        Assert.Contains(res.Losses, l => l.Code == "W-LOSS-THRESHOLDS");
        Assert.Contains(res.Losses, l => l.Code == "W-LOSS-WEATHER-MODE");
        Assert.DoesNotContain(res.Losses, l => l.Code == "W-LOSS-UNKNOWN");
    }

    [Fact]
    public void WeatherText_FeelsLabelToken_UsesLocalizedDelegate()
    {
        var wx = new OpenWeatherElement { Kind = "weather", Id = "e001", Format = "{feelsLabel} {feels}", Font = TestFont() };
        var textCs = OpenTurzx.Core.Render.WeatherText.For(wx, data: null, feelsWord: () => "Pocitově");
        var textDe = OpenTurzx.Core.Render.WeatherText.For(wx, data: null, feelsWord: () => "Gefühlt");
        var textFallback = OpenTurzx.Core.Render.WeatherText.For(wx, data: null, feelsWord: null);

        Assert.StartsWith("Pocitově", textCs);
        Assert.StartsWith("Gefühlt", textDe);
        Assert.StartsWith("Feels", textFallback);
    }
}
