// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using OpenTurzx.App.ViewModels;
using OpenTurzx.Core.Turtheme;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// The import source composed by MainWindowHost.Create must hand the LIVE device ids to LegacyImportSource.
// Seam: public MainWindowHost ctor (fake IDeviceSource) -> Show() -> reflection MainWindowHost._settingsVm
// -> SettingsViewModel._shell (ShellActions) -> ShellActions._importSource. Adapters.cs:263 is not otherwise reachable.
[Collection("Views")]
public sealed class LegacyImportCompositionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-legacy-comp-tests", Guid.NewGuid().ToString("N"));

    public LegacyImportCompositionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch (IOException) { /* temp cleanup only */ }
    }

    private sealed class FakeDevices : IDeviceSource
    {
        public FakeDevices(params string[] ids)
        {
            var l = new List<DeviceInfo>();
            foreach (var id in ids) l.Add(new DeviceInfo(id, id, DeviceConnectionState.Connected, 0));
            Devices = l;
        }
        public IReadOnlyList<DeviceInfo> Devices { get; }
        public event EventHandler? Changed { add { } remove { } }
        public bool Forget(string id) => false;
    }

    private string WriteLegacyFile(params NrbfWriter.Mem[] extra)
    {
        using var ms = new MemoryStream();
        var c = new NrbfWriter(ms);
        c.Header();
        c.Library(2, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        var members = new List<NrbfWriter.Mem>
        {
            NrbfWriter.I32("<LangCode>k__BackingField", 3),
            NrbfWriter.Bo("<HideData>k__BackingField", true),
            NrbfWriter.U8("<Brightness>k__BackingField", 40),
            NrbfWriter.I32("<rotateLcd>k__BackingField", 1),
        };
        members.AddRange(extra);
        c.Class("UsbMonitorL.AppConfig", 2, false, 1, members.ToArray());
        c.Finish();
        string path = Path.Combine(_dir, "AppConfig.data");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    // Shows the production-composed window and returns the ISettingsImportSource it wired into ShellActions.
    private ISettingsImportSource ComposedImportSource(UiSession ui, params string[] liveIds)
    {
        string settings = Path.Combine(_dir, "settings");
        Directory.CreateDirectory(settings);
        File.WriteAllText(Path.Combine(settings, "settings.json"), """{"schemaVersion":1}""");
        var host = new MainWindowHost(settings, "en", noActivate: true, deviceSource: new FakeDevices(liveIds));
        return ui.Invoke(() =>
        {
            host.Show();
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic;
            object vm = typeof(MainWindowHost).GetField("_settingsVm", F)!.GetValue(host)!;
            object shell = typeof(SettingsViewModel).GetField("_shell", F)!.GetValue(vm)!;
            return (ISettingsImportSource)typeof(ShellActions).GetField("_importSource", F)!.GetValue(shell)!;
        });
    }

    [Fact]
    public void ComposedImportSource_WithTwoLiveDevices_WritesDeviceRowsForBoth()
    {
        string[] ids = { "Serial:AAA111", "Serial:BBB222" };
        using var ui = UiSession.OnApplicationThread(); // Show() posts when called from another thread
        ISettingsImportSource source = ComposedImportSource(ui, ids);

        SettingsImportPreview preview = source.Preview(WriteLegacyFile());
        Assert.True(preview.Readable);
        source.Apply(preview.Rows);

        string devicesPath = Path.Combine(_dir, "settings", "devices.json");
        Assert.True(File.Exists(devicesPath), "devices.json expected");
        JsonNode? devices = JsonNode.Parse(File.ReadAllText(devicesPath))?["devices"];
        foreach (string id in ids)
        {
            JsonNode? row = devices?[id];
            Assert.True(row is not null, $"no device row for live id {id}: composed import source got no live device ids (Adapters.cs:263); devices.json={File.ReadAllText(devicesPath)}");
            Assert.Equal(16, row!["brightness"]!.GetValue<int>());
            Assert.Equal(90, row["rotation"]!.GetValue<int>());
        }
    }

    [Fact]
    public void ComposedImportSource_WithNoLiveDevices_WritesNoDeviceRows()
    {
        using var ui = UiSession.OnApplicationThread();
        ISettingsImportSource source = ComposedImportSource(ui);

        SettingsImportPreview preview = source.Preview(WriteLegacyFile());
        Assert.True(preview.Readable);
        Assert.Contains(preview.Rows, r => r.Field == "language");
        Assert.DoesNotContain(preview.Rows, r => r.Field == "brightness");
        source.Apply(preview.Rows);

        string devicesPath = Path.Combine(_dir, "settings", "devices.json");
        JsonObject? rows = File.Exists(devicesPath) ? JsonNode.Parse(File.ReadAllText(devicesPath))?["devices"] as JsonObject : null;
        Assert.True(rows is null || rows.Count == 0, "no device rows without live devices, got: " + rows?.ToJsonString());
    }

    // The legacy sleep setting belongs to the global compatibility start switch and never to a display's own sleep mode.
    [Fact]
    public void ComposedImportSource_MapsLegacySleepModeToCompatStartOnly()
    {
        const string id = "Serial:AAA111";
        using var ui = UiSession.OnApplicationThread();
        ISettingsImportSource source = ComposedImportSource(ui, id);

        SettingsImportPreview preview = source.Preview(WriteLegacyFile(
            NrbfWriter.Bo("<SleepMode>k__BackingField", true),
            NrbfWriter.Bo("<BurnPrevent>k__BackingField", true)));
        Assert.True(preview.Readable);
        Assert.Single(preview.Rows, r => r.Field == "shell.compatStart");
        Assert.Contains(preview.Rows, r => r.Field.EndsWith("burnPrevent", StringComparison.Ordinal));
        Assert.DoesNotContain(preview.Rows, r => r.Field.Contains("sleepMode", StringComparison.OrdinalIgnoreCase));
        source.Apply(preview.Rows);

        JsonNode? settings = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "settings", "settings.json")));
        Assert.True(settings?["shell"]?["compatStart"]?.GetValue<bool>(), "shell.compatStart not written: " + settings?.ToJsonString());
        JsonNode? row = JsonNode.Parse(File.ReadAllText(Path.Combine(_dir, "settings", "devices.json")))?["devices"]?[id];
        Assert.NotNull(row);
        Assert.Equal(16, row!["brightness"]!.GetValue<int>());
        Assert.False(row["sleepMode"]?.GetValue<bool>() ?? false, "legacy SleepMode reached the device row: " + row.ToJsonString());
    }
}
