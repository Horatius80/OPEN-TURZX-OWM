// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// T047: static wiring checks on tools/test.ps1 and tools/test-baseline.txt.
// T815: hang dump options and dump pruning (the behaviour test runs only the Remove-OldDumps function).
public sealed class TestScriptReleaseWiringTests
{
    [Fact]
    public void DefaultRun_IncludesReleaseCategory_AndSetsReleaseDir()
    {
        var root = RepoRoot();
        var scriptPath = Path.Combine(root, "tools", "test.ps1");
        var baselinePath = Path.Combine(root, "tools", "test-baseline.txt");
        Assert.True(File.Exists(scriptPath), "missing " + scriptPath);
        Assert.True(File.Exists(baselinePath), "missing " + baselinePath);

        var lines = File.ReadAllLines(scriptPath);
        var failures = new List<string>();

        // (1) default (non-Screenshots) filter: Release allowed, Screenshots/Perf/Activation still excluded.
        var filterLine = lines.FirstOrDefault(l => l.Contains("Category!=Screenshots"));
        if (filterLine == null)
        {
            failures.Add("(1) tools/test.ps1 has no default filter line containing Category!=Screenshots");
        }
        else
        {
            if (filterLine.Contains("Category!=Release"))
            {
                failures.Add("(1) default filter still excludes Category=Release: " + filterLine.Trim());
            }

            foreach (var excluded in new[] { "Category!=Perf", "Category!=Activation" })
            {
                if (!filterLine.Contains(excluded))
                {
                    failures.Add("(1) default filter lost exclusion " + excluded);
                }
            }
        }

        // (2) OPENTURZX_RELEASE_DIR is cleared first, then set to builds\release\OpenTURZX-<version>-win-x64.
        int clearIdx = FindIndex(lines, l => l.Contains("SetEnvironmentVariable") && l.Contains("OPENTURZX_RELEASE_DIR"));
        int setIdx = FindIndex(lines, l => l.Contains("$env:OPENTURZX_RELEASE_DIR") && l.Contains("="));
        if (clearIdx < 0)
        {
            failures.Add("(2) tools/test.ps1 does not clear OPENTURZX_RELEASE_DIR");
        }

        if (setIdx < 0)
        {
            failures.Add("(2) tools/test.ps1 never assigns $env:OPENTURZX_RELEASE_DIR");
        }
        else
        {
            var setLine = lines[setIdx];
            if (!setLine.Contains("builds\\release\\OpenTURZX-") || !setLine.Contains("-win-x64"))
            {
                failures.Add("(2) OPENTURZX_RELEASE_DIR not set to builds\\release\\OpenTURZX-<version>-win-x64: " + setLine.Trim());
            }

            if (clearIdx >= 0 && clearIdx > setIdx)
            {
                failures.Add("(2) OPENTURZX_RELEASE_DIR assigned before it is cleared");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void BothDotnetTestCommands_WriteMiniHangDumps()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "tools", "test.ps1"));
        var commands = lines.Where(l => l.Contains("\"dotnet test ")).ToList();

        Assert.Equal(2, commands.Count);
        Assert.All(commands, c => Assert.Contains("--blame-hang-dump-type mini", c));
    }

    [Fact]
    public void RemoveOldDumps_IsCalledBeforeTheRunAndAfterPass2()
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "tools", "test.ps1"));
        var calls = Enumerable.Range(0, lines.Length).Where(i => lines[i].TrimStart().StartsWith("Remove-OldDumps ", StringComparison.Ordinal)).ToList();

        Assert.Equal(2, calls.Count);
        Assert.True(calls[0] < FindIndex(lines, l => l.StartsWith("$runCmd =", StringComparison.Ordinal)), "first call must precede the test run");
        Assert.True(calls[1] > FindIndex(lines, l => l.StartsWith("$code2 =", StringComparison.Ordinal)), "second call must follow pass 2");
    }

    [Fact]
    public void RemoveOldDumps_DeletesOnlyInCopiesAndDumpsOfOlderRuns()
    {
        var temp = Path.Combine(Path.GetTempPath(), "owm-t815-" + Guid.NewGuid().ToString("N"));
        var blame = Path.Combine(temp, "work", "blame");
        string Make(params string[] parts)
        {
            var path = Path.Combine(parts);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
            return path;
        }

        try
        {
            var deleted = new[]
            {
                Make(blame, "run-20260101-000001", "g", "old.dmp"),
                Make(blame, "run-20260101-000001", "g", "In", "pc", "old.dmp"),
                Make(blame, "run-20260102-000000", "g", "In", "pc", "mid.dmp"),
                Make(blame, "run-20260103-000000", "g", "In", "pc", "new.dmp"),
            };
            var kept = new[]
            {
                Make(blame, "run-20260101-000001", "r.trx"),
                Make(blame, "run-20260101-000001", "g", "Sequence_1.xml"),
                Make(blame, "run-20260101-000001", "g", "In", "pc", "host.log"),
                Make(blame, "run-20260102-000000", "g", "mid.dmp"),
                Make(blame, "run-20260103-000000", "g", "new.dmp"),
                Make(temp, "work", "outside.dmp"),
                Make(temp, "work", "blame-other", "In", "outside.dmp"),
            };
            var locked = Make(blame, "run-20260101-000001", "g", "locked.dmp");

            string output;
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                output = RunRemoveOldDumps(blame);
            }

            Assert.All(deleted, f => Assert.False(File.Exists(f), "not deleted: " + f + Environment.NewLine + output));
            Assert.All(kept, f => Assert.True(File.Exists(f), "deleted: " + f + Environment.NewLine + output));
            Assert.True(File.Exists(locked));
            var warning = Assert.Single(output.Split('\n', StringSplitOptions.RemoveEmptyEntries), l => l.Contains("WARNING"));
            Assert.Contains(locked, warning);
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, recursive: true);
            }
        }
    }

    // Loads only the Remove-OldDumps function from test.ps1 (PowerShell AST) and runs it on blameDir.
    private static string RunRemoveOldDumps(string blameDir)
    {
        const string command =
            "$ErrorActionPreference = 'Stop'; " +
            "$ast = [System.Management.Automation.Language.Parser]::ParseFile($env:T815_SCRIPT, [ref]$null, [ref]$null); " +
            "$fn = $ast.Find({ param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq 'Remove-OldDumps' }, $true); " +
            "if (-not $fn) { throw 'Remove-OldDumps not found' }; " +
            ". ([scriptblock]::Create($fn.Extent.Text)); " +
            "Remove-OldDumps -BlameDir $env:T815_BLAME";
        var info = new ProcessStartInfo("pwsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-Command", command })
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["T815_SCRIPT"] = Path.Combine(RepoRoot(), "tools", "test.ps1");
        info.Environment["T815_BLAME"] = blameDir;

        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        Assert.True(process.WaitForExit(60_000), "pwsh timed out");
        Assert.True(process.ExitCode == 0, "pwsh exit " + process.ExitCode + ": " + stderr.Result);
        return stdout;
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
