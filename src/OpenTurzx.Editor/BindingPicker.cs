// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Editor;

public enum BindingAvailability { Live, Fake, Unavailable }

public sealed record SubChoice(string Value, string Display);

public sealed record BindingRow(string NeutralId, string? LegacyKey, string Group, string? Unit, bool Numeric,
    string SampleText, BindingAvailability Availability, string? Reason, string? CustomDisplayName = null)
{
    // S15 6.9: localised name (data.<id>.name), raw id as fallback; group heading via data.group.<group>.
    public string DisplayName => CustomDisplayName ?? OpenTurzx.Core.Localization.DataNames.Of(NeutralId);

    public string GroupName => OpenTurzx.Core.Localization.DataNames.GroupOf(Group);
}

// E19/E20 binding picker (S11 2.8). Rows come from the S06 TelemetryCatalogue + live extra HW sensors.
public sealed class BindingPicker(
    Func<string, string> fakeSample,
    IReadOnlySet<string> unavailableNeutralIds,
    Func<IReadOnlyList<OpenTurzx.Core.Telemetry.Providers.ExtraSensor>>? extraSensors = null,
    Func<string, string?>? liveSensorValue = null,
    Func<IReadOnlySet<string>?>? supportedHardwareKeys = null)
{
    public const string UnavailableReason = "Provider off, safe mode or sensor not available";

    public Func<string, string> FakeSample => fakeSample;
    public IReadOnlySet<string> UnavailableNeutralIds => unavailableNeutralIds;

    private static readonly string[] ExtraGroupOrder =
    {
        "extra.cpu.load", "extra.cpu.clock", "extra.cpu.power", "extra.cpu.voltage", "extra.cpu",
        "extra.mb", "extra.gpu", "extra.ram", "extra.storage",
        "extra.cooler", "extra.psu", "extra.battery", "extra.other",
    };

    // One row per S06 catalogue key (filtered to HW-supported optional keys), plus HW-grouped extra sensors.
    public IReadOnlyList<BindingRow> Rows(string elementKind, string? currentBoundKey = null)
    {
        bool numericOnly = elementKind is "ring" or "bar" or "chart" or "needle";
        string? currentNeutral = currentBoundKey is null ? null : (TelemetryCatalogue.Resolve(currentBoundKey)?.NeutralId ?? currentBoundKey);
        IReadOnlySet<string>? present = supportedHardwareKeys?.Invoke();
        var rows = new List<BindingRow>();
        foreach (TelemetryRow r in TelemetryCatalogue.Rows)
        {
            bool numeric = r.Type == TelemetryValueType.Number;
            if (numericOnly && !numeric)
            {
                continue;
            }
            if (present is not null
                && TelemetryCatalogue.HardwareOptionalKeys.Contains(r.NeutralId)
                && !present.Contains(r.NeutralId)
                && !string.Equals(r.NeutralId, currentNeutral, StringComparison.Ordinal))
            {
                continue;
            }
            int dot = r.NeutralId.IndexOf('.');
            string group = dot > 0 ? r.NeutralId[..dot] : r.NeutralId;
            bool unavailable = unavailableNeutralIds.Contains(r.NeutralId);
            rows.Add(new BindingRow(r.NeutralId, r.LegacyKey, group, r.Unit, numeric,
                unavailable ? "--" : fakeSample(r.NeutralId),
                unavailable ? BindingAvailability.Unavailable : BindingAvailability.Fake,
                unavailable ? UnavailableReason : null));
        }
        if (extraSensors is not null)
        {
            var extras = extraSensors()
                .Select((s, idx) => (Sensor: s, Group: OpenTurzx.Core.Telemetry.Providers.ExtraSensorProvider.HardwareGroupOf(s.Id), Idx: idx))
                .OrderBy(t =>
                {
                    int gi = Array.IndexOf(ExtraGroupOrder, t.Group);
                    return gi < 0 ? ExtraGroupOrder.Length : gi;
                })
                .ThenBy(t => t.Idx);

            foreach (var (s, group, _) in extras)
            {
                bool unavailable = unavailableNeutralIds.Contains(s.Key);
                string? live = liveSensorValue?.Invoke(s.Id);
                string baseName = string.IsNullOrWhiteSpace(s.Name) ? s.Key : s.Name;
                string display = !string.IsNullOrEmpty(live) ? $"{baseName} ({live})" : baseName;
                rows.Add(new BindingRow(s.Key, null, group, s.Unit, true,
                    unavailable ? "--" : (live ?? fakeSample(s.Key)),
                    unavailable ? BindingAvailability.Unavailable : (live is not null ? BindingAvailability.Live : BindingAvailability.Fake),
                    unavailable ? UnavailableReason : null,
                    display));
            }
        }
        return rows;
    }

    // Binding is allowed for unavailable keys; returns the command that sets the binding key.
    public IEditorCommand? Choose(EditorDocument document, string elementId, string key)
    {
        OpenElement? e = document.Find(elementId);
        if (key == "none")
        {
            return e is not null && e.Kind is "label" or "ring" or "bar" or "chart" or "needle" ? new ClearBindingCommand(elementId) : null;
        }
        if (e is null || e.Kind is not ("label" or "ring" or "bar" or "chart" or "needle") || key.Length is 0 or > 64 || key.Contains('|'))
        {
            return null;
        }
        TelemetryRow? row = TelemetryCatalogue.Resolve(key);
        if (row is not null && e.Kind is "ring" or "bar" or "chart" or "needle" && row.Type != TelemetryValueType.Number)
        {
            return null;
        }
        return new SetBindingCommand(elementId, key);
    }

    // Sub list for disk keys (orig TE:1019-1070): drive letters C..P, disks 1..10; other keys: empty (picker hidden).
    public IReadOnlyList<SubChoice> SubChoices(string key, IReadOnlyList<string> diskNames, string? currentSub = null)
    {
        string id = TelemetryCatalogue.Resolve(key)?.NeutralId ?? key;
        var list = new List<SubChoice>();
        bool letters = id == "disk.volume.used";
        if (letters)
        {
            for (char c = 'C'; c <= 'P'; c++)
            {
                list.Add(new SubChoice(c.ToString(), c.ToString()));
            }
        }
        else if (id is "disk.temp" or "disk.activity")
        {
            for (int n = 1; n <= 10; n++)
            {
                string name = n <= diskNames.Count ? diskNames[n - 1] : "";
                list.Add(new SubChoice(n.ToString(), string.IsNullOrWhiteSpace(name) ? n.ToString() : n + " " + name));
            }
        }
        else
        {
            return list;
        }
        string cur = currentSub?.Trim() ?? "";
        if (letters)
        {
            cur = cur.TrimEnd(':').ToUpperInvariant();
        }
        if (cur.Length > 0 && !list.Any(x => x.Value == cur))
        {
            list.Add(new SubChoice(cur, cur));
        }
        return list;
    }

    // Sets only the binding Sub for disk.* bindings.
    public IEditorCommand? ChooseSub(EditorDocument document, string elementId, string sub)
    {
        OpenElement? e = document.Find(elementId);
        if (e is null || e.Kind is not ("label" or "ring" or "bar" or "chart" or "needle") || e.Binding is null
            || sub is null || sub.Length > 64 || sub.Contains('|'))
        {
            return null;
        }
        string id = TelemetryCatalogue.Resolve(e.Binding.Key)?.NeutralId ?? e.Binding.Key;
        return id.StartsWith("disk.", StringComparison.Ordinal) ? new SetBindingSubCommand(elementId, sub) : null;
    }

    // "unavailable" when the bound key is unavailable (E20 badge), otherwise null.
    public string? BadgeFor(OpenElement element)
    {
        if (element.Binding is null)
        {
            return null;
        }
        TelemetryRow? row = TelemetryCatalogue.Resolve(element.Binding.Key);
        return row is not null && unavailableNeutralIds.Contains(row.NeutralId) ? "unavailable" : null;
    }
}
