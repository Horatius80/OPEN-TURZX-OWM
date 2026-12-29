// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace OpenTurzx.Core.Tests.Localization;

// T402: the 3 Save-check message keys (T242 slice 1) must exist non-empty in ALL 10 shipped packs.
// Headless: reads repo-root lang/*.json only, no UI, no input.
public sealed class T402SaveKeyTests
{
    private static readonly string[] Packs =
        { "cs", "de", "en", "fr", "hu", "ja", "ko", "sk", "zh-Hans", "zh-Hant" };
    private static readonly string[] Keys =
        { "edt.msg.save.badname", "edt.msg.save.empty", "edt.msg.save.firstitem" };

    [Fact]
    public void AllTenPacks_ContainTheThreeSaveKeysNonEmpty()
    {
        var langDir = Path.Combine(RepoRoot(), "lang");
        var report = new StringBuilder();
        foreach (var tag in Packs)
        {
            var path = Path.Combine(langDir, tag + ".json");
            if (!File.Exists(path))
            {
                report.AppendLine($"[{tag}] pack file missing: {path}");
                continue;
            }

            var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))?.AsObject()
                ?? throw new InvalidDataException($"Not a JSON object: {path}");
            foreach (var key in Keys)
            {
                if (!root.TryGetPropertyValue(key, out var node) || node is null)
                {
                    report.AppendLine($"[{tag}] missing key: {key}");
                    continue;
                }

                var value = node.GetValue<string>();
                if (string.IsNullOrWhiteSpace(value))
                    report.AppendLine($"[{tag}] empty value: {key}");
            }
        }

        Assert.True(report.Length == 0,
            "T402 save-check keys missing in lang packs:\n" + report);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
