// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using OpenTurzx.App.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

// T360 (PM slice 28, A-005 + A-027): tray tooltip = "Open TURZX" (+ version, no {product} leak),
// About version label + project link row present 1:1.
// RED: BuildTrayTooltip / TrayTooltipText / internal AppVersion do not exist yet.
[Collection("Views")]
public class TrayAboutT360Tests
{
    private const string Brand = "Open TURZX";

    private static Type AppBootstrapType => typeof(OpenTurzx.App.AppBootstrap);

    private static MethodInfo BuildTrayTooltipMethod()
    {
        var m = AppBootstrapType.GetMethod("BuildTrayTooltip", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.True(m is not null, "seam missing: AppBootstrap.BuildTrayTooltip(string, string)");
        return m!;
    }

    private static string BuildTrayTooltip(string label, string version) =>
        (string)BuildTrayTooltipMethod().Invoke(null, new object?[] { label, version })!;

    private static string TrayTooltipText()
    {
        var f = AppBootstrapType.GetField("TrayTooltipText", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(f is not null, "seam missing: AppBootstrap.TrayTooltipText");
        return (string)f!.GetRawConstantValue()!;
    }

    private static string AppVersion()
    {
        var m = typeof(AboutView).GetMethod("AppVersion", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.True(m is not null, "seam missing: AboutView.AppVersion() must be internal");
        return (string)m!.Invoke(null, null)!;
    }

    [Fact]
    public void TrayTooltip_Constant_IsOpenTurzxBrand()
    {
        Assert.Equal(Brand, TrayTooltipText());
    }

    [Fact]
    public void TrayTooltip_WithVersion_AppendsVersionWithoutDanglingSpace()
    {
        var tip = BuildTrayTooltip(Brand, "1.2.3");

        Assert.Equal(Brand + " 1.2.3", tip);
        Assert.False(tip.EndsWith(' '));
        Assert.DoesNotContain("{product}", tip);
    }

    [Fact]
    public void TrayTooltip_NullOrEmptyVersion_NoTrailingSpace_NoProductPlaceholder()
    {
        var empty = BuildTrayTooltip(Brand, "");
        var nullVersion = BuildTrayTooltip(Brand, null!);

        Assert.Equal(Brand, empty);
        Assert.Equal(Brand, nullVersion);
        Assert.DoesNotContain("{product}", empty);
        Assert.DoesNotContain("{product}", nullVersion);
        Assert.False(empty.EndsWith(' '));
        Assert.False(nullVersion.EndsWith(' '));
    }

    [Fact]
    public void TrayTooltip_LabelIsRawProductPlaceholder_NeverLeaksIntoVisibleText()
    {
        // A-005: the lang value "tray.tooltip.label" is "{product} {version}"; the visible tooltip must not contain it.
        var tip = BuildTrayTooltip("{product} {version}", "9.8.7");

        Assert.DoesNotContain("{product}", tip);
        Assert.DoesNotContain("{version}", tip);
        Assert.Contains("9.8.7", tip);
        Assert.StartsWith(Brand, tip);
    }

    [Fact]
    public void AboutView_VersionLabel_UsesInformationalVersion_ShortFormAndHashSplit()
    {
        using var ui = new UiSession();
        var view = ui.Invoke(() => new AboutView());

        var version = AppVersion();
        Assert.False(string.IsNullOrWhiteSpace(version), "About version must resolve (InformationalVersion or AssemblyFileVersion).");

        ui.ShowOffscreen(() => new Window { Content = view });
        ui.Invoke(() => view.UpdateLayout());

        var info = ui.Invoke(() =>
        {
            var text = FindNamed<TextBlock>(view, "VersionText").Text;
            var automation = AutomationProperties.GetName(FindNamed<TextBlock>(view, "VersionText"));
            var hash = FindNamed<TextBlock>(view, "HashText");
            var hashVisible = hash.Visibility;
            var hashText = hash.Text;
            return (Text: text, Automation: automation, HashVisible: hashVisible, HashText: hashText);
        });

        Assert.Equal(version, info.Automation);
        var plus = version.IndexOf('+');
        if (plus > 0)
        {
            Assert.Equal(version[..plus], info.Text);
            Assert.Equal(Visibility.Visible, info.HashVisible);
            Assert.False(string.IsNullOrEmpty(info.HashText));
        }
        else
        {
            Assert.Equal(version, info.Text);
            Assert.Equal(Visibility.Collapsed, info.HashVisible);
        }
    }

    // T691: replaces AboutView_HasProjectLinkRow_NoVendorLink (superseded by USER 2026-12-13).
    [Fact]
    public void AboutView_HasProjectAndVendorThemesLinkRows()
    {
        using var ui = new UiSession();
        var view = ui.Invoke(() => new AboutView());
        ui.ShowOffscreen(() => new Window { Content = view });
        ui.Invoke(() => view.UpdateLayout());

        var buttons = ui.Invoke(() => view.FindVisualDescendants<Button>()
            .Where(b => !string.IsNullOrEmpty(AutomationProperties.GetAutomationId(b)))
            .ToArray());

        var ids = ui.Invoke(() => buttons
            .Select(b => AutomationProperties.GetAutomationId(b))
            .ToArray());

        Assert.Contains("Abt.Link.Project", ids);
        Assert.Contains("Abt.Link.VendorThemes", ids);
    }

    private static T FindNamed<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        foreach (var d in root.FindVisualDescendants<T>())
        {
            if (d.Name == name) return d;
        }
        throw new InvalidOperationException($"Element '{name}' of type {typeof(T).Name} not found in AboutView.");
    }
}

internal static class TrayAboutT360Extensions
{
    public static IEnumerable<T> FindVisualDescendants<T>(this DependencyObject root) where T : DependencyObject
    {
        if (root is Visual)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var d in child.FindVisualDescendants<T>()) yield return d;
            }
        }
    }
}
