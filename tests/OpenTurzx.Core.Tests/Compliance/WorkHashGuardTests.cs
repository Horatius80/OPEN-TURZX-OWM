// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// T014: no vendor asset (known SHA-256 or vendor theme name) may live anywhere in the repo tree.
public sealed class WorkHashGuardTests
{
    private const long MaxHashBytes = 32L * 1024 * 1024;
    private static readonly Regex VendorThemeName = new(@"^.+_ENGv\d+\.turtheme$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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

    private static IEnumerable<string> EnumerateFiles(string dir)
    {
        foreach (var file in Directory.EnumerateFiles(dir))
        {
            yield return file;
        }

        foreach (var sub in Directory.EnumerateDirectories(dir))
        {
            var name = Path.GetFileName(sub);
            if (name is ".git" or "bin" or "obj")
            {
                continue;
            }

            foreach (var f in EnumerateFiles(sub))
            {
                yield return f;
            }
        }
    }

    private static (List<string> Hits, int FileCount) Scan(string root, ISet<string> known, ISet<string> owner)
    {
        var files = EnumerateFiles(root).ToList();
        var hits = new ConcurrentBag<string>();
        Parallel.ForEach(files, path =>
        {
            var rel = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/');
            var nameHit = VendorThemeName.IsMatch(Path.GetFileName(path));
            long len;
            try
            {
                len = new FileInfo(path).Length;
            }
            catch (IOException)
            {
                return;
            }

            string? hex = null;
            if (len <= MaxHashBytes)
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                hex = System.Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
            }

            if (hex != null && owner.Contains(hex))
            {
                return;
            }

            if (nameHit)
            {
                hits.Add(rel + " (name rule)");
            }

            if (hex != null && known.Contains(hex))
            {
                hits.Add(rel + " (" + hex + ")");
            }
        });

        return (hits.OrderBy(h => h, StringComparer.Ordinal).ToList(), files.Count);
    }

    [Fact]
    public void RepoTree_ContainsNoVendorAssetHashOrThemeName()
    {
        var root = RepoRoot();
        var hashFile = Path.Combine(root, "tests", "OpenTurzx.Core.Tests", "Compliance", "Data", "mfr-asset-hashes.txt");
        Assert.True(File.Exists(hashFile), "mfr-asset-hashes.txt missing: " + hashFile);
        var known = File.ReadAllLines(hashFile)
            .Select(l => l.Trim().ToLowerInvariant())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(known.Count > 0, "no hashes loaded from " + hashFile);

        var ownerFile = Path.Combine(root, "tests", "OpenTurzx.Core.Tests", "Compliance", "Data", "owner-assets.txt");
        Assert.True(File.Exists(ownerFile), "owner-assets.txt missing: " + ownerFile);
        var owner = File.ReadAllLines(ownerFile)
            .Select(l => l.Trim().ToLowerInvariant())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToHashSet(StringComparer.Ordinal);

        var (sorted, fileCount) = Scan(root, known, owner);
        Assert.True(fileCount > 0, "scanned 0 files under " + root);
        Assert.True(sorted.Count == 0,
            "Vendor assets found in repo tree (" + sorted.Count + " of " + fileCount + " files scanned):\n" + string.Join("\n", sorted));
    }

    [Fact]
    public void Scan_ExemptsOwnerHashFromBothRules_ButNotOtherVendorThemes()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "whg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            File.WriteAllBytes(Path.Combine(tmp, "mine_ENGv309.turtheme"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tmp, "other_ENGv1.turtheme"), new byte[] { 4, 5, 6 });
            File.WriteAllBytes(Path.Combine(tmp, "mine.mp4"), new byte[] { 1, 2, 3 });
            File.WriteAllBytes(Path.Combine(tmp, "vendor.bin"), new byte[] { 7, 8, 9 });
            var mine = System.Convert.ToHexString(SHA256.HashData(new byte[] { 1, 2, 3 })).ToLowerInvariant();
            var vendor = System.Convert.ToHexString(SHA256.HashData(new byte[] { 7, 8, 9 })).ToLowerInvariant();
            var known = new HashSet<string>(StringComparer.Ordinal) { mine, vendor };
            var owner = new HashSet<string>(StringComparer.Ordinal) { mine };

            var (hits, count) = Scan(tmp, known, owner);

            Assert.Equal(4, count);
            Assert.Equal(new[] { "other_ENGv1.turtheme (name rule)", "vendor.bin (" + vendor + ")" }, hits);
        }
        finally
        {
            Directory.Delete(tmp, true);
        }
    }
}
