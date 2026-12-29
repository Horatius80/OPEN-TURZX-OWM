// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenTurzx.App.Shell;

// T1050: font step 1-4 for app and editor text. Panel themes, title, dashboard and icon fonts are not listed here.
public static class FontWeightManager
{
    private const int DefaultStep = 2;

    private static readonly (string Heading, string Text)[] Faces =
    {
        ("Roboto Condensed", "Roboto Condensed Light"),
        ("RobotoCondensed Book", "RobotoCondensed SemiLight"),
        ("RobotoCondensed M500", "Roboto Condensed"),
        ("RobotoCondensed SemiBold", "RobotoCondensed Book"),
    };

    private static readonly (string Key, bool Heading)[] Keys =
    {
        ("BodyFontRegular", true), ("S21.BoldFont", true),
        ("BodyFont", false), ("Studio.UiFont", false), ("Type.Family", false),
    };

    // Replaces only the leading face of each key the dictionary (or its merged ones) has; the fallback chain stays.
    public static void Apply(int step, ResourceDictionary target)
    {
        var faces = Faces[step - 1];
        foreach (var (key, heading) in Keys)
        {
            if (!target.Contains(key) || target[key] is not FontFamily old) continue;
            var source = old.Source;
            // The leading face sits between the first '#' and the next comma; pack URIs have commas before the '#'.
            var hash = source.IndexOf('#');
            if (hash < 0) continue;
            var comma = source.IndexOf(',', hash);
            var changed = source[..(hash + 1)] + (heading ? faces.Heading : faces.Text) + (comma < 0 ? "" : source[comma..]);
            if (changed != source) target[key] = new FontFamily(old.BaseUri, changed);
        }
    }

    internal static int LastEffectiveStep { get; set; } = DefaultStep;

    // Controls created after their window loaded (editor pickers) are missed by the window hook.
    internal static void ApplyLastEffective(DependencyObject root) => Apply(LastEffectiveStep, root);

    // Views and the editor merge their own copies of the style dictionaries, which shadow the application ones.
    internal static void Apply(int step, DependencyObject root)
    {
        LastEffectiveStep = step;
        if (root is FrameworkElement element) Apply(step, element.Resources);
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()) Apply(step, child);
        // The settings layout measures label texts.
        if (root is Views.SettingsView settings) settings.Dispatcher.BeginInvoke(settings.ApplyLeftLayout, DispatcherPriority.Loaded);
    }

    // Only one CJK weight is bundled, so those languages always use the default step.
    public static int EffectiveStep(int storedStep, string language) =>
        language is "ja" or "ko" || language.StartsWith("zh", StringComparison.Ordinal) || storedStep < 1 || storedStep > Faces.Length
            ? DefaultStep : storedStep;
}
