// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Localization;
using OpenTurzx.Core.Telemetry;
using Xunit;

namespace OpenTurzx.Editor.Tests;

// T644 (PM A-170/A-171): every S06 catalogue row is offered by the sensor picker with a readable name and its unit.
// Type, decimals, interval and unknown keys are covered by TelemetryCatalogueTests T04/T05 in Core.Tests.
[Collection(nameof(SensorCatalogueCollection))]
public sealed class SensorCatalogueTests : IDisposable
{
    private readonly LocalizationService? _previous = DataNames.Pack;

    public SensorCatalogueTests() =>
        DataNames.Pack = new LocalizationService(new LocalizationOptions { ShippedDir = LangDir(), Setting = "en" });

    public void Dispose() => DataNames.Pack = _previous;

    [Fact]
    public void EveryCatalogueRow_IsOfferedWithNameAndUnit()
    {
        var picker = new BindingPicker(id => "S:" + id, new HashSet<string>());
        IReadOnlyList<BindingRow> offered = picker.Rows("label");

        Assert.NotEmpty(TelemetryCatalogue.Rows);
        var failures = new List<string>();
        foreach (TelemetryRow row in TelemetryCatalogue.Rows)
        {
            BindingRow[] hits = offered.Where(o => o.NeutralId == row.NeutralId).ToArray();
            if (hits.Length != 1)
            {
                failures.Add($"{row.NeutralId}: offered {hits.Length} times");
                continue;
            }
            string name = hits[0].DisplayName;
            if (string.IsNullOrWhiteSpace(name) || string.Equals(name, row.NeutralId, StringComparison.Ordinal)) // fallback = exact id; "FPS" for "fps" is a real name
            {
                failures.Add($"{row.NeutralId}: name '{name}'");
            }
            if (hits[0].Unit != row.Unit)
            {
                failures.Add($"{row.NeutralId}: unit '{hits[0].Unit}', expected '{row.Unit}'");
            }
        }

        Assert.True(failures.Count == 0, string.Join("; ", failures));
    }

    private static string LangDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "lang", "en.json")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "lang");
    }
}

// DataNames.Pack is process-wide state, so this class runs alone.
[CollectionDefinition(nameof(SensorCatalogueCollection), DisableParallelization = true)]
public sealed class SensorCatalogueCollection
{
}
