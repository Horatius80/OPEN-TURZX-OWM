// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenTurzx.App.Shell;
using Xunit;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// S14 sec 2.2 + tasks U2 (Themes\Common.xaml + Themes\Cards.xaml: card, hero card, chip, section header,
// meter bar styles and metrics) and U3 (Themes\Controls.xaml: implicit styles for Button, ToggleButton,
// CheckBox, ComboBox, TextBox, ScrollBar, Slider). Resources are resolved through the same merge chain the app
// uses (ThemeManager.Apply). Off-screen STA window via UiSession; brushes are sampled, never screen pixels.
// Spec names no style keys; the key names below are the contract for U2/U3 (see report).
[Collection("Views")]
public class S14StyleTests
{
    // U2 style keys (card, hero card, chip, section header, meter bar).
    private static readonly string[] U2StyleKeys =
    {
        "Style.Card", "Style.Card.Hero", "Style.Chip", "Style.SectionHeader", "Style.MeterBar",
    };

    // U2 metric keys (S14 2.1 radii, spacing, meter bar size).
    private static readonly string[] U2MetricKeys =
    {
        "Metric.Radius.Card", "Metric.Radius.Control", "Metric.Radius.Chip",
        "Metric.Padding.Card", "Metric.Meter.Height", "Metric.Meter.Radius",
    };

    // U3 implicit control styles (S14 2.2 list).
    private static readonly Type[] U3ControlTypes =
    {
        typeof(Button), typeof(ToggleButton), typeof(CheckBox), typeof(ComboBox),
        typeof(TextBox), typeof(ScrollBar), typeof(Slider),
    };

    // Dark Tok.* brushes a rendered ScrollBar thumb/track may legitimately use.
    private static readonly string[] DarkTokBrushKeys =
    {
        "Tok.Surface.Window", "Tok.Surface.Card", "Tok.Surface.CardBody", "Tok.Stroke.Card",
        "Tok.Bar.Track", "Tok.Text.Primary", "Tok.Text.Secondary", "Tok.Accent", "Tok.Focus.Ring",
    };

    private static readonly string[] BrushProperties = { "Background", "Foreground", "BorderBrush", "Stroke", "Fill" };

