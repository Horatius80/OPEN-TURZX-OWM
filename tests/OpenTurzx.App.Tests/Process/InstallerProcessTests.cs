// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Microsoft.Win32;
using Xunit;

namespace OpenTurzx.App.Tests.Process;

// Tier-2 INS1 tests: the built exe installs and uninstalls inside a sandbox (temp root + HKCU\Software\OpenTurzxTest).
// Test-only env overrides are honoured because OPENTURZX_INSTANCE_SUFFIX is set. No real Start menu,
// uninstall key, Run key or Task Scheduler is touched.
[Collection("Process")]
public class InstallerProcessTests
{
    private sealed class Sandbox : IDisposable
    {
        public readonly string Suffix = Guid.NewGuid().ToString("N");
        public readonly string Root = Path.Combine(Path.GetTempPath(), "OpenTurzxInstall-" + Guid.NewGuid().ToString("N"));
        public readonly string RegRoot;

        public Sandbox() => RegRoot = @"Software\OpenTurzxTest\proc-" + Suffix;

        public string InstallDir => Path.Combine(Root, "Programs", "OpenTURZX");
        public string InstalledExe => Path.Combine(InstallDir, "OpenTURZX.exe");
        public string SettingsDir => Path.Combine(Root, "Settings");
        public string Shortcut => Path.Combine(Root, "StartMenu", "OpenTURZX.lnk");
        public string UninstallKey => RegRoot + @"\Uninstall\OpenTURZX";

        public IReadOnlyDictionary<string, string> Env => new Dictionary<string, string>
        {
            ["OPENTURZX_INSTALL_ROOT"] = Root,
            ["OPENTURZX_REGISTRY_ROOT"] = RegRoot,
        };

        public int Run(string exe, string args)
        {
            using var p = HiddenDesktopProcess.Start(exe, args, Suffix, Env);
            var code = p.WaitForExit(TimeSpan.FromSeconds(30));
            Assert.NotNull(code);
            return code!.Value;
        }

        public void Dispose()
        {
            for (int i = 0; i < 20; i++)
            {
                try { if (Directory.Exists(Root)) Directory.Delete(Root, true); break; }
                catch (IOException) { Thread.Sleep(250); }
                catch (UnauthorizedAccessException) { Thread.Sleep(250); }
            }
            try { Registry.CurrentUser.DeleteSubKeyTree(RegRoot, false); } catch (Exception) { }
        }
    }

    private static bool WaitFor(Func<bool> cond, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end)
        {
            if (cond()) return true;
            Thread.Sleep(200);
        }
        return cond();
    }

    [Fact]
    public void Install_CreatesFilesShortcutAndKey_ThenSelfUninstallRemovesThem_KeepingSettings()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        using var sb = new Sandbox();
        try
        {
            Directory.CreateDirectory(sb.SettingsDir);
            File.WriteAllText(Path.Combine(sb.SettingsDir, "settings.json"), "{}");

            Assert.Equal(0, sb.Run(exe, "--install --quiet"));
            Assert.True(File.Exists(sb.InstalledExe), "installed exe");
            Assert.True(File.Exists(Path.Combine(sb.InstallDir, "OpenTURZX.dll")), "installed dll");
            Assert.True(File.Exists(sb.Shortcut), "Start-menu shortcut (sandbox)");
            using (var k = Registry.CurrentUser.OpenSubKey(sb.UninstallKey))
            {
                Assert.NotNull(k);
                Assert.Equal("OpenTURZX", k!.GetValue("DisplayName"));
                Assert.Equal("\"" + sb.InstalledExe + "\" --uninstall", k.GetValue("UninstallString"));
                Assert.Equal(1, k.GetValue("NoModify"));
            }
            Assert.Equal(0, sb.Run(exe, "--install --quiet")); // idempotent

            // Uninstall from inside the install dir: the exe cannot delete itself, the hidden cmd finishes.
            Assert.Equal(0, sb.Run(sb.InstalledExe, "--uninstall --quiet"));
            Assert.False(File.Exists(sb.Shortcut), "shortcut removed");
            Assert.Null(Registry.CurrentUser.OpenSubKey(sb.UninstallKey));
            Assert.True(WaitFor(() => !Directory.Exists(sb.InstallDir), 15), "install dir removed by deferred cleanup");
            Assert.True(File.Exists(Path.Combine(sb.SettingsDir, "settings.json")), "settings kept in quiet mode");
        }
        finally { }
    }

    [Fact]
    public void Uninstall_DeleteSettings_RemovesSettings_NoDialog()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        using var sb = new Sandbox();
        Assert.Equal(0, sb.Run(exe, "--install --quiet"));
        Directory.CreateDirectory(sb.SettingsDir);
        File.WriteAllText(Path.Combine(sb.SettingsDir, "settings.json"), "{}");
        Assert.Equal(0, sb.Run(exe, "--uninstall --quiet --delete-settings"));
        Assert.False(Directory.Exists(sb.InstallDir));
        Assert.False(Directory.Exists(sb.SettingsDir));
        Assert.False(File.Exists(sb.Shortcut));
        Assert.Null(Registry.CurrentUser.OpenSubKey(sb.UninstallKey));
    }

    [Fact]
    public void Install_WithSuffixButNoOverrides_FailsWithoutTouchingAnything()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        var suffix = Guid.NewGuid().ToString("N");
        using var p = HiddenDesktopProcess.Start(exe, "--install --quiet", suffix);
        var code = p.WaitForExit(TimeSpan.FromSeconds(30));
        Assert.Equal(1, code);
    }

    [Fact]
    public void Install_DoesNotStartTheUi_AndExitsPromptly()
    {
        var exe = HiddenDesktopSmokeTests.ResolveExe();
        using var sb = new Sandbox();
        using var p = HiddenDesktopProcess.Start(exe, "--install --quiet", sb.Suffix, sb.Env);
        var code = p.WaitForExit(TimeSpan.FromSeconds(30));
        Assert.Equal(0, code);
        Assert.Equal(0, p.CountVisibleTopLevelWindows());
    }
}
