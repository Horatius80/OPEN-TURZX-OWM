// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace OpenTurzx.App.Tests.Views;

public class T067dEditorShortcutKeysTests
{
    private static readonly string[] Keys = { "set.editorshortcut.label", "set.editorshortcut.done", "set.editorshortcut.error" };

    private static string RepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "OpenTurzx.sln"))) d = d.Parent;
        return d!.FullName;
    }

    [Fact]
    public void EditorShortcut_Keys_InAllLangPacks_ErrorHasNamedPlaceholder()
    {
        var packs = Directory.GetFiles(Path.Combine(RepoRoot(), "lang"), "*.json");
        Assert.Equal(13, packs.Length);
        foreach (string pack in packs)
        {
            var obj = JsonDocument.Parse(File.ReadAllText(pack)).RootElement;
            foreach (string k in Keys)
                Assert.True(obj.TryGetProperty(k, out var v) && !string.IsNullOrWhiteSpace(v.GetString()), $"{Path.GetFileName(pack)} lacks '{k}'");
            Assert.Contains("{error}", obj.GetProperty("set.editorshortcut.error").GetString());
        }
    }

    [Fact]
    public void EditorShortcut_UiId_Registered()
    {
        var ids = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "src", "OpenTurzx.App.ViewModels", "ui-ids.json")))
            .RootElement.EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("Set.EditorShortcut", ids);
    }
}
