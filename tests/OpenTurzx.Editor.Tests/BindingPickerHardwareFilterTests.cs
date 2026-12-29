// SPDX-License-Identifier: GPL-3.0-or-later
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Editor;
using Xunit;

namespace OpenTurzx.Editor.Tests;

public sealed class BindingPickerHardwareFilterTests
{
    [Fact]
    public void Rows_HidesUnsupportedHardwareOptionalKeys_KeepsBound_AndGroupsExtrasWithLiveValues()
    {
        var extras = new[]
        {
            new ExtraSensor("/lpc/it8689e/temperature/2", "VRM MOS", "extra.lpc_it8689e_temperature_2", "°C", true),
            new ExtraSensor("/amdcpu/0/load/2", "CPU Core #1", "extra.amdcpu_0_load_2", "%", true),
        };
        var present = new HashSet<string> { "gpu.hotspot", "cpu.max.load" };
        var picker = new BindingPicker(
            _ => "0",
            new HashSet<string>(),
            () => extras,
            id => id == "/amdcpu/0/load/2" ? "26 %" : "41 °C",
            () => present);

        var rows = picker.Rows("label", currentBoundKey: "cpu.ccd2.temp");

        Assert.Contains(rows, r => r.NeutralId == "gpu.hotspot");
        Assert.Contains(rows, r => r.NeutralId == "cpu.max.load");
        Assert.Contains(rows, r => r.NeutralId == "cpu.ccd2.temp"); // kept because currently bound
        Assert.DoesNotContain(rows, r => r.NeutralId == "mb.chipset.temp"); // hidden because not present on HW

        var cpuExtra = Assert.Single(rows, r => r.NeutralId == "extra.amdcpu_0_load_2");
        Assert.Equal("extra.cpu.load", cpuExtra.Group);
        Assert.Equal("CPU Core #1 (26 %)", cpuExtra.DisplayName);

        var mbExtra = Assert.Single(rows, r => r.NeutralId == "extra.lpc_it8689e_temperature_2");
        Assert.Equal("extra.mb", mbExtra.Group);
        Assert.Equal("VRM MOS (41 °C)", mbExtra.DisplayName);
        Assert.True(rows.ToList().IndexOf(cpuExtra) < rows.ToList().IndexOf(mbExtra));
    }
}
