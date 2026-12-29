// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.Release.Tests;

/// <summary>
/// FPS helper release checks (S08 sec 2.2.1 HLP11, HLP13 HLP-I5 / HLP-T15, A21; S12 REL1).
/// Run only by tools\publish.ps1 via OPENTURZX_RELEASE_DIR; also run by tools\test.ps1 (Category=Release).
/// </summary>
[Trait("Category", "Release")]
public sealed class HelperReleaseChecks
{
    private const string MainExe = "OpenTURZX.exe";
    private const string HelperExe = "OpenTURZX.Helper.exe";
    // S34: single-file helper has no deps.json on disk; packages come from the helper project lock file.
    private const string HelperLockFile = "packages.lock.json";
    private const string Notices = "THIRD-PARTY-NOTICES.md";
    private const string Readme = "README.txt";

    // T233 guard: the App ProjectReference to Helper (ReferenceOutputAssembly=false) + DeployHelper
    // target must not leak helper build outputs into the publish dir. Only the single-file exe ships.
    private static readonly string[] ForbiddenLooseHelperArtifacts =
    {
        "OpenTURZX.Helper.dll",
        "OpenTURZX.Helper.pdb",
        "OpenTURZX.Helper.runtimeconfig.json",
        "OpenTURZX.Helper.deps.json",
        "LibreHardwareMonitorLib.dll",
        "HidSharp.dll",
        "runtimes"
    };

    // HLP11: the helper ships in the same folder (and zip) next to the main exe.
    [Fact]
    public void HLP11_HelperExe_IsPresentNextToMainExe()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var missing = new[] { MainExe, HelperExe }
            .Where(f => !File.Exists(Path.Combine(root, f)))
            .ToList();
        Assert.Empty(missing);
    }

    // A21 / HLP11: helper is requireAdministrator, uiAccess=false.
    [Fact]
    public void A21_HelperManifest_RequiresAdministrator()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var path = Path.Combine(root, HelperExe);
        Assert.True(File.Exists(path), $"{HelperExe} is missing from the release folder (HLP11).");

        var level = RequestedExecutionLevel(path, out var uiAccess);

        Assert.Equal("requireAdministrator", level);
        Assert.Equal("false", uiAccess);
    }

    // A21 / HLP11: main exe is requireAdministrator (T673), uiAccess=false.
    [Fact]
    public void A21_MainExeManifest_RequiresAdministrator()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var path = Path.Combine(root, MainExe);
        Assert.True(File.Exists(path), $"{MainExe} is missing from the release folder.");

        var level = RequestedExecutionLevel(path, out var uiAccess);

        Assert.Equal("requireAdministrator", level);
        Assert.Equal("false", uiAccess);
    }

    // A4 extension: every package the helper deploys is named in THIRD-PARTY-NOTICES.md.
    [Fact]
    public void HLP11_ThirdPartyNotices_CoverHelperPackageDependencies()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var depsPath = HelperLockPath();
        Assert.True(File.Exists(depsPath), "helper packages.lock.json not found (HLP11).");
        var noticesPath = Path.Combine(root, Notices);
        Assert.True(File.Exists(noticesPath), $"{Notices} is missing from the release root.");

        var packageIds = HelperPackageIds(depsPath);
        Assert.NotEmpty(packageIds);

        var notices = File.ReadAllText(noticesPath);
        var uncovered = packageIds
            .Where(id => !id.StartsWith("runtime.", StringComparison.OrdinalIgnoreCase)) // native packs for other OSes, nothing shipped
            .Where(id => !notices.Contains(id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(uncovered);
    }

    // HLP11 / S08 2.3 docs: the zip README tells users about the FPS helper.
    [Fact]
    public void HLP11_ReadmeMentionsFpsHelper()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var path = Path.Combine(root, Readme);
        Assert.True(File.Exists(path), $"{Readme} is missing from the release folder.");

        Assert.Contains("FPS helper", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
    }

    // T233: publish dir must contain only the single-file OpenTURZX.Helper.exe.
    // A stray OpenTURZX.Helper.dll, LibreHardwareMonitorLib.dll or runtimes/ means the App
    // ProjectReference/DeployHelper target leaked helper build output into the publish folder.
    [Fact]
    public void T233_PublishDir_HasNoLooseHelperArtifacts()
    {
        var root = ReleaseFixture.ReleaseRoot();

        var found = ForbiddenLooseHelperArtifacts
            .Where(name => Directory.Exists(Path.Combine(root, name)) || File.Exists(Path.Combine(root, name)))
            .ToList();

        Assert.Empty(found);
    }

    private static string HelperLockPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OpenTurzx.sln")))
            dir = dir.Parent;
        return dir == null ? "" : Path.Combine(dir.FullName, "src", "OpenTurzx.Helper", HelperLockFile);
    }

    private static List<string> HelperPackageIds(string lockPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(lockPath));
        var ids = new List<string>();
        foreach (var fw in doc.RootElement.GetProperty("dependencies").EnumerateObject())
            foreach (var dep in fw.Value.EnumerateObject())
                if (dep.Value.TryGetProperty("type", out var ty) && ty.GetString() != "Project")
                    ids.Add(dep.Name);
        return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Embedded manifest reader (RT_MANIFEST id 1), read-only, no code execution ----

    private const uint LoadLibraryAsDataFile = 0x00000002;
    private const int RtManifest = 24;
    private const int CreateProcessManifestResourceId = 1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr hModule);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr FindResource(IntPtr hModule, IntPtr lpName, IntPtr lpType);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SizeofResource(IntPtr hModule, IntPtr hResInfo);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LoadResource(IntPtr hModule, IntPtr hResInfo);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LockResource(IntPtr hResData);

    private static string RequestedExecutionLevel(string exePath, out string uiAccess)
    {
        var manifest = ReadEmbeddedManifest(exePath);
        var doc = XDocument.Parse(manifest);
        var nodes = doc.Descendants().Where(e => e.Name.LocalName == "requestedExecutionLevel").ToList();
        Assert.Single(nodes);
        uiAccess = nodes[0].Attribute("uiAccess")?.Value ?? string.Empty;
        return nodes[0].Attribute("level")?.Value ?? string.Empty;
    }

    private static string ReadEmbeddedManifest(string exePath)
    {
        var module = LoadLibraryEx(exePath, IntPtr.Zero, LoadLibraryAsDataFile);
        Assert.False(module == IntPtr.Zero,
            $"LoadLibraryEx failed for {exePath} (Win32 error {Marshal.GetLastWin32Error()}).");
        try
        {
            var info = FindResource(module, (IntPtr)CreateProcessManifestResourceId, (IntPtr)RtManifest);
            Assert.False(info == IntPtr.Zero, $"No RT_MANIFEST resource in {Path.GetFileName(exePath)}.");
            var size = SizeofResource(module, info);
            var data = LoadResource(module, info);
            var ptr = LockResource(data);
            Assert.False(ptr == IntPtr.Zero, $"LockResource failed for {Path.GetFileName(exePath)}.");
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, (int)size);
            return Encoding.UTF8.GetString(bytes).TrimStart('﻿');
        }
        finally
        {
            FreeLibrary(module);
        }
    }
}
