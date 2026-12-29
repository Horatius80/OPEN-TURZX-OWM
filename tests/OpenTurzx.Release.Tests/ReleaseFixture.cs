// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Release.Tests;

/// <summary>Locates the publish output and repository root for the REL1 release checks.</summary>
internal static class ReleaseFixture
{
    public const string EnvVar = "OPENTURZX_RELEASE_DIR";

    /// <summary>Returns the release folder. Fails (never skips) when the variable is unset, the folder is missing or it is empty.</summary>
    public static string ReleaseRoot()
    {
        var dir = Environment.GetEnvironmentVariable(EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(dir),
            $"{EnvVar} is not set. Release checks run only through tools\\publish.ps1 and are never skipped.");
        Assert.True(Directory.Exists(dir), $"{EnvVar} points to a missing folder: {dir}. Publish first with tools\\publish.ps1.");
        Assert.True(AllFiles(dir!).Length > 0, $"{EnvVar} folder is empty, nothing was published: {dir}");
        return dir!;
    }

    /// <summary>Walks up from the test binaries until OpenTurzx.sln is found.</summary>
    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        if (dir is null)
            throw new InvalidOperationException("OpenTurzx.sln not found above the test binaries.");
        return dir.FullName;
    }

    /// <summary>Release version from Directory.Build.props &lt;Version&gt;; default 0.1.0 (REL1).</summary>
    public static string ProductVersion()
    {
        var props = File.ReadAllText(Path.Combine(RepoRoot(), "Directory.Build.props"));
        var m = Regex.Match(props, @"<Version>\s*([^<\s]+)\s*</Version>");
        return m.Success ? m.Groups[1].Value : "0.1.0";
    }

    public static string[] AllFiles(string root) => ReleaseCheckLogic.AllFiles(root);
}
