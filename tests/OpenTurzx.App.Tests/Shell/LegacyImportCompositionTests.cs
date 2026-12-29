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

// T053 (RED): the import source composed by MainWindowHost.Create must hand the LIVE device ids to LegacyImportSource.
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

    private string WriteLegacyFile()
    {
        using var ms = new MemoryStream();
        var c = new NrbfWriter(ms);
        c.Header();
        c.Library(2, "UsbMonitorL, Version=4.1.1.2, Culture=neutral, PublicKeyToken=null");
        c.Class("UsbMonitorL.AppConfig", 2, false, 1,
            NrbfWriter.I32("<LangCode>k__BackingField", 3),
            NrbfWriter.Bo("<HideData>k__BackingField", true),
            NrbfWriter.U8("<Brightness>k__BackingField", 40),
            NrbfWriter.I32("<rotateLcd>k__BackingField", 1));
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
        using var ui = new UiSession();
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
        using var ui = new UiSession();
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

    // T053 doc guard: S08 4.4.2 maps SleepMode to shell.compatStart only, never to devices[].sleepMode.
    [Fact]
    public void S08Section442_DoesNotMapSleepModeToDeviceRow()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "docs", "specs", "S08-app-shell.md"))) root = Path.GetDirectoryName(root);
        Assert.NotNull(root);
        string doc = File.ReadAllText(Path.Combine(root!, "docs", "specs", "S08-app-shell.md"));
        int start = doc.IndexOf("#### 4.4.2", StringComparison.Ordinal);
        Assert.True(start >= 0, "section 4.4.2 missing");
        int end = doc.IndexOf("\n#### ", start + 5, StringComparison.Ordinal);
        string section = doc.Substring(start, (end < 0 ? doc.Length : end) - start);
        Assert.DoesNotContain("devices[].sleepMode", section);
        Assert.Contains("compatStart", section);

        // T053 iter2: 4.4.4 preview keys must match 4.4.2 and the code (sleepMode is no device preview key; shell.compatStart is a global one).
        int s444 = doc.IndexOf("#### 4.4.4", StringComparison.Ordinal);
        Assert.True(s444 >= 0, "section 4.4.4 missing");
        // section ends at the next heading of any level 2..4 (4.4.4 is followed by a ### heading, not ####)
        System.Text.RegularExpressions.Match next = System.Text.RegularExpressions.Regex.Match(doc.Substring(s444 + 5), "\n#{2,4} ");
        string preview = next.Success ? doc.Substring(s444, 5 + next.Index) : doc.Substring(s444);
        int perDevice = preview.IndexOf("per device", StringComparison.Ordinal);
        Assert.True(perDevice >= 0, "4.4.4 per-device key list missing");
        string deviceKeys = preview.Substring(perDevice);
        Assert.Contains("`burnPrevent`", deviceKeys); // guards against an empty or mis-sliced list
        Assert.DoesNotContain("`sleepMode`", deviceKeys);
        Assert.Contains("`shell.compatStart`", preview);
        Assert.DoesNotContain("4.5 Settings scope", preview); // slice must not run into the next section
    }
}
