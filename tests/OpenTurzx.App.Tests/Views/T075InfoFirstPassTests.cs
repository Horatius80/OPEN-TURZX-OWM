// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using OpenTurzx.App.Shell;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T075 RED: Info header metrics (name MaxWidth, unit Margin/Padding) must be final after the FIRST layout pass at a new size.
[Collection("Views")]
public class T075InfoFirstPassTests
{
    private static readonly string[] Cards = { "Info.Cpu.Card", "Info.Gpu.Card", "Info.Ram.Card" };

    private static double[] Metrics(Window win)
    {
        var r = new List<double>();
        foreach (var id in Cards)
        {
            var card = T072InfoLayoutTests.FindId(win, id) ?? throw new InvalidOperationException(id);
            var model = T072InfoLayoutTests.ByTag(card, "Model").First();
            var unit = T072InfoLayoutTests.ByTag(card, "HeroUnit").First();
            r.Add(model.MaxWidth);
            r.Add(unit.Margin.Right);
            r.Add(unit.Margin.Top);
            r.Add(unit.Padding.Bottom);
        }
        return r.ToArray();
    }

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void HeaderMetrics_FirstPassEqualsSecondPass_AfterResize(ThemeMode mode)
    {
        using var ui = new UiSession();
        var win = T072InfoLayoutTests.Open(ui, mode, 1140, 800);
        ui.Invoke(() =>
        {
            win.Width = 1300;
            win.Height = 900;
            win.UpdateLayout();
            var first = Metrics(win);
            win.UpdateLayout();
            var second = Metrics(win);
            Assert.Equal(12, first.Length);
            Assert.True(first.Any(v => v > 0), "metrics must be populated");
            for (int i = 0; i < first.Length; i++)
                Assert.True(Math.Abs(first[i] - second[i]) <= 0.5, $"metric[{i}] first={first[i]} second={second[i]}");
        });
    }
}
