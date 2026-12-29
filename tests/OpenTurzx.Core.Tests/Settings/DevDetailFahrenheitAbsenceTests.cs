// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// S08 SCOPE11 / S09 SC2-SC3: the Device page (DevDetail) has no per-device unit control; the global Set.Display.Units
// (display.units metric|imperial) replaces Set.Display.Fahrenheit. Static checks on the shipped id list and language
// packs. Read-only, no UI.

using System;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

public sealed class DevDetailFahrenheitAbsenceTests
{
    private static string RepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "OpenTurzx.sln")))
        {
            dir = Path.GetDirectoryName(dir);
        }
        Assert.NotNull(dir);
        return dir!;
    }

    [Fact]
    public void SCOPE11_UiIds_HaveSetDisplayUnits_AndNoSetDisplayFahrenheit()
    {
        string ids = File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenTurzx.App.ViewModels", "ui-ids.json"));
        // Sanity: the file is the real id list, so the absence checks below are not vacuous.
        Assert.Contains("\"DevDetail.Name\"", ids, StringComparison.Ordinal);
        Assert.Contains("\"Set.Display.Units\"", ids, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Set.Display.Fahrenheit\"", ids, StringComparison.Ordinal);
        Assert.DoesNotContain("DevDetail.Display.Fahrenheit", ids, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SCOPE11_EnLang_HasSetDisplayUnitsLabelMetricImperial()
    {
        string en = File.ReadAllText(Path.Combine(RepoRoot(), "lang", "en.json"));
        Assert.Contains("\"set.display.units.label\"", en, StringComparison.Ordinal);
        Assert.Contains("\"set.display.units.metric\"", en, StringComparison.Ordinal);
        Assert.Contains("\"set.display.units.imperial\"", en, StringComparison.Ordinal);
    }

    [Fact]
    public void SCOPE11_LangPacks_HaveNoDevDetailDisplayFahrenheitKeys()
    {
        string langDir = Path.Combine(RepoRoot(), "lang");
        string[] files = Directory.GetFiles(langDir, "*.json");
        Assert.NotEmpty(files);
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            // Sanity: each pack carries a DevDetail label, so the absence check is meaningful.
            Assert.Contains("\"dev.detail.name.label\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("dev.detail.display.fahrenheit", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
