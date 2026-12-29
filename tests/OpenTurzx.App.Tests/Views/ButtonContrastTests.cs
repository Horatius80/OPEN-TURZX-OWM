// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// S21 USER decisions 2026-11-18: blue buttons (soft-white on darker fill >= 4.5:1) and disabled buttons
// (dim text 2.0-2.5:1) in both themes; Light.xaml and Dark.xaml define the same keys.
public class ButtonContrastTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static Dictionary<string, string> Load(string file)
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "src", "OpenTurzx.App", "Themes", file)))
            dir = Path.GetDirectoryName(dir) ?? throw new FileNotFoundException(file);
        return XDocument.Load(Path.Combine(dir, "src", "OpenTurzx.App", "Themes", file)).Root!.Elements()
            .Where(e => e.Attribute(X + "Key") is not null)
            .ToDictionary(e => (string)e.Attribute(X + "Key")!, e => (string?)e.Attribute("Color") ?? "");
    }

    private static double L(string argb)
    {
        double C(int s) { var v = Convert.ToInt32(argb.Substring(s, 2), 16) / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * C(3) + 0.7152 * C(5) + 0.0722 * C(7);
    }

    private static double Ratio(string a, string b)
    {
        var (x, y) = (L(a), L(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Theory]
    [InlineData("Light.xaml", "S18.Br.BtnText", "S18.Br.BtnFill")]
    [InlineData("Dark.xaml", "S18.Br.BtnText", "S18.Br.BtnFill")]
    [InlineData("Light.xaml", "S18.Br.BtnText", "S21.Br.BtnBlueFill")]
    [InlineData("Dark.xaml", "S18.Br.BtnText", "S21.Br.BtnBlueFill")]
    public void Button_Pair_Meets_4_5(string file, string fg, string bg)
    {
        var t = Load(file);
        Assert.True(Ratio(t[fg], t[bg]) >= 4.5, $"{file} {fg}/{bg} = {Ratio(t[fg], t[bg]):F2}");
    }

    // User decision 2026-11-18 (supersedes the 4.5:1 disabled rule): disabled text is deliberately dim,
    // 2.0-2.5:1 on the disabled fill (disabled controls are WCAG-exempt).
    [Theory]
    [InlineData("Light.xaml")]
    [InlineData("Dark.xaml")]
    public void Disabled_Button_Text_Is_Dim_2_0_To_2_5(string file)
    {
        var t = Load(file);
        var r = Ratio(t["S18.Br.BtnOffText"], t["S18.Br.BtnOffFill"]);
        Assert.InRange(r, 2.0, 2.5);
    }

    [Fact]
    public void Light_And_Dark_Define_Same_Keys() =>
        Assert.Equal(Load("Light.xaml").Keys.OrderBy(k => k), Load("Dark.xaml").Keys.OrderBy(k => k));
}
