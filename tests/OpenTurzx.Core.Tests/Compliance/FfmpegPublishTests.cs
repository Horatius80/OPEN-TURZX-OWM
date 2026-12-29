// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// T322: publish.ps1 ships the pinned GPL ffmpeg.exe + ffprobe.exe (third-party/ffmpeg.json).
// Static text parse only: no network, no publish run, no process launch.
public sealed class FfmpegPublishTests
{
    private const string Url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2025-12-31-14-28/ffmpeg-n7.1.3-22-g40b336e650-win64-gpl-7.1.zip";
    private const string Sha = "c6823deb11f3f1cb4095a9b5396cfd7a4c2e013da0271d1294c45f25a06f42f2";
    private const string SourceUrl = "https://github.com/FFmpeg/FFmpeg/archive/40b336e65043cbde6136ed338a18e3941dd0e6da.tar.gz";
    private const string RecipeUrl = "https://github.com/BtbN/FFmpeg-Builds/tree/autobuild-2025-12-31-14-28";

    [Fact]
    public void Json_has_all_keys_and_pinned_values()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "third-party", "ffmpeg.json")));
        var r = doc.RootElement;
        string S(string key)
        {
            Assert.True(r.TryGetProperty(key, out var v), "ffmpeg.json key missing: " + key);
            Assert.Equal(JsonValueKind.String, v.ValueKind);
            return v.GetString()!;
        }
        Assert.Equal("n7.1.3-22-g40b336e650", S("version"));
        Assert.Equal("GPL-3.0-or-later", S("spdx"));
        Assert.Equal("Copyright (c) 2000-2025 the FFmpeg developers", S("copyright"));
        Assert.False(string.IsNullOrWhiteSpace(S("name")));
        Assert.Equal(Url, S("url"));
        Assert.Equal(Sha, S("sha256"));
        Assert.Matches("^[0-9a-f]{64}$", S("sha256"));
        Assert.Equal("ffmpeg-n7.1.3-22-g40b336e650-win64-gpl-7.1", S("zipRoot"));
        Assert.Equal(SourceUrl, S("sourceUrl"));
        Assert.Equal(RecipeUrl, S("buildRecipeUrl"));
        Assert.True(r.TryGetProperty("sizeBytes", out var size));
        Assert.Equal(156181011L, size.GetInt64());
        Assert.True(r.TryGetProperty("exeEntries", out var entries));
        Assert.Equal(new[] { "bin/ffmpeg.exe", "bin/ffprobe.exe" }, entries.EnumerateArray().Select(e => e.GetString()).ToArray());
        var url = S("url");
        Assert.StartsWith("https://", url);
        foreach (var bad in new[] { "latest", "lgpl", "shared" })
        {
            Assert.DoesNotContain(bad, url, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Publish_reads_ffmpeg_json_and_verifies_sha256_before_extract()
    {
        var code = PublishCode();
        Assert.Contains(code, l => l.Contains("ffmpeg.json"));
        var hash = code.FindIndex(l => l.Contains("Get-FileHash") && l.Contains("SHA256"));
        var open = code.FindIndex(l => l.Contains("ZipFile") && l.Contains("OpenRead"));
        Assert.True(hash >= 0, "publish.ps1 has no Get-FileHash -Algorithm SHA256");
        Assert.True(open >= 0, "publish.ps1 has no ZipFile.OpenRead");
        Assert.True(hash < open, "sha256 must be verified before the zip is opened");
        var cmp = Enumerable.Range(0, code.Count)
            .Where(i => i > hash && i < open && code[i].Contains("sha256", StringComparison.OrdinalIgnoreCase)
                        && Regex.IsMatch(code[i], @"-(ne|eq|ieq|ine)\b", RegexOptions.IgnoreCase))
            .ToList();
        Assert.NotEmpty(cmp);
        Assert.True(cmp.Any(i => code.Skip(i).Take(3).Any(l => Regex.IsMatch(l, @"\bFail\b"))),
            "sha256 compare is not followed by Fail within 3 lines");
    }

    [Fact]
    public void Publish_fails_when_exe_entry_or_output_missing()
    {
        var code = PublishCode();
        var entryNull = Enumerable.Range(0, code.Count)
            .Where(i => Regex.IsMatch(code[i], @"-not\s+\$\w*entry|\$\w*entry\w*\s+-eq\s+\$null|\$null\s+-eq\s+\$\w*entry", RegexOptions.IgnoreCase))
            .ToList();
        Assert.NotEmpty(entryNull);
        Assert.True(entryNull.Any(i => code.Skip(i).Take(3).Any(l => Regex.IsMatch(l, @"\bFail\b"))),
            "missing zip entry is not followed by Fail");
        foreach (var exe in new[] { "ffmpeg.exe", "ffprobe.exe" })
        {
            var idx = Enumerable.Range(0, code.Count)
                .Where(i => code[i].Contains("Test-Path") && code[i].Contains(exe))
                .ToList();
            Assert.NotEmpty(idx);
            Assert.True(idx.Any(i => code.Skip(i).Take(3).Any(l => Regex.IsMatch(l, @"\bFail\b"))),
                exe + " presence check is not followed by Fail");
        }
    }

    [Fact]
    public void Publish_has_FfmpegZip_override_param_still_hashed()
    {
        var code = PublishCode();
        Assert.Contains(code, l => Regex.IsMatch(l, @"\[string\]\s*\$FfmpegZip"));
        var use = code.FindIndex(l => l.Contains("$FfmpegZip") && !Regex.IsMatch(l, @"\[string\]\s*\$FfmpegZip"));
        var hash = code.FindIndex(l => l.Contains("Get-FileHash"));
        Assert.True(use >= 0, "$FfmpegZip is declared but never used");
        Assert.True(hash > use, "the override must flow into the Get-FileHash verification");
    }

    [Fact]
    public void Publish_notice_has_ffmpeg_row_and_no_No_FFmpeg_claim()
    {
        var text = string.Join("\n", PublishCode());
        Assert.DoesNotContain("No FFmpeg or other native", text);
        Assert.Contains("ffmpeg.exe, ffprobe.exe", text);
        Assert.Contains("licenses/COPYING.GPLv3", text);
        Assert.Contains("No other native binaries are shipped", text);
        Assert.Contains("unmodified upstream GPL build", text);
    }

    [Fact]
    public void Publish_source_offer_links_ffmpeg_source_and_copies_licence()
    {
        var text = string.Join("\n", PublishCode());
        Assert.Contains("sourceUrl", text);
        Assert.Contains("buildRecipeUrl", text);
        Assert.Contains("corresponding source", text);
        Assert.Matches(@"Copy-Item[^\n]*LICENSE[^\n]*COPYING\.GPLv3", text);
    }

    [Fact]
    public void ThirdParty_has_no_binaries()
    {
        var dir = Path.Combine(RepoRoot(), "third-party");
        Assert.True(Directory.Exists(dir));
        var bad = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => new[] { ".exe", ".zip", ".dll" }.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(bad);
    }

    [Fact]
    public void Repo_LICENSE_is_GPLv3()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "LICENSE"));
        Assert.Contains("GNU GENERAL PUBLIC LICENSE", text);
        Assert.Contains("Version 3, 29 June 2007", text);
    }

    private static System.Collections.Generic.List<string> PublishCode()
    {
        var path = Path.Combine(RepoRoot(), "tools", "publish.ps1");
        Assert.True(File.Exists(path), "tools/publish.ps1 missing: " + path);
        return File.ReadAllLines(path).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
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
