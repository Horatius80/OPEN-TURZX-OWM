// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Release.Tests;

/// <summary>
/// Publish-time compliance checks on the release folder (S12 sec 6-7, REL1).
/// Run only by tools\publish.ps1 via OPENTURZX_RELEASE_DIR; also run by tools\test.ps1 (Category=Release).
/// </summary>
[Trait("Category", "Release")]
public sealed class ReleaseChecks
{
    [Fact]
    public void Guard_ReleaseDirEnvVarIsSet()
    {
        var value = Environment.GetEnvironmentVariable(ReleaseFixture.EnvVar);
        Assert.False(string.IsNullOrWhiteSpace(value),
            $"{ReleaseFixture.EnvVar} is not set. Release checks run only through tools\\publish.ps1.");
    }

    // A3: every shipped package (allowlist scope "shipped") has a non-empty licenses\<id>-<version>.txt.
    [Fact]
    public void A3_EveryShippedPackageHasNonEmptyLicenceFile()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var shipped = LoadShippedPackages(ReleaseFixture.RepoRoot());
        Assert.NotEmpty(shipped);
        var missing = shipped
            .Where(p => !IsNonEmptyFile(Path.Combine(root, "licenses", $"{p.Id}-{p.Version}.txt")))
            .Select(p => $"{p.Id}-{p.Version}.txt")
            .ToList();
        Assert.Empty(missing);
    }

    // A4: THIRD-PARTY-NOTICES.md names == shipped third-party DLLs, both directions.
    [Fact]
    public void A4_NoticesNamesMatchShippedThirdPartyDlls()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var noticesPath = Path.Combine(root, "THIRD-PARTY-NOTICES.md");
        Assert.True(File.Exists(noticesPath), "THIRD-PARTY-NOTICES.md is missing from the release root.");

        Assert.NotEmpty(ReleaseCheckLogic.ShippedThirdPartyDlls(root));
        var (missingFromNotices, extraInNotices) = ReleaseCheckLogic.NoticesMismatch(root, File.ReadAllText(noticesPath));
        Assert.Empty(missingFromNotices);
        Assert.Empty(extraInNotices);
    }

    // A6: banned DLL names absent (case-insensitive, version-gated where the spec requires it).
    [Fact]
    public void A6_BannedDllNamesAbsent()
    {
        var root = ReleaseFixture.ReleaseRoot();
        Assert.Empty(ReleaseCheckLogic.BannedDllViolations(root));
    }

    // T322: ffmpeg.exe + ffprobe.exe next to OpenTURZX.exe, GPLv3 text in licenses, notices mention FFmpeg.
    [Fact]
    public void T322_FfmpegPayloadShipped()
    {
        var root = ReleaseFixture.ReleaseRoot();
        Assert.Empty(ReleaseCheckLogic.FfmpegPayloadProblems(root));
    }

    private static bool IsApprovedBundledDriver(string relPath) =>
        relPath is "Driver\\TURZX_display_driver.inf" or "Driver\\TURZX_display_driver.cat" or "Driver\\TURZX_display_driver.dll";

    // A7: no unexpected driver files in the release (DM-01 bundles Driver\TURZX_display_driver.*).
    [Fact]
    public void A7_NoDriverFiles()
    {
        var root = ReleaseFixture.ReleaseRoot();
        Assert.All(ReleaseCheckLogic.DriverFiles(root), p => Assert.True(IsApprovedBundledDriver(p)));
    }

    // A8: manufacturer file-name denylist (excluding DM-01 bundled Driver\TURZX_display_driver.*).
    [Fact]
    public void A8_NoManufacturerFileNames()
    {
        var root = ReleaseFixture.ReleaseRoot();
        Assert.All(ReleaseCheckLogic.ManufacturerNames(root), p => Assert.True(IsApprovedBundledDriver(p)));
    }

    // A8: SHA256 denylist, applied when third-party\manufacturer-hashes.txt exists (checked against an empty set otherwise).
    [Fact]
    public void A8_NoManufacturerFileHashes()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var hashFile = Path.Combine(ReleaseFixture.RepoRoot(), "third-party", "manufacturer-hashes.txt");
        var denylist = LoadManufacturerHashes(hashFile);
        if (File.Exists(hashFile))
            Assert.NotEmpty(denylist);

        var hits = ReleaseFixture.AllFiles(root)
            .Where(f => denylist.Contains(Sha256(f)))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();
        Assert.Empty(hits);
    }

    // A11: every src csproj has a sibling packages.lock.json.
    [Fact]
    public void A11_EverySrcProjectHasPackagesLockJson()
    {
        _ = ReleaseFixture.ReleaseRoot();
        var repo = ReleaseFixture.RepoRoot();
        var csprojs = Directory.GetFiles(Path.Combine(repo, "src"), "*.csproj", SearchOption.AllDirectories);
        Assert.NotEmpty(csprojs);
        var missing = csprojs
            .Where(p => !File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "packages.lock.json")))
            .Select(p => Path.GetRelativePath(repo, p))
            .ToList();
        Assert.Empty(missing);
    }

    // A13: LICENSE, THIRD-PARTY-NOTICES.md and SOURCE-OFFER.md exist in the release root.
    [Fact]
    public void A13_LicenceNoticesAndSourceOfferExist()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var missing = new[] { "LICENSE", "THIRD-PARTY-NOTICES.md", "SOURCE-OFFER.md" }
            .Where(f => !File.Exists(Path.Combine(root, f)))
            .ToList();
        Assert.Empty(missing);
    }

    // A13: every release dir next to the release root (a sibling holding OpenTURZX.exe) ships all three files.
    [Fact]
    public void A13_EveryReleaseDirHasLicenceNoticesAndSourceOffer()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var parent = Directory.GetParent(root);
        Assert.NotNull(parent);
        var releaseDirs = parent!.GetDirectories()
            .Where(d => File.Exists(Path.Combine(d.FullName, "OpenTURZX.exe")))
            .ToList();
        Assert.True(releaseDirs.Count > 0,
            $"No release dir with OpenTURZX.exe found in {parent.FullName}. Publish first with tools\\publish.ps1.");
        var missing = releaseDirs
            .SelectMany(d => new[] { "LICENSE", "THIRD-PARTY-NOTICES.md", "SOURCE-OFFER.md" }
                .Where(f => !File.Exists(Path.Combine(d.FullName, f)))
                .Select(f => $"{d.Name}/{f}"))
            .ToList();
        Assert.True(missing.Count == 0,
            $"Release dirs missing required files: {string.Join(", ", missing)}. Rerun tools\\publish.ps1 or delete the stale dir.");
    }

    // A13: SOURCE-OFFER.md names the release tag v<version>.
    [Fact]
    public void A13_SourceOfferContainsVersionTag()
    {
        var root = ReleaseFixture.ReleaseRoot();
        var path = Path.Combine(root, "SOURCE-OFFER.md");
        Assert.True(File.Exists(path), "SOURCE-OFFER.md is missing from the release root.");
        var version = ReleaseFixture.ProductVersion();
        Assert.Matches("v" + Regex.Escape(version) + @"(?![\w.])", File.ReadAllText(path));
    }

    // A15: kernel-trace and DIA DLLs absent.
    [Fact]
    public void A15_NoKernelTraceOrDiaDlls()
    {
        var root = ReleaseFixture.ReleaseRoot();
        Assert.Empty(ReleaseCheckLogic.KernelTraceOrDiaDlls(root));
    }

    // A15: GPU vendor ADL/NVML DLLs absent.
    [Fact]
    public void A15_NoGpuVendorDlls()
    {
        var root = ReleaseFixture.ReleaseRoot();
        Assert.Empty(ReleaseCheckLogic.GpuVendorDlls(root));
    }

    // A15: no PDB symbol files (unless -WithSymbols, which publish.ps1 will gate separately).
    [Fact]
    public void A15_NoPdbFiles()
    {
        var root = ReleaseFixture.ReleaseRoot();
        if (Environment.GetEnvironmentVariable("OPENTURZX_WITH_SYMBOLS") == "1")
            return; // publish.ps1 -WithSymbols
        Assert.Empty(ReleaseCheckLogic.PdbFiles(root));
    }

    // The changelog and the checksum list are published beside the zip. The list names those two files only.
    [Fact]
    public void ChecksumListBesideTheZipMatchesZipAndChangelog()
    {
        var zip = ReleaseZip();
        var folder = Path.GetDirectoryName(zip)!;
        var changelog = Path.Combine(folder, "CHANGELOG.md");
        var sums = Path.Combine(folder, "SHA256SUMS.txt");
        Assert.True(File.Exists(changelog), $"CHANGELOG.md is missing beside the zip in {folder}.");
        Assert.True(File.Exists(sums), $"SHA256SUMS.txt is missing beside the zip in {folder}.");

        // Reading the bytes as ASCII keeps a byte order mark or a carriage return visible to the line pattern.
        var text = Encoding.ASCII.GetString(File.ReadAllBytes(sums));
        Assert.EndsWith("\n", text);
        var listed = text[..^1].Split('\n')
            .Select(line => Regex.Match(line, @"\A([0-9a-f]{64})  ([^\r\\/]+)\z"))
            .ToList();
        Assert.All(listed, m => Assert.True(m.Success, "SHA256SUMS.txt holds a line that is not '<hash>  <file name>'."));
        Assert.Equal(
            new[] { "CHANGELOG.md", Path.GetFileName(zip) },
            listed.Select(m => m.Groups[2].Value).Order(StringComparer.Ordinal));
        Assert.All(listed, m => Assert.Equal(Sha256(Path.Combine(folder, m.Groups[2].Value)), m.Groups[1].Value));
    }

    // The app downloads the changelog as its own file, so the package does not carry it.
    [Fact]
    public void ZipDoesNotContainTheChangelog()
    {
        using var archive = ZipFile.OpenRead(ReleaseZip());
        Assert.NotEmpty(archive.Entries);
        Assert.DoesNotContain(archive.Entries, e => string.Equals(e.Name, "CHANGELOG.md", StringComparison.OrdinalIgnoreCase));
    }

    // The zip lies next to the release folder and carries the folder name.
    private static string ReleaseZip()
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ReleaseFixture.ReleaseRoot()));
        var zip = root + ".zip";
        Assert.True(File.Exists(zip), $"Release zip is missing: {zip}. Publish first with tools\\publish.ps1.");
        return zip;
    }

    private static List<(string Id, string Version)> LoadShippedPackages(string repoRoot)
    {
        var path = Path.Combine(repoRoot, "third-party", "allowlist.json");
        Assert.True(File.Exists(path), $"Allowlist missing: {path}");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray()
            .Where(e => e.GetProperty("scope").GetString() == "shipped")
            .Select(e => (Id: e.GetProperty("id").GetString()!, Version: e.GetProperty("version").GetString()!))
            .ToList();
    }

    private static HashSet<string> LoadManufacturerHashes(string path)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return set;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            set.Add(line.Split(' ', '\t')[0].ToLowerInvariant());
        }
        return set;
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static bool IsNonEmptyFile(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;
}
