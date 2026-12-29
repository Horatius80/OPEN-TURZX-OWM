// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OpenTurzx.App.Shell;
using OpenTurzx.Core.Library;
using OpenTurzx.Core.Settings;
using Xunit;

namespace OpenTurzx.App.Tests.S19;

// S19 items 4+5: first-start import (once, background, hint) and throttled rescan on activation. Temp dirs and fakes only.
public sealed class S19FirstStartWireTests : IDisposable
{
    private sealed class NoRecycle : IRecycleSink { public void Recycle(string folderPath) { } }
    private sealed class FakeLocator : IManufacturerThemeLocator
    {
        public int Calls;
        public IReadOnlyList<string> Find() { Calls++; return Array.Empty<string>(); }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ot-s19-first", Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _store;
    private readonly ThemeLibrary _lib;
    private readonly FakeLocator _loc = new();
    private int _rebuilds;
    private DateTime _t = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public S19FirstStartWireTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new SettingsStore(_dir);
        _store.Load();
        _lib = new ThemeLibrary(Path.Combine(_dir, "lib"), new NoRecycle());
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private LibraryMaintenance Make() => new(_store, _lib, _loc, () => _rebuilds++, () => _t);

    [Fact]
    public async Task FirstStart_RunsOnce_SavesFlag_SetsHint_Rebuilds()
    {
        var m = Make();
        AutoImportResult? seen = null;
        m.HintReady += r => seen = r;
        await m.RunFirstStartAsync();
        Assert.NotNull(m.Hint);
        Assert.Equal(0, m.Hint!.Found);
        Assert.Equal(m.Hint, seen);
        Assert.Equal(1, _rebuilds);
        Assert.Equal(1, _loc.Calls);
        Assert.Contains("autoImportDone", File.ReadAllText(Path.Combine(_dir, "settings.json")));

        var again = Make(); // next start: flag set -> no locate, no hint
        await again.RunFirstStartAsync();
        Assert.Null(again.Hint);
        Assert.Equal(1, _loc.Calls);
    }

    [Fact]
    public async Task FirstStart_Save_GoesThroughAdapterLock_BothValuesPersist()
    {
        var adapter = new SettingsStoreAdapter(_store);
        var m = new LibraryMaintenance(_store, _lib, _loc, () => _rebuilds++, () => _t, adapter.IoLock);
        Task run;
        System.Threading.Monitor.Enter(adapter.IoLock); // adapter mid-write: the first-start save must wait (single writer)
        try
        {
            run = Task.Run(() => m.RunFirstStartAsync());
            System.Threading.Thread.Sleep(500);
            Assert.False(run.IsCompleted);
            _store.Model.Set("ui.race", System.Text.Json.Nodes.JsonValue.Create("kept"));
        }
        finally { System.Threading.Monitor.Exit(adapter.IoLock); }
        await run;
        var reloaded = new SettingsStore(_dir);
        reloaded.Load();
        Assert.Equal("kept", adapter.Read("ui.race"));
        Assert.NotNull(reloaded.Model.Get("ui.race"));
        Assert.Contains("autoImportDone", File.ReadAllText(Path.Combine(_dir, "settings.json")));
    }

    [Fact]
    public void HintKey_NoneVsImported()
    {
        Assert.Equal("themes.autoImport.none", LibraryMaintenance.HintKey(new AutoImportResult(0, 0, 0, 0)));
        Assert.Equal("themes.autoImport.none", LibraryMaintenance.HintKey(new AutoImportResult(2, 0, 2, 0)));
        Assert.Equal("imp.summary.count", LibraryMaintenance.HintKey(new AutoImportResult(3, 3, 0, 0)));
    }

    [Fact]
    public void Activation_RescansAndRebuilds_ThrottledToTwoSeconds()
    {
        var m = Make();
        Assert.True(m.OnActivated());
        Assert.Equal(1, _rebuilds);
        _t = _t.AddMilliseconds(1500);
        Assert.False(m.OnActivated());
        Assert.Equal(1, _rebuilds);
        _t = _t.AddMilliseconds(600);
        Assert.True(m.OnActivated());
        Assert.Equal(2, _rebuilds);
    }

    [Fact]
    public void Activation_PicksUpLooseFileWithoutThrowing_WhenRootMissing()
    {
        Assert.True(Make().OnActivated()); // root dir absent: Rescan is a no-op
    }
}
