// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;

namespace OpenTurzx.Core.Shell;

// INS1 path/registry resolution. Test-only overrides are honoured only when the instance suffix is set;
// in that test mode both overrides are mandatory so a test can never fall back to the real user locations.
public sealed record InstallerEnvironment(InstallerPaths Paths, string RunKeyPath, bool TestMode);

public static class InstallerEnvironmentResolver
{
    public const string SuffixVar = "OPENTURZX_INSTANCE_SUFFIX";
    public const string InstallRootVar = "OPENTURZX_INSTALL_ROOT";
    public const string RegistryRootVar = "OPENTURZX_REGISTRY_ROOT";
    public const string TestRegistryPrefix = @"Software\OpenTurzxTest\";

    private const string ExeName = "OpenTURZX.exe";
    private const string ShortcutName = "OpenTURZX.lnk";
    private const string ValueName = "OpenTURZX";
    private const string RealUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenTURZX";
    private const string RealRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static InstallerEnvironment Resolve(Func<string, string?> env, string sourceDir,
        string localAppData, string appData, string programsDir)
    {
        var suffix = env(SuffixVar);
        if (string.IsNullOrEmpty(suffix))
        {
            return new InstallerEnvironment(new InstallerPaths(sourceDir,
                Path.Combine(localAppData, "Programs", "OpenTURZX"), Path.Combine(appData, "OpenTURZX"), programsDir,
                ExeName, ShortcutName, RealUninstallKey, ValueName), RealRunKey, false);
        }

        var root = env(InstallRootVar);
        var reg = env(RegistryRootVar);
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(reg))
            throw new InvalidOperationException("test mode requires " + InstallRootVar + " and " + RegistryRootVar);
        if (!Path.IsPathRooted(root) || root.Split('\\', '/').Contains(".."))
            throw new InvalidOperationException("unsafe " + InstallRootVar);
        var fullRoot = Path.GetFullPath(root).TrimEnd('\\', '/');
        var driveRoot = Path.GetPathRoot(Path.GetFullPath(root))!.TrimEnd('\\', '/');
        if (fullRoot.Length == 0 || string.Equals(fullRoot, driveRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("unsafe " + InstallRootVar);

        reg = reg.TrimEnd('\\');
        if (!reg.StartsWith(TestRegistryPrefix, StringComparison.OrdinalIgnoreCase)
            || reg.Length <= TestRegistryPrefix.Length || reg.Split('\\').Contains(".."))
            throw new InvalidOperationException("unsafe " + RegistryRootVar);

        return new InstallerEnvironment(new InstallerPaths(sourceDir,
            Path.Combine(fullRoot, "Programs", "OpenTURZX"), Path.Combine(fullRoot, "Settings"), Path.Combine(fullRoot, "StartMenu"),
            ExeName, ShortcutName, reg + @"\Uninstall\OpenTURZX", ValueName), reg + @"\Run", true);
    }
}

// Hidden `cmd` that removes a directory still locked by the exiting uninstaller process.
public static class DeferredDelete
{
    private const string Unsafe = "\"%^&|<>!\r\n";

    // Null when the directory is not a plain absolute non-root path or contains cmd metacharacters.
    public static string? BuildCmdArguments(string directory, int pings = 3)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory)) return null;
        if (directory.IndexOfAny(Unsafe.ToCharArray()) >= 0 || directory.Split('\\', '/').Contains("..")) return null;
        var full = Path.GetFullPath(directory).TrimEnd('\\', '/');
        var root = (Path.GetPathRoot(full) ?? string.Empty).TrimEnd('\\', '/');
        if (full.Length == 0 || string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return null;
        return "/d /s /c \"ping -n " + pings + " 127.0.0.1 >nul & rmdir /s /q \"" + full + "\"\"";
    }
}
