// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// T345 (B-070/B-071): docs/THIRDPARTY.md documents the fonts and FFmpeg licences of the portable package.
// Static text parse only.
public sealed class PublishPackageTests
{
    private const string Heading = "## Portable package (B-070/B-071)";

    [Theory]
    [InlineData("Audiowide", "OFL-1.1", "Audiowide-OFL.txt")]
    [InlineData("Oxanium", "OFL-1.1", "Oxanium-OFL.txt")]
    [InlineData("Roboto Condensed", "OFL-1.1", "RobotoCondensed-OFL.txt")]
    [InlineData("Selawik", "OFL-1.1", "OFL-Selawik-1.1.txt")]
    [InlineData("Fluent System Icons", "MIT", "LICENSE-FluentSystemIcons-MIT.txt")]
    [InlineData("Noto Sans CJK", "OFL-1.1", "NotoSansCJK-OFL.txt")]
    public void Section_lists_font_family_with_licence_file(string family, string spdx, string licenceFile)
    {
        Assert.Contains("- " + family + ", " + spdx + ", `licenses/" + licenceFile + "`", Section());
    }

    [Theory]
    [InlineData("ffmpeg.exe, ffprobe.exe")]
    [InlineData("n7.1.3-22-g40b336e650")]
    [InlineData("GPL-3.0-or-later")]
    [InlineData("`licenses/COPYING.GPLv3`")]
    [InlineData("https://github.com/FFmpeg/FFmpeg/archive/40b336e65043cbde6136ed338a18e3941dd0e6da.tar.gz")]
    [InlineData("https://github.com/BtbN/FFmpeg-Builds/tree/autobuild-2025-12-31-14-28")]
    public void Section_documents_ffmpeg(string token)
    {
        Assert.Contains(token, Section());
    }

    private static string Section()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "THIRDPARTY.md"));
        var start = text.IndexOf(Heading, StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/THIRDPARTY.md has no section '" + Heading + "'");
        var end = text.IndexOf("\n## ", start + Heading.Length, StringComparison.Ordinal);
        return end < 0 ? text.Substring(start) : text.Substring(start, end - start);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "third-party", "allowlist.json")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("repo root not found from " + AppContext.BaseDirectory);
    }
}
