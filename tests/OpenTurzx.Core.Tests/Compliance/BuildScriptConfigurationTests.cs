// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// T613: tools/build.ps1 must honour a -Configuration parameter (Debug default, Release accepted,
// invalid rejected). Static wiring checks on the script text only, no process launch.
public sealed class BuildScriptConfigurationTests
{
    [Fact]
    public void BuildScript_DeclaresConfigurationParam_WithDebugDefault_AndValidatesSet()
    {
        var scriptPath = Path.Combine(RepoRoot(), "tools", "build.ps1");
        Assert.True(File.Exists(scriptPath), "missing " + scriptPath);

        var text = File.ReadAllText(scriptPath);
        var failures = new List<string>();

        // (1) A param block declaring $Configuration must exist before the first statement.
        int paramIdx = FindIndex(File.ReadAllLines(scriptPath), l => l.TrimStart().StartsWith("param(", StringComparison.Ordinal));
        if (paramIdx < 0)
        {
            failures.Add("(1) tools/build.ps1 has no param block");
        }
        else
        {
            var paramLine = File.ReadAllLines(scriptPath)[paramIdx];
            if (!paramLine.Contains("$Configuration"))
            {
                failures.Add("(1) param block does not declare $Configuration: " + paramLine.Trim());
            }

            if (!paramLine.Contains("\"Debug\"") || !paramLine.Contains("\"Release\""))
            {
                failures.Add("(1) param block does not restrict $Configuration to Debug/Release: " + paramLine.Trim());
            }

            if (!paramLine.Contains("ValidateSet"))
            {
                failures.Add("(1) param block has no ValidateSet: " + paramLine.Trim());
            }

            if (!paramLine.Contains("= \"Debug\""))
            {
                failures.Add("(1) param block does not default $Configuration to Debug: " + paramLine.Trim());
            }
        }

        // (2) The dotnet build call must pass -c $Configuration.
        var buildLine = File.ReadAllLines(scriptPath)
            .FirstOrDefault(l => l.Contains("dotnet build") && l.Contains("Join-Path $root 'OpenTurzx.sln'"));
        if (buildLine == null)
        {
            failures.Add("(2) no dotnet build line for OpenTurzx.sln found");
        }
        else if (!buildLine.Contains("-c $Configuration"))
        {
            failures.Add("(2) dotnet build call does not pass -c $Configuration: " + buildLine.Trim());
        }

        // (3) No statement may precede the param block except comment lines.
        var lines = File.ReadAllLines(scriptPath);
        for (int i = 0; i < Math.Max(paramIdx, 0); i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length > 0 && !trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                failures.Add("(3) non-comment statement precedes the param block at line " + (i + 1) + ": " + trimmed);
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static int FindIndex(IReadOnlyList<string> lines, Func<string, bool> predicate)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (predicate(lines[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
        {
            dir = dir.Parent;
        }

        Assert.True(dir != null, "OpenTurzx.sln not found walking up from " + AppContext.BaseDirectory);
        return dir!.FullName;
    }
}