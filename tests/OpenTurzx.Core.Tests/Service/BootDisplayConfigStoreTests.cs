// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Text;
using OpenTurzx.Core.Service;
using Xunit;

namespace OpenTurzx.Core.Tests.Service;

public sealed class BootDisplayConfigStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-bootcfg-" + Guid.NewGuid().ToString("N"));

    private string Path_ => Path.Combine(_dir, "boot-display.json");

    public BootDisplayConfigStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    // Broken JSON: the old bytes are kept in <name>.bad, the service continues with defaults.
    [Fact]
    public void Load_BrokenJson_CopiesToBadAndKeepsDefaults()
    {
        var broken = "{ \"rotationDegrees\": 90, ";
        File.WriteAllText(Path_, broken, Encoding.UTF8);

        var cfg = new BootDisplayConfigStore(Path_).Load();

        Assert.Equal(0, cfg.RotationDegrees);
        Assert.Equal(100, cfg.Brightness);
        Assert.Equal("en", cfg.Language);
        Assert.NotNull(cfg.RegisteredApps);
        Assert.Empty(cfg.RegisteredApps!);
        Assert.Equal(broken, File.ReadAllText(Path_ + ".bad"));
    }

    // A second broken load replaces the older .bad with the newer bytes.
    [Fact]
    public void Load_BrokenJson_ReplacesOlderBad()
    {
        File.WriteAllText(Path_ + ".bad", "older");
        File.WriteAllText(Path_, "{ nope", Encoding.UTF8);

        new BootDisplayConfigStore(Path_).Load();

        Assert.Equal("{ nope", File.ReadAllText(Path_ + ".bad"));
    }

    // A file that only cannot be read now (locked) is not overwritten by a save.
    [Fact]
    public void Save_UnreadableFile_DoesNotOverwrite()
    {
        var store = new BootDisplayConfigStore(Path_);
        File.WriteAllBytes(Path_, new byte[] { 1 });

        using (new FileStream(Path_, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Load();
            store.Save(new BootDisplayConfig(RotationDegrees: 90, Brightness: 50));
        }

        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(Path_));
        Assert.False(File.Exists(Path_ + ".bad"));
    }

    // A good file keeps working as before.
    [Fact]
    public void Save_GoodFile_RoundTrips()
    {
        var store = new BootDisplayConfigStore(Path_);
        store.Save(new BootDisplayConfig(RotationDegrees: 270, Brightness: 40, Language: "cs", Use12Hour: true));

        var cfg = store.Load();

        Assert.Equal(270, cfg.RotationDegrees);
        Assert.Equal(40, cfg.Brightness);
        Assert.Equal("cs", cfg.Language);
        Assert.True(cfg.Use12Hour);
        Assert.False(File.Exists(Path_ + ".bad"));
    }
}
