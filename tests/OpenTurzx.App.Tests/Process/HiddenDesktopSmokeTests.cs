// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using Xunit;

namespace OpenTurzx.App.Tests.Process;

[CollectionDefinition("Process", DisableParallelization = true)]
public sealed class ProcessCollection { }

[Collection("Process")]
public class HiddenDesktopSmokeTests
{
    internal static string ResolveExe()
    {
        var dir = Path.GetDirectoryName(typeof(OpenTurzx.App.MainWindow).Assembly.Location)!;
        var exe = Path.Combine(dir, "OpenTURZX.exe");
        if (File.Exists(exe)) return exe;
        // Fallback: App project bin with the same configuration/TFM as the test output.
        var tfm = new DirectoryInfo(dir);
        var cfg = tfm.Parent!;
        for (var d = tfm; d != null; d = d.Parent)
        {
            var cand = Path.Combine(d.FullName, "src", "OpenTurzx.App", "bin", cfg.Name, tfm.Name, "OpenTURZX.exe");
            if (File.Exists(cand)) return cand;
        }
        throw new FileNotFoundException("OpenTURZX.exe not found near " + dir);
    }

    [Fact]
    public void Version_OnHiddenDesktop_ExitsZeroAndPrintsAssemblyVersion()
    {
        var exe = ResolveExe();
        var version = typeof(OpenTurzx.App.MainWindow).Assembly.GetName().Version!.ToString();
        using var p = HiddenDesktopProcess.Start(exe, "--version --no-activate", Guid.NewGuid().ToString("N"));
        var code = p.WaitForExit(TimeSpan.FromSeconds(15));
        Assert.NotNull(code);
        Assert.Equal(0, code);
        Assert.Contains(version, p.StandardOutput);
    }
}
