// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// Aliases needed by the linked NrbfWriter.cs (Core compiles it with implicit usings; a blanket System.IO using clashes with WPF Path).
global using BinaryWriter = System.IO.BinaryWriter;
global using Stream = System.IO.Stream;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using OpenTurzx.App;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Settings;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.App.Tests;

// T021: LegacyImportSource passes the known device ids to LegacyImport and omits device rows when there are none.
public sealed class LegacyImportSourceTests : IDisposable
{
    private static readonly string[] DeviceFields =
        { "brightness", "hideData", "burnPrevent", "offlineClock", "sleepDelayMin", "rotation", "flip", "startMode", "offlineMode" };

    private readonly string _dir;

    public LegacyImportSourceTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ot-legacy-src-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private string SettingsDir => Path.Combine(_dir, "app");
    private string DevicesPath => Path.Combine(SettingsDir, "devices.json");

    private SettingsStore NewStore()
    {
        var store = new SettingsStore(SettingsDir);
        store.Load();
        store.Save();
        return store;
    }

    private string WriteLegacyFile()
    {
        using var ms = new MemoryStream();
        var c = new NrbfWriter(ms);
        c.Header();
        c.Library(2, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        c.Class("UsbMonitorL.AppConfig", 2, false, 1,
            NrbfWriter.I32("<LangCode>k__BackingField", 3),
            NrbfWriter.Bo("<Fahrenheit>k__BackingField", true),
            NrbfWriter.Bo("<HideData>k__BackingField", true),
            NrbfWriter.Bo("<SleepMode>k__BackingField", true),
            NrbfWriter.U8("<Brightness>k__BackingField", 60),
            NrbfWriter.I32("<rotateLcd>k__BackingField", 1));
        c.Finish();
        string path = Path.Combine(_dir, "AppConfig.data");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    private static IReadOnlyList<SettingsImportRow> AllRows(SettingsImportPreview p) => p.Rows;

    [Fact]
    public void Preview_WithKnownIds_OffersDeviceRows_AndApplyWritesEveryId()
    {
        SettingsStore store = NewStore();
        var source = new LegacyImportSource(store, () => new[] { "Serial:AAA111", "Serial:BBB222" });

        SettingsImportPreview preview = source.Preview(WriteLegacyFile());
        Assert.True(preview.Readable);
        Assert.Contains(preview.Rows, r => r.Field == "brightness" && r.New == "24");
        Assert.Contains(preview.Rows, r => r.Field == "hideData" && r.New == "true");
        Assert.Contains(preview.Rows, r => r.Field == "display.units" && r.New == "imperial");

        source.Apply(AllRows(preview));

        Assert.True(File.Exists(DevicesPath), "devices.json expected");
        JsonNode devices = JsonNode.Parse(File.ReadAllText(DevicesPath))!["devices"]!;
        foreach (string id in new[] { "Serial:AAA111", "Serial:BBB222" })
        {
            Assert.Equal(24, devices[id]!["brightness"]!.GetValue<int>());
            Assert.True(devices[id]!["hideData"]!.GetValue<bool>());
            Assert.Equal(90, devices[id]!["rotation"]!.GetValue<int>());
        }
        JsonNode saved = JsonNode.Parse(File.ReadAllText(Path.Combine(SettingsDir, "settings.json")))!;
        Assert.Equal("imperial", saved["display"]?["units"]?.GetValue<string>());
        Assert.True(saved["shell"]?["compatStart"]?.GetValue<bool>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preview_WithoutKnownIds_OmitsDeviceRows_AndWritesNoDevicesJson(bool emptyFunc)
    {
        SettingsStore store = NewStore();
        var source = emptyFunc
            ? new LegacyImportSource(store, () => Array.Empty<string>())
            : new LegacyImportSource(store);

        SettingsImportPreview preview = source.Preview(WriteLegacyFile());
        Assert.True(preview.Readable);
        Assert.Contains(preview.Rows, r => r.Field == "language");
        foreach (string f in DeviceFields)
            Assert.DoesNotContain(preview.Rows, r => r.Field == f);

        source.Apply(AllRows(preview));

        Assert.False(File.Exists(DevicesPath), "no devices.json without known ids");
        JsonNode saved = JsonNode.Parse(File.ReadAllText(Path.Combine(SettingsDir, "settings.json")))!;
        Assert.Equal("fr", saved["language"]?.GetValue<string>());
    }

    [Fact]
    public void Apply_KeptSubset_UntickedDeviceRowNotWritten()
    {
        SettingsStore store = NewStore();
        var source = new LegacyImportSource(store, () => new[] { "Serial:AAA111" });
        SettingsImportPreview preview = source.Preview(WriteLegacyFile());
        Assert.Contains(preview.Rows, r => r.Field == "brightness");

        source.Apply(preview.Rows.Where(r => r.Field != "brightness").ToList());

        Assert.True(File.Exists(DevicesPath), "devices.json expected");
        JsonNode devices = JsonNode.Parse(File.ReadAllText(DevicesPath))!["devices"]!;
        Assert.Null(devices["Serial:AAA111"]!["brightness"]);
        Assert.Equal(90, devices["Serial:AAA111"]!["rotation"]!.GetValue<int>());
    }
}