    // ---- U2: style keys exist in the merged resources, dark and light ----

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void S14_U2_StyleAndMetricKeys_ExistInMergedResources(ThemeMode mode)
    {
        using var ui = new UiSession();
        var missing = ui.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(mode, host.Resources);
            var list = new List<string>();
            list.AddRange(U2StyleKeys.Where(k => host.TryFindResource(k) is not Style).Select(k => "style " + k));
            list.AddRange(U2MetricKeys.Where(k => host.TryFindResource(k) is null).Select(k => "metric " + k));
            return list;
        });
        Assert.Empty(missing);
    }

    // ---- U2: every card/chip/section/meter style paints only with Tok.* brushes that resolve in this mode ----

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void S14_U2_CardStyles_UseTokBrushes_InDarkAndLight(ThemeMode mode)
    {
        using var ui = new UiSession();
        var issues = ui.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(mode, host.Resources);
            var all = new List<string>();
            foreach (var key in U2StyleKeys)
            {
                all.AddRange(TokViolations(host, key, host.TryFindResource(key) as Style));
            }
            return all;
        });
        Assert.Empty(issues);
    }

    // ---- U2: card radius 12 and padding 16, chip radius 999 (S14 2.1 radii/spacing, 2.2 card) ----

    [Fact]
    public void S14_U2_CardStyle_RadiusAndPadding_MatchSpec()
    {
        using var ui = new UiSession();
        var result = ui.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(ThemeMode.Dark, host.Resources);
            var card = host.TryFindResource("Style.Card") as Style;
            var chip = host.TryFindResource("Style.Chip") as Style;
            return (
                Radius: SetterScalar(host, card, "CornerRadius"),
                Padding: SetterScalar(host, card, "Padding"),
                ChipRadius: SetterScalar(host, chip, "CornerRadius"));
        });
        Assert.Equal(12d, result.Radius);
        Assert.Equal(16d, result.Padding);
        Assert.Equal(999d, result.ChipRadius);
    }

    // ---- U2: metric values per spec (independent of theme) ----

    [Fact]
    public void S14_U2_Metrics_MatchSpecValues()
    {
        using var ui = new UiSession();
        var values = ui.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(ThemeMode.Dark, host.Resources);
            return new Dictionary<string, double>
            {
                ["Metric.Radius.Card"] = Scalar(host.TryFindResource("Metric.Radius.Card")),
                ["Metric.Radius.Control"] = Scalar(host.TryFindResource("Metric.Radius.Control")),
                ["Metric.Radius.Chip"] = Scalar(host.TryFindResource("Metric.Radius.Chip")),
                ["Metric.Padding.Card"] = Scalar(host.TryFindResource("Metric.Padding.Card")),
                ["Metric.Meter.Height"] = Scalar(host.TryFindResource("Metric.Meter.Height")),
                ["Metric.Meter.Radius"] = Scalar(host.TryFindResource("Metric.Meter.Radius")),
            };
        });
        Assert.Equal(12d, values["Metric.Radius.Card"]);
        Assert.Equal(8d, values["Metric.Radius.Control"]);
        Assert.Equal(999d, values["Metric.Radius.Chip"]);
        Assert.Equal(16d, values["Metric.Padding.Card"]);
        Assert.Equal(6d, values["Metric.Meter.Height"]);
        Assert.Equal(3d, values["Metric.Meter.Radius"]);
    }

    // ---- U3: implicit control styles exist and paint only with Tok.* brushes, dark and light ----

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void S14_U3_ImplicitControlStyles_UseTokBrushes(ThemeMode mode)
    {
        using var ui = new UiSession();
        var issues = ui.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(mode, host.Resources);
            var all = new List<string>();
            foreach (var type in U3ControlTypes)
            {
                all.AddRange(TokViolations(host, type.Name, host.TryFindResource(type) as Style));
            }
            return all;
        });
        Assert.Empty(issues);
    }

    // ---- U3: rendered off-screen ScrollBar in dark: thumb and track brushes are Tok.*, not system grey ----

    [Fact]
    public void S14_U3_ScrollBar_RenderedDark_ThumbAndTrackAreTokNotSystemGrey()
    {
        using var ui = new UiSession();
        ScrollBar? sb = null;
        ui.ShowOffscreen(() =>
        {
            sb = new ScrollBar
            {
                Orientation = Orientation.Vertical, Minimum = 0, Maximum = 100, ViewportSize = 20, Value = 10,
                Width = 16, Height = 200,
            };
            var win = new Window { Content = sb };
            ThemeManager.Apply(ThemeMode.Dark, win.Resources);
            return win;
        });

        var sample = ui.Invoke(() =>
        {
            sb!.ApplyTemplate();
            sb.UpdateLayout();
            var thumb = FindDescendant<Thumb>(sb);
            var thumbBrush = thumb?.Background ?? FindDescendant<Border>(thumb)?.Background;
            var dark = DarkTokBrushKeys
                .Select(k => (sb.TryFindResource(k) as SolidColorBrush)?.Color)
                .Where(c => c.HasValue).ToList();
            var grey = new List<Color?>
            {
                SystemColors.ScrollBarColor, SystemColors.ControlColor,
                SystemColors.ControlLightColor, SystemColors.ControlLightLightColor,
            };
            return (
                Height: sb.ActualHeight,
                Thumb: thumb is null ? null : (thumbBrush as SolidColorBrush)?.Color,
                Track: (sb.Background as SolidColorBrush)?.Color,
                Dark: dark,
                Grey: grey,
                ThumbFound: thumb is not null);
        });

        Assert.True(sample.Height > 0, "ScrollBar was not laid out off-screen.");
        Assert.True(sample.ThumbFound, "ScrollBar template has no Thumb.");
        Assert.NotNull(sample.Thumb);
        Assert.NotNull(sample.Track);
        Assert.Contains(sample.Thumb, sample.Dark);
        Assert.DoesNotContain(sample.Thumb, sample.Grey);
        Assert.Contains(sample.Track, sample.Dark);
        Assert.DoesNotContain(sample.Track, sample.Grey);
    }

    // ---- U3: focus visual of Button and TextBox is Tok.Focus.Ring, dark and light ----

    [Theory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void S14_U3_FocusVisual_ButtonAndTextBox_UseTokFocusRing(ThemeMode mode)
    {
        using var ui = new UiSession();
        var strokes = ui.Invoke(() =>
        {
            var host = new Border();
            ThemeManager.Apply(mode, host.Resources);
            return new[] { typeof(Button), typeof(TextBox) }
                .Select(t => (Name: t.Name, Stroke: FocusStrokeKey(host.TryFindResource(t) as Style)))
                .ToList();
        });
        Assert.Equal(2, strokes.Count);
        Assert.All(strokes, s => Assert.Equal("Tok.Focus.Ring", s.Stroke));
    }

    // ---- helpers (STA thread only) ----

    private static List<string> TokViolations(FrameworkElement host, string name, Style? style)
    {
        var issues = new List<string>();
        if (style is null)
        {
            issues.Add($"{name}: no style resolved");
            return issues;
        }

        var brushSetters = style.Setters.OfType<Setter>()
            .Where(s => s.Property is not null && BrushProperties.Contains(s.Property.Name))
            .ToList();
        if (brushSetters.Count == 0)
        {
            issues.Add($"{name}: no brush setters");
        }

        foreach (var setter in brushSetters)
        {
            var prop = setter.Property!.Name;
            if (setter.Value is DynamicResourceExtension dyn && dyn.ResourceKey is string key && 
                (key.StartsWith("Tok.", StringComparison.Ordinal) || key.StartsWith("S18.Br.", StringComparison.Ordinal))) // both sets follow the theme
            {
                if (host.TryFindResource(key) is not SolidColorBrush)
                {
                    issues.Add($"{name}.{prop}: {key} does not resolve to SolidColorBrush");
                }
            }
            else
            {
                issues.Add($"{name}.{prop}: not a Tok.* or S18.Br.* DynamicResource ({setter.Value?.GetType().Name ?? "null"})");
            }
        }

        return issues;
    }

    private static string? FocusStrokeKey(Style? style)
    {
        if (style is null)
        {
            return null;
        }

        var focus = style.Setters.OfType<Setter>()
            .FirstOrDefault(s => s.Property?.Name == "FocusVisualStyle")?.Value as Style;
        var stroke = focus?.Setters.OfType<Setter>().FirstOrDefault(s => s.Property?.Name == "Stroke");
        return (stroke?.Value as DynamicResourceExtension)?.ResourceKey as string;
    }

    private static double? SetterScalar(FrameworkElement host, Style? style, string property)
    {
        var setter = style?.Setters.OfType<Setter>().FirstOrDefault(s => s.Property?.Name == property);
        if (setter is null)
        {
            return null;
        }

        var value = setter.Value is DynamicResourceExtension dyn ? host.TryFindResource(dyn.ResourceKey) : setter.Value;
        return Scalar(value);
    }

    private static double Scalar(object? value) => value switch
    {
        double d => d,
        CornerRadius c => c.TopLeft,
        Thickness t => t.Left,
        int i => i,
        _ => double.NaN,
    };

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root is null)
        {
            return null;
        }

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
