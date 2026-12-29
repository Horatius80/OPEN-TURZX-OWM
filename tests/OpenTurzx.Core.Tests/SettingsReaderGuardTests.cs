// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Core.Tests;

// T4 RED (S35 traceability + user decisions 2026-11-20): every settings default key needs a real reader;
// dropped keys must leave the defaults; WIRE keys need a non-store reader. Static source scan, headless.
public sealed class SettingsReaderGuardTests
{
    // S35 DROP-KEY + Q1 (fps.*), Q3 (logging.level), Q4 (themes.likes), Q5 (telemetry.safeMode).
    private static readonly string[] DropKeys =
    {
        "shell.startMinimized", "shell.closeExits", "telemetry.sensor.caseFan", "weather.apiKey",
        "update.lastCheckUtc", "update.skipVersion", "editor.recoveryDir", "window.x", "window.y",
        "window.monitor", "ui.pseudoLocale", "display.customColors",
        "fps.pinExe", "fps.ignoreList", "fps.ignoreBrowsers", "logging.level", "themes.likes", "telemetry.safeMode", "shell.trayHintShown",
    };

    private static readonly string[] WireKeys =
    {
        // single source each, auto only (CEO 11-25, S35-wiring Q-A)
        "shell.msgOnBoot", "telemetry.netcard",
        "telemetry.hideDisks", "update.checkEnabled",
    };

    // telemetry.cpuTempSensor: read by CpuThermalFallbackProvider; telemetry.cpuUsageSource: read by CpuCoreProvider (T245), no longer deferred.
    // telemetry.sensor.cpuVolt: read by FanRoleProvider (T30b), so no longer deferred.
    private static readonly string[] DeferredKeys = System.Array.Empty<string>();

    // JSON-path readers (no key literal): a line is a reader only if it holds ALL path segments (e.g. ["update"]?["checkEnabled"], Adapters.cs).
    private static readonly Dictionary<string, string[]> JsonPathReaders = new()
    {
        ["update.checkEnabled"] = new[] { "[\"update\"]", "[\"checkEnabled\"]" },
    };

    // Dynamic-prefix keys: FanRoleProvider.cs reads _readSetting("telemetry.sensor." + role) for these roles (S35 verified).
    private static readonly string[] DynamicPrefixKeys =
    {
        "telemetry.sensor.cpuFan", "telemetry.sensor.pump", "telemetry.sensor.cpuOpt",
        "telemetry.sensor.caseFan1", "telemetry.sensor.caseFan2", "telemetry.sensor.cpuVolt",
    };

    private static string Root()
    {
        string? d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "OpenTurzx.sln"))) d = Path.GetDirectoryName(d);
        return d ?? throw new InvalidOperationException("repo root not found");
    }

    private static IEnumerable<string> SrcFiles() =>
        Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](obj|bin)[\\/]"));

    private static bool IsStoreFile(string f) =>
        Regex.IsMatch(f, @"(SettingsStore\.cs|LegacyImport\.cs|SettingsModel\.cs)$");

    private static HashSet<string> DefaultKeys()
    {
        string src = File.ReadAllText(Path.Combine(Root(), "src", "OpenTurzx.Core", "Settings", "SettingsStore.cs"));
        string blk = src.Split("\"\"\"")[1];
        blk = Regex.Replace(blk, "@[A-Z]+@", "null");
        var keys = new HashSet<string>();
        void Walk(JsonElement e, string p)
        {
            if (e.ValueKind == JsonValueKind.Object && e.EnumerateObject().Any())
                foreach (var kv in e.EnumerateObject()) Walk(kv.Value, p.Length == 0 ? kv.Name : p + "." + kv.Name);
            else keys.Add(p);
        }
        using var doc = JsonDocument.Parse(blk);
        Walk(doc.RootElement, "");
        keys.Remove("schemaVersion");
        return keys;
    }

    // A reader line mentions the key literal, is not a comment, and is not a UI map entry / write (Queue, Set, ["x"] = "key").
    private static List<string> Readers(string key, Func<string, bool>? fileFilter = null)
    {
        string lit = "\"" + key + "\"";
        var hits = new List<string>();
        foreach (string f in SrcFiles())
        {
            if (IsStoreFile(f) || (fileFilter != null && !fileFilter(f))) continue;
            string[] lines = File.ReadAllLines(f);
            for (int i = 0; i < lines.Length; i++)
            {
                string l = lines[i];
                bool byLiteral = l.Contains(lit, StringComparison.Ordinal);
                bool byPath = JsonPathReaders.TryGetValue(key, out var segs) && segs.All(sg => l.Contains(sg, StringComparison.Ordinal));
                if (!byLiteral && !byPath) continue;
                string t = l.TrimStart();
                if (t.StartsWith("//")) continue;
                if (Regex.IsMatch(l, @"\bQueue\(|\.Write\w*\(|\.Set\(|\]\s*=\s*""" + Regex.Escape(key))) continue;
                hits.Add(Path.GetFileName(f) + ":" + (i + 1));
            }
        }
        return hits;
    }

    [Fact]
    public void EveryDefaultKey_HasAtLeastOneReader()
    {
        var keys = DefaultKeys();
        Assert.NotEmpty(keys);
        var unread = keys.Where(k => !DynamicPrefixKeys.Contains(k) && !DeferredKeys.Contains(k) && Readers(k).Count == 0).OrderBy(k => k).ToList();
        Assert.True(unread.Count == 0, "default keys without a reader: " + string.Join(", ", unread));
    }

    [Fact]
    public void DroppedKeys_AreNotInDefaults()
    {
        var keys = DefaultKeys();
        var present = DropKeys.Where(keys.Contains).OrderBy(k => k).ToList();
        Assert.True(present.Count == 0, "drop keys still in defaults: " + string.Join(", ", present));
    }

    [Fact]
    public void WireKeys_HaveANonStoreReader()
    {
        var unread = WireKeys.Where(k => Readers(k).Count == 0).ToList();
        Assert.True(unread.Count == 0, "wire keys unread: " + string.Join(", ", unread));
    }

    [Fact]
    public void DeferredKeys_AreEmpty_AndCpuUsageSourceHasReader()
    {
        Assert.Empty(DeferredKeys);
        Assert.Contains("telemetry.cpuUsageSource", DefaultKeys());
        Assert.True(Readers("telemetry.cpuUsageSource").Count > 0, "cpuUsageSource has no reader");
    }

    // T30b: cpuVolt is served by FanRoleProvider via dynamic role lookup; the provider must declare the cpuVolt role.
    [Fact]
    public void CpuVoltSetting_IsDynamicPrefixReadByFanRoleProvider()
    {
        Assert.Contains("telemetry.sensor.cpuVolt", DynamicPrefixKeys);
        Assert.DoesNotContain("telemetry.sensor.cpuVolt", DeferredKeys);
        string src = File.ReadAllText(Path.Combine(Root(), "src", "OpenTurzx.Core", "Telemetry", "Providers", "FanRoleProvider.cs"));
        Assert.Contains("\"cpuVolt\"", src);
    }

    // T12c: the net.unitMode live-path guard is behavioural (App.Tests NetUnitLivePathValueTests.ComposedNetUnitSource_FollowsSettingsViewModel_BitsThenBytes);
    // a literal grep cannot see the VM-property wiring (Adapters.cs NetUnitSource = () => settingsVm.NetUnitMode).
}
