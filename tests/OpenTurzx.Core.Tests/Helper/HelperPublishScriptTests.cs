// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP11 and HLP13 HLP-I5 (test HLP-T15, A21): static text parse of tools\publish.ps1.
// No publish run, no dotnet, no process launch. Headless.
public sealed class HelperPublishScriptTests
{
    private const string PublishScriptRel = "tools/publish.ps1";
    private const string HelperPathPattern = @"src[\\/]+OpenTurzx\.Helper";

    [Fact]
    public void HLP_I5_PublishScript_ReferencesHelperProjectPath()
    {
        var code = CodeLines(LoadPublishScript());

        Assert.True(code.Any(l => Regex.IsMatch(l, HelperPathPattern, RegexOptions.IgnoreCase)),
            "tools\\publish.ps1 has no non-comment line referencing src\\OpenTurzx.Helper (HLP11, HLP-I5). Expected RED until HLP-I5 GREEN.");
    }

    [Fact]
    public void HLP_I5_PublishScript_PublishesHelperProject()
    {
        var code = CodeLines(LoadPublishScript());

        // The app is published by one 'publish' invocation; the helper needs its own.
        var publishCalls = code.Count(l => Regex.IsMatch(l, @"'publish'|\bpublish\b", RegexOptions.IgnoreCase));
        Assert.True(publishCalls >= 2,
            $"tools\\publish.ps1 has {publishCalls} publish invocation(s); expected >= 2 (app + OpenTurzx.Helper, HLP11). Expected RED until HLP-I5 GREEN.");
        Assert.True(code.Any(l => Regex.IsMatch(l, HelperPathPattern, RegexOptions.IgnoreCase)
                                  && Regex.IsMatch(l, @"publish|Invoke-Publish", RegexOptions.IgnoreCase)),
            "tools\\publish.ps1 never passes src\\OpenTurzx.Helper to a publish call on the same line (HLP-I5). Expected RED until HLP-I5 GREEN.");
    }

    [Fact]
    public void HLP_I5_PublishScript_FailsWhenHelperExeMissing()
    {
        var code = CodeLines(LoadPublishScript());

        // A presence check on OpenTURZX.Helper.exe must call Fail (exit 2) within the same few lines.
        var checkIdx = Enumerable.Range(0, code.Count)
            .Where(i => Regex.IsMatch(code[i], @"helper", RegexOptions.IgnoreCase)
                        && Regex.IsMatch(code[i], @"Test-Path|Exists|-not|-eq\s+\$null", RegexOptions.IgnoreCase))
            .ToList();
        Assert.NotEmpty(checkIdx);

        var guarded = checkIdx.Any(i => code.Skip(i).Take(3).Any(l => Regex.IsMatch(l, @"\bFail\b")));
        Assert.True(guarded,
            "tools\\publish.ps1 has no helper-presence check that calls Fail (HLP11: publish fails when the helper is missing). Expected RED until HLP-I5 GREEN.");
    }

    private static string LoadPublishScript()
    {
        var path = Path.Combine(RepoRoot(), PublishScriptRel);
        Assert.True(File.Exists(path), $"Required file missing: {path}");
        return File.ReadAllText(path);
    }

    private static System.Collections.Generic.List<string> CodeLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
