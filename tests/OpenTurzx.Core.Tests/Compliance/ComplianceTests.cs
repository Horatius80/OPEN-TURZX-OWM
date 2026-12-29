// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// S12 static compliance checks (A1, A2, A5, A12, R3). Run from the source tree.
public sealed class ComplianceTests
{
    private static readonly string[] AllowedSpdx =
    {
        "MIT", "Apache-2.0", "MPL-2.0", "LGPL-3.0-or-later", "LGPL-2.1-or-later",
        "BSD-2-Clause", "BSD-3-Clause", "ISC", "OFL-1.1",
    };

    private static readonly string[] BannedSpdxExact =
    {
        "LGPL-2.1-only", "GPL-2.0-only",
    };

    private static readonly string[] BannedSpdxPrefix =
    {
        "AGPL-", "LicenseRef-",
    };

    private const string SpdxHeader = "SPDX-License-Identifier: GPL-3.0-or-later";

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

    private static HashSet<string> PackageVersionIds(string root)
    {
        var propsPath = Path.Combine(root, "Directory.Packages.props");
        Assert.True(File.Exists(propsPath), "Directory.Packages.props missing: " + propsPath);
        var doc = XDocument.Load(propsPath);
        return doc.Descendants("PackageVersion")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static JsonElement LoadAllowlist(string root)
    {
        var path = Path.Combine(root, "third-party", "allowlist.json");
        Assert.True(File.Exists(path), "third-party/allowlist.json missing: " + path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        // Clone so the element outlives the JsonDocument.
        return doc.RootElement.Clone();
    }

    private static bool IsBannedSpdx(string spdx) =>
        BannedSpdxExact.Contains(spdx, StringComparer.Ordinal) ||
        BannedSpdxPrefix.Any(p => spdx.StartsWith(p, StringComparison.Ordinal));

    private static bool IsAllowedSpdx(string spdx) =>
        !IsBannedSpdx(spdx) && AllowedSpdx.Contains(spdx, StringComparer.Ordinal);

    private static bool IsGeneratedOrBuildOutput(string relativePath)
    {
        var segments = relativePath.Split('/', '\\');
        if (segments.Any(s => s.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                              s.Equals("bin", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var name = segments[^1];
        return name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumerateRel(string root, string subdir, string pattern)
    {
        var baseDir = Path.Combine(root, subdir);
        if (!Directory.Exists(baseDir))
        {
            yield break;
        }

        foreach (var full in Directory.EnumerateFiles(baseDir, pattern, SearchOption.AllDirectories))
        {
            yield return Path.GetRelativePath(root, full).Replace('\\', '/');
        }
    }

    // A1: PackageVersion ids in Directory.Packages.props == ids in third-party/allowlist.json (both ways).
    [Fact]
    public void A1_PackageVersion_ids_equal_allowlist_ids_both_ways()
    {
        var root = RepoRoot();
        var propsIds = PackageVersionIds(root);
        Assert.True(propsIds.Count > 0, "no PackageVersion items found in Directory.Packages.props");

        var allowlist = LoadAllowlist(root);
        var allowIds = allowlist.EnumerateArray()
            .Select(e => e.GetProperty("id").GetString() ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(allowIds.Count > 0, "allowlist.json has no entries");

        var notInAllowlist = propsIds.Where(id => !allowIds.Contains(id)).OrderBy(x => x).ToList();
        // Entries with an optional "via" field are transitives (no PackageVersion pin expected).
        var directIds = allowlist.EnumerateArray()
            .Where(e => !e.TryGetProperty("via", out _))
            .Select(e => e.GetProperty("id").GetString() ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var notInProps = directIds.Where(id => !propsIds.Contains(id)).OrderBy(x => x).ToList();

        Assert.True(notInAllowlist.Count == 0,
            "PackageVersion ids missing from allowlist: " + string.Join(", ", notInAllowlist));
        Assert.True(notInProps.Count == 0,
            "allowlist ids missing from Directory.Packages.props: " + string.Join(", ", notInProps));

        // "via" validation: parent must be an existing non-wildcard allowlist entry, and a "via" entry
        // must not be a Direct dependency in any lock file (it would then need a PackageVersion pin).
        var nonWildcardIds = allowlist.EnumerateArray()
            .Select(e => e.GetProperty("id").GetString() ?? string.Empty)
            .Where(id => !id.Contains('*'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var viaEntries = allowlist.EnumerateArray()
            .Where(e => e.TryGetProperty("via", out _))
            .Select(e => (
                Id: e.GetProperty("id").GetString() ?? string.Empty,
                Via: e.GetProperty("via").ValueKind == JsonValueKind.String ? e.GetProperty("via").GetString() ?? string.Empty : string.Empty))
            .ToList();
        Assert.True(viaEntries.Count > 0, "precondition failed: no allowlist entry has a via field");

        var badVia = viaEntries
            .Where(v => v.Via.Length == 0 || !nonWildcardIds.Contains(v.Via))
            .Select(v => v.Id + " via '" + v.Via + "'")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        Assert.True(badVia.Count == 0,
            "via values that are not a non-wildcard allowlist id: " + string.Join(", ", badVia));

        var directLocked = DirectLockIds(root);
        Assert.True(directLocked.Count > 0, "precondition failed: no Direct packages found in lock files");
        var viaButDirect = viaEntries
            .Where(v => directLocked.Any(d => WildcardMatch(v.Id, d)))
            .Select(v => v.Id)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        Assert.True(viaButDirect.Count == 0,
            "allowlist entries with via that are Direct in a lock file: " + string.Join(", ", viaButDirect));
    }

    private static bool WildcardMatch(string pattern, string id) =>
        Regex.IsMatch(id, "^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static HashSet<string> DirectLockIds(string root)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lockFiles = EnumerateRel(root, "src", "packages.lock.json")
            .Concat(EnumerateRel(root, "tests", "packages.lock.json"))
            .Where(f => !IsGeneratedOrBuildOutput(f));
        foreach (var rel in lockFiles)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, rel)));
            if (!doc.RootElement.TryGetProperty("dependencies", out var tfms))
            {
                continue;
            }

            foreach (var tfm in tfms.EnumerateObject())
            {
                foreach (var pkg in tfm.Value.EnumerateObject())
                {
                    if (pkg.Value.TryGetProperty("type", out var t) &&
                        string.Equals(t.GetString(), "Direct", StringComparison.OrdinalIgnoreCase))
                    {
                        ids.Add(pkg.Name);
                    }
                }
            }
        }

        return ids;
    }

    // L1: every package (id + resolved version) in every packages.lock.json has an allowlist entry
    // (id `*` wildcard supported), and every scope=shipped entry has third-party/licenses/<id>-<ver>.txt.
    [Fact]
    public void L1_every_lock_package_is_in_allowlist_and_shipped_has_licence_file()
    {
        var root = RepoRoot();
        var entries = LoadAllowlist(root).EnumerateArray()
            .Select(e => (
                Id: e.GetProperty("id").GetString() ?? string.Empty,
                Version: e.GetProperty("version").GetString() ?? string.Empty,
                Scope: e.GetProperty("scope").GetString() ?? string.Empty))
            .ToList();
        Assert.True(entries.Count > 0, "allowlist.json has no entries");

        var matchers = entries
            .Select(e => (
                Regex: new Regex("^" + Regex.Escape(e.Id).Replace(@"\*", ".*") + "$",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                e.Version))
            .ToList();

        var lockFiles = EnumerateRel(root, "src", "packages.lock.json")
            .Concat(EnumerateRel(root, "tests", "packages.lock.json"))
            .Where(f => !IsGeneratedOrBuildOutput(f))
            .ToList();
        Assert.True(lockFiles.Count >= 10, "expected >= 10 packages.lock.json files, found " + lockFiles.Count);

        var locked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rel in lockFiles)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, rel)));
            if (!doc.RootElement.TryGetProperty("dependencies", out var tfms))
            {
                continue;
            }

            foreach (var tfm in tfms.EnumerateObject())
            {
                foreach (var pkg in tfm.Value.EnumerateObject())
                {
                    var type = pkg.Value.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (string.Equals(type, "Project", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var version = pkg.Value.TryGetProperty("resolved", out var r) && r.ValueKind == JsonValueKind.String
                        ? r.GetString()
                        : pkg.Value.TryGetProperty("requested", out var q) ? q.GetString() : null;
                    locked.Add(pkg.Name + " " + (version ?? "?"));
                }
            }
        }

        Assert.True(locked.Count > 0, "no packages found in " + lockFiles.Count + " packages.lock.json files");

        var missing = locked
            .Where(k =>
            {
                var sp = k.LastIndexOf(' ');
                var id = k[..sp];
                var ver = k[(sp + 1)..];
                return !matchers.Any(m => m.Regex.IsMatch(id) && m.Version == ver);
            })
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var missingLicences = entries
            .Where(e => e.Scope == "shipped")
            .Select(e => "third-party/licenses/" + e.Id + "-" + e.Version + ".txt")
            .Where(rel => !File.Exists(Path.Combine(root, rel)))
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.True(missing.Count == 0,
            "lock packages without allowlist entry (" + missing.Count + "): " + string.Join(", ", missing));
        Assert.True(missingLicences.Count == 0,
            "shipped allowlist entries without licence file (" + missingLicences.Count + "): " + string.Join(", ", missingLicences));
    }

    // A2: each allowlist entry SPDX in allowed set; banned set rejected; scope in {shipped,test}; row ^D\d+$.
    [Fact]
    public void A2_every_allowlist_entry_has_allowed_spdx_scope_and_row()
    {
        var root = RepoRoot();
        var allowlist = LoadAllowlist(root);
        var entries = allowlist.EnumerateArray().ToList();
        Assert.True(entries.Count > 0, "allowlist.json has no entries");

        var rowRegex = new Regex(@"^D\d+$", RegexOptions.CultureInvariant);
        var problems = new List<string>();
        foreach (var e in entries)
        {
            var id = e.GetProperty("id").GetString() ?? "<null id>";
            var spdx = e.GetProperty("spdx").GetString() ?? string.Empty;
            var scope = e.GetProperty("scope").GetString() ?? string.Empty;
            var row = e.GetProperty("row").GetString() ?? string.Empty;

            if (!IsAllowedSpdx(spdx)) problems.Add($"{id}: spdx '{spdx}' not allowed");
            if (scope != "shipped" && scope != "test") problems.Add($"{id}: scope '{scope}' invalid");
            if (!rowRegex.IsMatch(row)) problems.Add($"{id}: row '{row}' not ^D\\d+$");
        }

        Assert.True(problems.Count == 0, "allowlist violations: " + string.Join("; ", problems));
    }

    // A2 (rule side): banned SPDX values are rejected by the classifier, and allowed ones accepted.
    [Theory]
    [InlineData("LGPL-2.1-only", false)]
    [InlineData("GPL-2.0-only", false)]
    [InlineData("AGPL-3.0-only", false)]
    [InlineData("AGPL-3.0-or-later", false)]
    [InlineData("LicenseRef-Unknown", false)]
    [InlineData("Unknown-Licence", false)]
    [InlineData("MIT", true)]
    [InlineData("LGPL-2.1-or-later", true)]
    [InlineData("OFL-1.1", true)]
    public void A2_licence_classifier_rejects_banned_and_accepts_allowed(string spdx, bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, IsAllowedSpdx(spdx));
    }

    // R3: ids in docs/THIRDPARTY.md table == allowlist ids.
    [Fact]
    public void R3_THIRDPARTY_md_table_ids_equal_allowlist_ids()
    {
        var root = RepoRoot();
        var mdPath = Path.Combine(root, "docs", "THIRDPARTY.md");
        Assert.True(File.Exists(mdPath), "docs/THIRDPARTY.md missing: " + mdPath);

        var mdIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in File.ReadLines(mdPath))
        {
            var line = raw.Trim();
            if (!line.StartsWith('|')) continue;
            var cells = line.Trim('|').Split('|');
            if (cells.Length == 0) continue;
            var first = cells[0].Trim().Trim('`').Trim();
            if (first.Length == 0 || first.StartsWith("---", StringComparison.Ordinal)) continue;
            if (first.Equals("id", StringComparison.OrdinalIgnoreCase) ||
                first.Equals("package", StringComparison.OrdinalIgnoreCase)) continue;
            mdIds.Add(first);
        }

        var allowlist = LoadAllowlist(root);
        var allowIds = allowlist.EnumerateArray()
            .Select(e => e.GetProperty("id").GetString() ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.True(allowIds.Count > 0, "allowlist.json has no entries");

        var onlyInMd = mdIds.Where(id => !allowIds.Contains(id)).OrderBy(x => x).ToList();
        var onlyInAllow = allowIds.Where(id => !mdIds.Contains(id)).OrderBy(x => x).ToList();
        Assert.True(onlyInMd.Count == 0, "THIRDPARTY.md ids not in allowlist: " + string.Join(", ", onlyInMd));
        Assert.True(onlyInAllow.Count == 0, "allowlist ids missing from THIRDPARTY.md: " + string.Join(", ", onlyInAllow));
    }

    // A5 (R5 scope): SPDX header in first 5 lines; checked-file count > 0.
    [Fact]
    public void A5_authored_sources_carry_SPDX_header_in_first_5_lines()
    {
        var root = RepoRoot();
        var files = new List<string>();
        files.AddRange(EnumerateRel(root, "src", "*.cs"));
        files.AddRange(EnumerateRel(root, "tests", "*.cs"));
        files.AddRange(EnumerateRel(root, "src", "*.xaml"));
        files.AddRange(EnumerateRel(root, "tests", "*.xaml"));
        files.AddRange(EnumerateRel(root, "tools", "*.ps1"));
        files.AddRange(EnumerateRel(root, "tools", "*.py"));
        var checkedFiles = files
            .Where(f => !IsGeneratedOrBuildOutput(f))
            .OrderBy(x => x).ToList();

        Assert.True(checkedFiles.Count > 0, "A5 checked-file count is 0 (scope wrong or tree missing)");
        Assert.True(checkedFiles.Any(f => f.EndsWith(".xaml", StringComparison.Ordinal)), "A5 scope has no .xaml file");
        Assert.True(checkedFiles.Any(f => f.EndsWith(".ps1", StringComparison.Ordinal)), "A5 scope has no .ps1 file");
        Assert.True(checkedFiles.Any(f => f.EndsWith(".py", StringComparison.Ordinal)), "A5 scope has no .py file");

        var missing = new List<string>();
        foreach (var rel in checkedFiles)
        {
            var lines = File.ReadLines(Path.Combine(root, rel)).Take(5);
            if (!lines.Any(l => l.Contains(SpdxHeader, StringComparison.Ordinal)))
            {
                missing.Add(rel);
            }
        }

        Assert.True(missing.Count == 0,
            $"{missing.Count} of {checkedFiles.Count} files lack SPDX header: " + string.Join(", ", missing.Take(20)));
    }

    // W1: no tracked files under work/ (temp dir must stay untracked).
    [Fact]
    public async Task W1_no_tracked_files_under_work()
    {
        var root = RepoRoot();
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-C");
        psi.ArgumentList.Add(root);
        psi.ArgumentList.Add("ls-files");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add("work");

        using var proc = Process.Start(psi) ?? throw new Xunit.Sdk.XunitException("git could not be started");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        Assert.True(proc.WaitForExit(30000), "git ls-files timed out");
        var stdout = await stdoutTask;
        var stderr = await stderrTask;

        Assert.True(proc.ExitCode == 0, $"git ls-files exited {proc.ExitCode}: {stderr}");
        Assert.True(string.IsNullOrWhiteSpace(stdout), "tracked files under work/: " + string.Join(", ", stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    }

    // A12: shipped src csproj TargetFramework starts with net10.0 (inherits Directory.Build.props when unset).
    [Fact]
    public void A12_shipped_src_projects_target_net10()
    {
        var root = RepoRoot();
        var csprojs = EnumerateRel(root, "src", "*.csproj")
            .Where(f => !IsGeneratedOrBuildOutput(f))
            .OrderBy(x => x)
            .ToList();
        Assert.True(csprojs.Count > 0, "no shipped src csproj found");

        var problems = new List<string>();
        foreach (var rel in csprojs)
        {
            var tf = ReadTargetFramework(root, rel);
            if (tf is null || !tf.StartsWith("net10.0", StringComparison.Ordinal))
            {
                problems.Add($"{rel}: TargetFramework '{tf ?? "<unset>"}'");
            }
        }

        Assert.True(problems.Count == 0, "non-net10 shipped projects: " + string.Join("; ", problems));
    }

    private static string? ReadTargetFramework(string root, string csprojRel)
    {
        var doc = XDocument.Load(Path.Combine(root, csprojRel));
        var own = doc.Descendants("TargetFramework").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0)
                  ?? doc.Descendants("TargetFrameworks").Select(e => e.Value.Split(';')[0].Trim()).FirstOrDefault(v => v.Length > 0);
        if (own != null) return own;

        // Fall back to the nearest Directory.Build.props above the project.
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.Combine(root, csprojRel))!);
        while (dir != null)
        {
            var props = Path.Combine(dir.FullName, "Directory.Build.props");
            if (File.Exists(props))
            {
                var pdoc = XDocument.Load(props);
                return pdoc.Descendants("TargetFramework").Select(e => e.Value.Trim()).FirstOrDefault(v => v.Length > 0);
            }

            dir = dir.Parent;
        }

        return null;
    }

    // A12 (R6): no BinaryFormatter / System.Runtime.Serialization.Formatters text in src/**/*.cs.
    [Fact]
    public void A12_no_BinaryFormatter_or_Formatters_text_in_src_sources()
    {
        var root = RepoRoot();
        var sources = EnumerateRel(root, "src", "*.cs")
            .Where(f => !IsGeneratedOrBuildOutput(f))
            .OrderBy(x => x)
            .ToList();
        Assert.True(sources.Count > 0, "no src *.cs files found");

        var hits = new List<string>();
        foreach (var rel in sources)
        {
            var text = File.ReadAllText(Path.Combine(root, rel));
            if (text.Contains("BinaryFormatter", StringComparison.Ordinal) ||
                text.Contains("System.Runtime.Serialization.Formatters", StringComparison.Ordinal))
            {
                hits.Add(rel);
            }
        }

        Assert.True(hits.Count == 0, "banned serializer text in: " + string.Join(", ", hits));
    }

    // S13: ETW adapter takes Microsoft.Diagnostics.Tracing.TraceEvent (MIT) with build/buildTransitive assets
    // excluded so the MS-proprietary natives (KernelTraceControl.dll, msdia140.dll) are never copied.
    private const string TraceEventId = "Microsoft.Diagnostics.Tracing.TraceEvent";
    private const string TraceEventManagedDll = "Microsoft.Diagnostics.Tracing.TraceEvent.dll";
    private static readonly string[] BannedTraceEventNatives = { "KernelTraceControl.dll", "msdia140.dll" };

    private static bool ExcludesBuildAssets(string excludeAssets)
    {
        var tokens = excludeAssets.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Contains("build", StringComparer.OrdinalIgnoreCase) &&
               tokens.Contains("buildTransitive", StringComparer.OrdinalIgnoreCase);
    }

    // Newest App build output dir (any config/TFM) = directory holding OpenTURZX.dll under src/OpenTurzx.App/bin.
    private static string? AppOutputDir(string root)
    {
        var binDir = Path.Combine(root, "src", "OpenTurzx.App", "bin");
        if (!Directory.Exists(binDir))
        {
            return null;
        }

        return Directory.EnumerateFiles(binDir, "OpenTURZX.dll", SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Select(Path.GetDirectoryName)
            .FirstOrDefault();
    }

    // S13 (a1): central version pin exists in Directory.Packages.props.
    [Fact]
    public void S13_TraceEvent_is_centrally_versioned_in_Directory_Packages_props()
    {
        var root = RepoRoot();
        var ids = PackageVersionIds(root);
        Assert.True(ids.Contains(TraceEventId),
            "Directory.Packages.props lacks PackageVersion Include=\"" + TraceEventId + "\"");
    }

    // S13 (a2): OpenTurzx.Core references TraceEvent and every reference excludes build;buildTransitive.
    [Fact]
    public void S13_OpenTurzx_Core_references_TraceEvent_with_build_assets_excluded()
    {
        var root = RepoRoot();
        var csprojRel = "src/OpenTurzx.Core/OpenTurzx.Core.csproj";
        var doc = XDocument.Load(Path.Combine(root, csprojRel));
        var refs = doc.Descendants("PackageReference")
            .Where(e => string.Equals((string?)e.Attribute("Include"), TraceEventId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.True(refs.Count > 0, csprojRel + " has no PackageReference to " + TraceEventId);

        var bad = refs
            .Where(e => !ExcludesBuildAssets((string?)e.Attribute("ExcludeAssets") ?? string.Empty))
            .Select(e => csprojRel + ": ExcludeAssets='" + ((string?)e.Attribute("ExcludeAssets") ?? "<unset>") + "'")
            .ToList();
        Assert.True(bad.Count == 0,
            "TraceEvent PackageReference must set ExcludeAssets=\"build;buildTransitive\": " + string.Join("; ", bad));
    }

    // S13 (b1): managed TraceEvent assembly is present in the App build output.
    [Fact]
    public void S13_App_output_contains_TraceEvent_managed_dll()
    {
        var root = RepoRoot();
        var outDir = AppOutputDir(root);
        Assert.True(outDir != null, "no OpenTurzx.App build output under src/OpenTurzx.App/bin (build first)");

        var dll = Path.Combine(outDir!, TraceEventManagedDll);
        Assert.True(File.Exists(dll), "TraceEvent managed dll missing from App output: " + dll);
    }

    // S13 (b2): no KernelTraceControl.dll / msdia140.dll anywhere under the App output (recursive).
    // Precondition asserts TraceEvent is actually present so this cannot pass vacuously on a package-less build.
    [Fact]
    public void S13_App_output_has_no_TraceEvent_native_binaries()
    {
        var root = RepoRoot();
        var outDir = AppOutputDir(root);
        Assert.True(outDir != null, "no OpenTurzx.App build output under src/OpenTurzx.App/bin (build first)");
        Assert.True(File.Exists(Path.Combine(outDir!, TraceEventManagedDll)),
            "precondition failed: TraceEvent not in App output, cannot verify native exclusion");

        var hits = Directory.EnumerateFiles(outDir!, "*", SearchOption.AllDirectories)
            .Where(f => BannedTraceEventNatives.Contains(Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        Assert.True(hits.Count == 0, "banned TraceEvent natives copied to App output: " + string.Join(", ", hits));
    }

    private static bool IsOwnAssembly(string fileName) =>
        fileName.Equals("OpenTURZX.dll", StringComparison.OrdinalIgnoreCase) ||
        fileName.StartsWith("OpenTurzx.", StringComparison.OrdinalIgnoreCase);

    // Third-party dlls = top-level *.dll plus runtimes/** *.dll in the App output, minus our own assemblies.
    private static List<string> ThirdPartyDlls(string outDir)
    {
        var top = Directory.EnumerateFiles(outDir, "*.dll", SearchOption.TopDirectoryOnly);
        var runtimesDir = Path.Combine(outDir, "runtimes");
        var runtimes = Directory.Exists(runtimesDir)
            ? Directory.EnumerateFiles(runtimesDir, "*.dll", SearchOption.AllDirectories)
            : Enumerable.Empty<string>();
        return top.Concat(runtimes).Where(f => !IsOwnAssembly(Path.GetFileName(f))).ToList();
    }

    // Name match against file name or assembly name (stem), case-insensitive, whole-token only.
    private static bool MentionsAssembly(string doc, string name) =>
        Regex.IsMatch(doc, @"(?<![\w.])" + Regex.Escape(name) + @"(?!\w|\.\w)", RegexOptions.IgnoreCase);

    // S13 (c): every third-party dll shipped in the App output must be named in docs/THIRDPARTY.md.
    // Precondition asserts output exists and holds >0 third-party dlls so the check cannot pass vacuously.
    [Fact]
    public void S13_every_App_output_third_party_dll_is_listed_in_THIRDPARTY_md()
    {
        var root = RepoRoot();
        var outDir = AppOutputDir(root);
        Assert.True(outDir != null, "no OpenTurzx.App build output under src/OpenTurzx.App/bin (build first)");

        var thirdParty = ThirdPartyDlls(outDir!);
        Assert.True(thirdParty.Count > 0, "precondition failed: no third-party dlls under App output " + outDir);

        var docPath = Path.Combine(root, "docs", "THIRDPARTY.md");
        Assert.True(File.Exists(docPath), "docs/THIRDPARTY.md missing: " + docPath);
        var doc = File.ReadAllText(docPath);

        var missing = thirdParty
            .Where(f => !MentionsAssembly(doc, Path.GetFileName(f)) &&
                        !MentionsAssembly(doc, Path.GetFileNameWithoutExtension(f)))
            .Select(f => Path.GetRelativePath(outDir!, f).Replace('\\', '/'))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0,
            "third-party dlls shipped but not named in docs/THIRDPARTY.md: " + string.Join(", ", missing));
    }

    // L2: THIRDPARTY.md keeps the history note for removed fonts (Michroma, RobotoCondensed-VF) and their licence.
    [Fact]
    public void L2_THIRDPARTY_md_mentions_removed_fonts()
    {
        var root = RepoRoot();
        var docPath = Path.Combine(root, "docs", "THIRDPARTY.md");
        Assert.True(File.Exists(docPath), "docs/THIRDPARTY.md missing: " + docPath);
        var doc = File.ReadAllText(docPath);

        foreach (var token in new[] { "Michroma", "RobotoCondensed-VF", "OFL-1.1" })
        {
            Assert.True(doc.Contains(token, StringComparison.Ordinal),
                "docs/THIRDPARTY.md does not mention '" + token + "'");
        }
    }
}
