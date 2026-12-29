// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using Xunit;

namespace OpenTurzx.App.Tests;

// T233: ElevatedHelperLauncher expects OpenTURZX.Helper.exe next to OpenTURZX.exe, so the App build output must contain it.
// The test bin only receives the App assembly itself, so the App OutDir is derived from the test bin layout:
// <repo>/tests/OpenTurzx.App.Tests/bin/<config>/<tfm>/ -> <repo>/src/OpenTurzx.App/bin/<config>/<tfm>/.
public class HelperDeploymentTests
{
    private static string AppOutDir()
    {
        var tfmDir = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        var configDir = tfmDir.Parent!;
        var repoRoot = configDir.Parent!.Parent!.Parent!.Parent!;
        return Path.Combine(repoRoot.FullName, "src", "OpenTurzx.App", "bin", configDir.Name, tfmDir.Name);
    }

    [Theory]
    [InlineData("OpenTURZX.exe")]
    [InlineData("OpenTURZX.Helper.exe")]
    [InlineData("OpenTURZX.Helper.dll")]
    [InlineData("OpenTURZX.Helper.deps.json")]
    [InlineData("OpenTURZX.Helper.runtimeconfig.json")]
    [InlineData("runtimes/win-x64/lib/net10.0/LibreHardwareMonitorLib.dll")]
    public void AppOutputContainsHelperFile(string name)
    {
        var path = Path.Combine(AppOutDir(), name);
        Assert.True(File.Exists(path), "missing in App output: " + path);
    }
}
