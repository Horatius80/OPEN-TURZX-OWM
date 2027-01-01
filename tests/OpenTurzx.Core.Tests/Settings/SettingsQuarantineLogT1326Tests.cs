// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.Core.Tests.Settings;

public sealed class SettingsQuarantineLogT1326Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "t1326-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();

    public SettingsQuarantineLogT1326Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Theory]
    [InlineData("settings.json")]
    [InlineData("devices.json")]
    public void Save_InvalidFileOnDisk_IsMovedToBad_AndLoggedWithoutContent(string file)
    {
        var seed = new SettingsStore(_dir);
        seed.Load();
        seed.SetDeviceField("dev-x", "activeThemeId", JsonValue.Create("t1"));
        Assert.True(seed.Save());

        var store = new SettingsStore(_dir, new SettingsStoreOptions { Log = _log.Add });
        store.Load();
        string path = Path.Combine(_dir, file);
        const string corrupt = "{ \"secretvalue\": broken";
        File.WriteAllText(path, corrupt);
        store.Model.Set("language", JsonValue.Create("cs"));
        store.SetDeviceField("dev-x", "activeThemeId", JsonValue.Create("t2"));

        Assert.True(store.Save());

        Assert.Equal(corrupt, File.ReadAllText(path + ".bad"));
        string line = Assert.Single(_log);
        Assert.Contains(file + " is not valid JSON; moved to " + file + ".bad", line);
        Assert.DoesNotContain("secretvalue", line);
    }
}
