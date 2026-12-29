// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Reflection;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

// T035 RED (option A): SettingsStore.FirstRun public flag. Reflection keeps the project compiling until the seam exists.
public sealed class SettingsImportFirstRunTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-sif-tests", Guid.NewGuid().ToString("N"));

    public SettingsImportFirstRunTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { /* temp cleanup */ }
    }

    private static bool FirstRun(SettingsStore s)
    {
        PropertyInfo? p = typeof(SettingsStore).GetProperty("FirstRun", BindingFlags.Instance | BindingFlags.Public);
        Assert.True(p is not null && p.PropertyType == typeof(bool),
            "missing seam: public bool SettingsStore.FirstRun (SettingsStore.cs, = !_settingsExisted after Load)");
        return (bool)p!.GetValue(s)!;
    }

    [Fact]
    public void SettingsImport_FirstRun_EmptyDir_IsTrue()
    {
        var s = new SettingsStore(_dir);
        s.Load();
        Assert.True(FirstRun(s));
    }

    [Fact]
    public void SettingsImport_FirstRun_FalseAfterSaveAndSecondStart()
    {
        var first = new SettingsStore(_dir);
        first.Load();
        first.Save();
        Assert.True(File.Exists(Path.Combine(_dir, "settings.json")), "first start must create settings.json");

        var second = new SettingsStore(_dir);
        second.Load();
        Assert.False(FirstRun(second));
    }

    [Fact]
    public void SettingsImport_FirstRun_ExistingSettingsJson_IsFalse()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), """{"schemaVersion":2}""");
        var s = new SettingsStore(_dir);
        s.Load();
        Assert.False(FirstRun(s));
    }

    [Fact]
    public void SettingsImport_FirstRun_CorruptSettingsJson_IsFalse()
    {
        File.WriteAllText(Path.Combine(_dir, "settings.json"), "{ not json");
        var s = new SettingsStore(_dir);
        s.Load();
        Assert.False(FirstRun(s));
    }
}
