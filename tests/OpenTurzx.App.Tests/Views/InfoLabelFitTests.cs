// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.ViewModels;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T1612: on the Info page no metric label may run into its value, in any language.
[Collection("Views")]
public sealed class InfoLabelFitTests
{
    private static readonly string[] Rows =
    {
        "Info.Cpu.Temp", "Info.Cpu.Clock", "Info.Cpu.Fan",
        "Info.Gpu.Temp", "Info.Gpu.Clock", "Info.Gpu.Fan",
        "Info.Ram.Free", "Info.Ram.Used",
    };

    [Theory]
    [InlineData("cs")]
    [InlineData("de")]
    [InlineData("en")]
    [InlineData("fr")]
    [InlineData("hu")]
    [InlineData("it")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("pl")]
    [InlineData("sk")]
    [InlineData("ua")]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    public void MetricLabel_EndsBeforeItsValue(string lang)
    {
        using var ui = new UiSession();
        var win = T072InfoLayoutTests.Open(ui, ThemeMode.Dark, src: new Widest(), lang: lang);
        ui.Invoke(() =>
        {
            var failures = new List<string>();
            foreach (var id in Rows)
            {
                var value = (TextBlock)(T072InfoLayoutTests.FindId(win, id) ?? throw new InvalidOperationException(id));
                var grid = (Grid)value.Parent;
                var label = grid.Children.OfType<TextBlock>().Single(t => !ReferenceEquals(t, value));
                Assert.NotEqual("—", value.Text);
                Assert.NotEmpty(label.Text);

                var labelEnd = T072InfoLayoutTests.Box(label, grid).Left + TextWidth(label);
                var valueStart = T072InfoLayoutTests.Box(value, grid).Right - TextWidth(value);
                if (labelEnd >= valueStart)
                {
                    failures.Add($"{lang} {id}: '{label.Text}' ends {labelEnd:0.0}, '{value.Text}' starts {valueStart:0.0}");
                }
            }

            Assert.True(failures.Count == 0, string.Join("; ", failures));
        });
    }

    private static double TextWidth(TextBlock t) => new FormattedText(
        t.Text, CultureInfo.InvariantCulture, t.FlowDirection,
        new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch),
        t.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(t).PixelsPerDip).WidthIncludingTrailingWhitespace;

    // Widest realistic reading per row: 100 °C shown as 212°, 9999M, 9999R, 192 GiB in MiB.
    private sealed class Widest : IInfoTelemetrySource
    {
        private static readonly Dictionary<string, object?> V = new()
        {
            ["cpu.temp"] = 100, ["cpu.clock"] = 9999, ["cpu.fan"] = 9999,
            ["gpu.temp"] = 100, ["gpu.clock"] = 9999, ["gpu.fan"] = 9999,
            ["ram.total"] = 196608, ["ram.free"] = 196608, ["ram.used"] = 196608,
        };

        public IReadOnlyList<string> FixedDrives => Array.Empty<string>();
        public bool SafeMode => false;
        public bool Fahrenheit => true;
        public object? Get(string key, string sub = "") => V.TryGetValue(key, out var v) ? v : null;
        public IReadOnlyList<object?> GetHistory(string key, string sub, int n) => Array.Empty<object?>();
    }
}
