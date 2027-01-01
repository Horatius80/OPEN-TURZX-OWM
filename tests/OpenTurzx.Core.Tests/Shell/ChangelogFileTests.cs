// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using OpenTurzx.Core.Shell;
using Xunit;

namespace OpenTurzx.Core.Tests.Shell;

// Every changelog file of the repository must be complete, because the app shows it in the user's language.
public class ChangelogFileTests
{
    [Fact]
    public void EveryChangelogFileHasAllLanguagesWithTheSameBullets()
    {
        string folder = Path.Combine(RepoRoot(), "docs", "changelog");
        string[] files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.md") : Array.Empty<string>();
        Assert.True(files.Length > 0, "No changelog file in " + folder);

        foreach (string file in files)
        {
            string name = Path.GetFileName(file);
            Assert.True(new FileInfo(file).Length < UpdateChangelog.MaxBytes, name + " is too large");
            string text = File.ReadAllText(file);

            var codes = Regex.Matches(text, @"^<!-- lang:(\S+) -->\r?$", RegexOptions.Multiline)
                .Select(m => m.Groups[1].Value);
            Assert.Equal(UpdateChangelog.SectionOrder, codes);

            var bullets = new Dictionary<string, int>();
            foreach (string code in UpdateChangelog.SectionOrder)
            {
                string? section = UpdateChangelog.Select(text, code);
                Assert.True(section is not null, name + ": empty section " + code);
                string[] lines = section!.Split('\n');
                Assert.True(lines[0].StartsWith('#'), name + ": no heading in section " + code);
                bullets[code] = lines.Count(l => l.StartsWith("- ", StringComparison.Ordinal));
            }

            Assert.True(bullets["en"] > 0, name + ": no bullets");
            Assert.All(bullets, b => Assert.True(b.Value == bullets["en"], $"{name}: {b.Key} has {b.Value} bullets, en has {bullets["en"]}"));
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        Assert.True(dir != null, "OpenTurzx.sln not found walking up from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }
}
