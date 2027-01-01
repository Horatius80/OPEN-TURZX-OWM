// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.Core.Tests.Helper;

// S08 sec 2.2.1 HLP13 HLP-I3 and acceptance A21 (sec 9): static manifest and reference checks.
// Static XML/text only: no build of the helper, no process launch, no elevation. Headless.
public sealed class HelperManifestTests
{
    private const string HelperCsprojRel = "src/OpenTurzx.Helper/OpenTurzx.Helper.csproj";
    private const string HelperManifestRel = "src/OpenTurzx.Helper/app.manifest";
    private const string HelperAssemblyName = "OpenTURZX.Helper";
    private const string MainManifestRel = "src/OpenTurzx.App/app.manifest";

    [Fact]
    public void A21_MainAppManifest_RequiresAdministrator_NoUiAccess()
    {
        var doc = LoadXml(Path.Combine(RepoRoot(), MainManifestRel));
        var levels = RequestedExecutionLevels(doc);

        Assert.Single(levels);
        Assert.Equal("requireAdministrator", levels[0].Attribute("level")?.Value);
        Assert.Equal("false", levels[0].Attribute("uiAccess")?.Value);
    }

    // The helper project must embed the manifest that sits beside it, so the administrator level reaches the exe.
    [Fact]
    public void A21_HelperProject_EmbedsTheManifestBesideIt()
    {
        var manifests = LoadXml(Path.Combine(RepoRoot(), HelperCsprojRel)).Descendants()
            .Where(e => e.Name.LocalName == "ApplicationManifest")
            .Select(e => e.Value.Trim())
            .ToList();

        Assert.Single(manifests);
        Assert.Equal("app.manifest", manifests[0]);
        Assert.Equal(Path.GetDirectoryName(HelperCsprojRel), Path.GetDirectoryName(HelperManifestRel));
    }

    [Fact]
    public void A21_HelperProject_ExistsAtSpecPath()
    {
        var csproj = Path.Combine(RepoRoot(), HelperCsprojRel);

        Assert.True(File.Exists(csproj),
            $"HLP-I3 helper project missing: {HelperCsprojRel} (HLP11/HLP13). Expected to fail until HLP-I3 GREEN.");
    }

    [Fact]
    public void A21_HelperProject_AssemblyName_IsOpenTURZXHelper()
    {
        var csproj = Path.Combine(RepoRoot(), HelperCsprojRel);
        Assert.True(File.Exists(csproj),
            $"HLP-I3 helper project missing: {HelperCsprojRel} (HLP8/HLP11). Expected to fail until HLP-I3 GREEN.");

        var assemblyName = LoadXml(csproj).Descendants()
            .Where(e => e.Name.LocalName == "AssemblyName")
            .Select(e => e.Value.Trim())
            .ToList();

        Assert.Single(assemblyName);
        Assert.Equal(HelperAssemblyName, assemblyName[0]);
    }

    [Fact]
    public void A21_HelperManifest_RequireAdministrator_UiAccessFalse()
    {
        var manifest = Path.Combine(RepoRoot(), HelperManifestRel);
        Assert.True(File.Exists(manifest),
            $"HLP-I3 helper manifest missing: {HelperManifestRel} (A21). Expected to fail until HLP-I3 GREEN.");

        var levels = RequestedExecutionLevels(LoadXml(manifest));

        Assert.Single(levels);
        Assert.Equal("requireAdministrator", levels[0].Attribute("level")?.Value);
        Assert.Equal("false", levels[0].Attribute("uiAccess")?.Value);
    }

    [Fact]
    public void A21_HelperProject_ReferencesOnlyCore()
    {
        var csproj = Path.Combine(RepoRoot(), HelperCsprojRel);
        Assert.True(File.Exists(csproj),
            $"HLP-I3 helper project missing: {HelperCsprojRel}. Expected to fail until HLP-I3 GREEN.");

        var refs = LoadXml(csproj).Descendants()
            .Where(e => e.Name.LocalName == "ProjectReference")
            .Select(e => (e.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/'))
            .ToList();

        Assert.Single(refs);
        Assert.EndsWith("src/OpenTurzx.Core/OpenTurzx.Core.csproj", refs[0], StringComparison.Ordinal);
        Assert.DoesNotContain(refs, r => r.Contains("OpenTurzx.App", StringComparison.Ordinal));
        Assert.DoesNotContain(refs, r => r.Contains("Wpf", StringComparison.OrdinalIgnoreCase));
    }

    private static List<XElement> RequestedExecutionLevels(XDocument doc) =>
        doc.Descendants().Where(e => e.Name.LocalName == "requestedExecutionLevel").ToList();

    private static XDocument LoadXml(string path)
    {
        Assert.True(File.Exists(path), $"Required file missing: {path}");
        return XDocument.Load(path);
    }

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
