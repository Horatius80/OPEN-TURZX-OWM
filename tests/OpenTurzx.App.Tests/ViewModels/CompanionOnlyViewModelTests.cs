// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S01 A7 companion-only UI state (CEO decision 2026-11-14): after 60 s of companion-only presence the
// device list shows "panel not responding - unplug and replug the panel" via lang key dev.state.companionOnly.
public class CompanionOnlyViewModelTests
{
    private const string Key = "dev.state.companionOnly";

    [Fact]
    public void A7_CompanionOnly_ShowsRow_WithCompanionOnlyStateKey_AndNoControls()
    {
        var source = new CompanionSource { CompanionOnly = true };
        var list = new DeviceListViewModel(source, new FakeDialogService());

        Assert.Single(list.Rows);
        Assert.Equal(Key, list.Rows[0].StateKey);
        Assert.False(list.Rows[0].ControlsEnabled);
    }

    [Fact]
    public void A7_CompanionOnly_RowClears_WhenDisplayAppears()
    {
        var source = new CompanionSource { CompanionOnly = true };
        var list = new DeviceListViewModel(source, new FakeDialogService());
        Assert.Contains(list.Rows, r => r.StateKey == Key);

        source.CompanionOnly = false;
        source.Raise();

        Assert.DoesNotContain(list.Rows, r => r.StateKey == Key);
        Assert.True(list.EmptyVisible);
    }

    [Fact]
    public void A7_NoCompanion_NoCompanionOnlyRow()
    {
        var list = new DeviceListViewModel(new CompanionSource { CompanionOnly = false }, new FakeDialogService());

        Assert.Empty(list.Rows);
        Assert.True(list.EmptyVisible);
    }

    [Fact]
    public void A7_CompanionOnlyStateKey_ExistsInEveryLangPack()
    {
        string dir = FindLangDir();
        var packs = Directory.GetFiles(dir, "*.json").OrderBy(p => p, StringComparer.Ordinal).ToList();

        Assert.Equal(13, packs.Count);
        foreach (string pack in packs)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pack));
            Assert.True(doc.RootElement.TryGetProperty(Key, out JsonElement value), $"{Path.GetFileName(pack)} lacks {Key}");
            Assert.Equal(JsonValueKind.String, value.ValueKind);
            Assert.False(string.IsNullOrWhiteSpace(value.GetString()), $"{Path.GetFileName(pack)} has empty {Key}");
        }
    }

    private static string FindLangDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string lang = Path.Combine(dir!.FullName, "lang");
        Assert.True(Directory.Exists(lang), $"lang folder missing at {lang}");
        return lang;
    }

    private sealed class CompanionSource : IDeviceSource
    {
        public bool CompanionOnly { get; set; }
        public IReadOnlyList<DeviceInfo> Devices => Array.Empty<DeviceInfo>();
        public event EventHandler? Changed;
        public bool Forget(string id) => false;
        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
