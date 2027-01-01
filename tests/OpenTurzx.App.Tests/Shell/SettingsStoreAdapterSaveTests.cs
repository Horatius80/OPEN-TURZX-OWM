// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// The adapter passes the store's save result on. Temp dir only.
public sealed class SettingsStoreAdapterSaveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-settings-adapter-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SaveIfPending_ReportsStoreResult()
    {
        var adapter = new SettingsStoreAdapter(new SettingsStore(_dir));
        adapter.Write("language", "en");
        Assert.True(adapter.SaveIfPending());

        using (new FileStream(Path.Combine(_dir, "settings.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            adapter.Write("language", "cs");
            Assert.False(adapter.SaveIfPending());
        }

        Assert.True(adapter.SaveIfPending());
        Assert.Contains("\"cs\"", File.ReadAllText(Path.Combine(_dir, "settings.json")));
    }
}
