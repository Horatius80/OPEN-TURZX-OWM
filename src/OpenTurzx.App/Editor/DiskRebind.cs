// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.App.Editor;

/// <summary>
/// Pure planner for disk rebind: conflict detection and plan generation.
/// No WMI, no UI, no wiring into EditorViewModel.
/// </summary>
public static class DiskRebind
{
    /// <summary>
    /// Returns the binding key for disk elements ("disk.volume.used" or "disk.temp"),
    /// or empty string for non-disk elements.
    /// </summary>
    public static string KindOf(OpenElement element)
    {
        if (element.Binding is null)
            return "";

        string key = element.Binding.Key;
        if (key == "disk.volume.used" || key == "disk.temp")
            return key;

        return "";
    }

    /// <summary>
    /// Returns elements that conflict with existing bindings.
    /// A conflict occurs when a copy has the same Key and non-empty Sub as an existing element.
    /// Sub comparison is case-insensitive.
    /// </summary>
    public static IReadOnlyList<OpenElement> Conflicts(IReadOnlyList<OpenElement> existing, IReadOnlyList<OpenElement> copies)
    {
        var conflicts = new List<OpenElement>();

        // Build a map of existing disk bindings: Key -> Set of Sub (lowercase)
        var existingBindings = new Dictionary<string, HashSet<string>>();
        foreach (var el in existing)
        {
            string kind = KindOf(el);
            if (kind == "")
                continue;

            string sub = NormalizeSub(el.Binding!.Sub);
            if (!existingBindings.TryGetValue(kind, out var subs))
            {
                subs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                existingBindings[kind] = subs;
            }
            subs.Add(sub);
        }

        // Check each copy for conflicts
        foreach (var el in copies)
        {
            string kind = KindOf(el);
            if (kind == "")
                continue;

            string sub = NormalizeSub(el.Binding!.Sub);
            if (sub == "")
                continue; // Empty sub never conflicts

            if (existingBindings.TryGetValue(kind, out var subs) && subs.Contains(sub))
            {
                conflicts.Add(el);
            }
        }

        return conflicts;
    }

    /// <summary>
    /// Represents a rebind plan entry: which element to rebind to which new sub.
    /// </summary>
    public record RebindEntry(OpenBarElement Element, string NewSub);

    /// <summary>
    /// Generates a rebind plan for conflicting elements.
    /// Returns null if no plan exists (not enough free instances).
    /// </summary>
    /// <param name="existing">Existing disk elements</param>
    /// <param name="conflicts">Conflicting elements (from Conflicts())</param>
    /// <param name="snapshot">Disk snapshot with available letters and count</param>
    public static IReadOnlyList<RebindEntry>? Plan(
        IReadOnlyList<OpenBarElement> existing,
        IReadOnlyList<OpenBarElement> conflicts,
        DiskSnapshot snapshot)
    {
        if (conflicts.Count == 0)
            return null;

        // Filter out conflicts with empty subs (they don't need rebinding)
        var nonEmptyConflicts = conflicts.Where(c => !string.IsNullOrEmpty(NormalizeSub(c.Binding!.Sub))).ToList();
        if (nonEmptyConflicts.Count == 0)
            return null;

        // Collect all used subs from existing elements
        var usedSubs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in existing)
        {
            string kind = KindOf(el);
            if (kind == "")
                continue;

            string sub = NormalizeSub(el.Binding!.Sub);
            if (sub != "")
                usedSubs.Add(sub);
        }

        // Determine available free subs
        var freeSubs = new List<string>();
        if (nonEmptyConflicts[0].Binding!.Key == "disk.temp")
        {
            // disk.temp uses numeric indices 1..DiskCount (1-based)
            for (int i = 1; i <= snapshot.DiskCount; i++)
            {
                string sub = i.ToString();
                if (!usedSubs.Contains(sub))
                    freeSubs.Add(sub);
            }
        }
        else
        {
            // disk.volume.used uses drive letters
            foreach (string letter in snapshot.Letters)
            {
                string sub = NormalizeSub(letter);
                if (!usedSubs.Contains(sub))
                    freeSubs.Add(sub);
            }
        }

        if (freeSubs.Count < nonEmptyConflicts.Count)
            return null;

        // Generate plan: assign free subs to conflicts in order
        var plan = new List<RebindEntry>();
        for (int i = 0; i < nonEmptyConflicts.Count; i++)
        {
            plan.Add(new RebindEntry(nonEmptyConflicts[i], freeSubs[i]));
        }

        return plan;
    }

    /// <summary>
    /// Normalizes a sub value: trims trailing colon for drive letters, case-insensitive.
    /// </summary>
    private static string NormalizeSub(string sub)
    {
        // Remove trailing colon if present (C: -> C)
        if (sub.Length > 1 && sub.EndsWith(":"))
            return sub.Substring(0, sub.Length - 1);
        return sub;
    }
}

/// <summary>
/// Disk snapshot: available drive letters and total disk count.
/// </summary>
public record DiskSnapshot(IReadOnlyList<string> Letters, int DiskCount);
