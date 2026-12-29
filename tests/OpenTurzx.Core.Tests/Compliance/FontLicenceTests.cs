// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using Xunit;

namespace OpenTurzx.Core.Tests.Compliance;

// T015: every bundled font family ships its licence text and is listed in the release notices.
public sealed class FontLicenceTests
{
    private const string OflMarker = "SIL OPEN FONT LICENSE Version 1.1";
    private const string MitMarker = "Permission is hereby granted";

    private static readonly string[] AllLicenceFiles =
    {
        "Audiowide-OFL.txt", "Oxanium-OFL.txt", "RobotoCondensed-OFL.txt",
        "OFL-Selawik-1.1.txt", "LICENSE-FluentSystemIcons-MIT.txt",
        "NotoSansCJK-OFL.txt",
    };

    private sealed record Spec(string TtfGlob, string LicFile, string Marker, string DocName);

    private static readonly Dictionary<string, Spec> Specs = new()
    {
        ["Audiowide"] = new("Audiowide*.ttf", "Audiowide-OFL.txt", OflMarker, "Audiowide"),
        ["Oxanium"] = new("Oxanium*.ttf", "Oxanium-OFL.txt", OflMarker, "Oxanium"),
        ["RobotoCondensed"] = new("RobotoCondensed*.ttf", "RobotoCondensed-OFL.txt", OflMarker, "Roboto Condensed"),
        ["Selawik"] = new("selaw*.ttf", "OFL-Selawik-1.1.txt", OflMarker, "Selawik"),
        ["FluentSystemIcons"] = new("FluentSystemIcons*.ttf", "LICENSE-FluentSystemIcons-MIT.txt", MitMarker, "Fluent UI System Icons"),
    };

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

    private static string FontsDir(string root)
    {
        var dir = Path.Combine(root, "src", "OpenTurzx.App", "Assets", "Fonts");
        Assert.True(Directory.Exists(dir), "Fonts dir missing: " + dir);
        return dir;
    }

    // publish.ps1 text without comment-only lines (a '#' comment must not satisfy a check).
    private static string PublishCode(string root)
    {
        var path = Path.Combine(root, "tools", "publish.ps1");
        Assert.True(File.Exists(path), "tools/publish.ps1 missing: " + path);
        var lines = File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith('#'));
        return string.Join("\n", lines);
    }

    [Theory]
    [InlineData("Audiowide")]
    [InlineData("Oxanium")]
    [InlineData("RobotoCondensed")]
    [InlineData("Selawik")]
    [InlineData("FluentSystemIcons")]
    public void Family_has_ttf_and_nonempty_licence(string family)
    {
        var (ttfGlob, licFile, marker, _) = Specs[family];
        var fonts = FontsDir(RepoRoot());
        var ttfs = Directory.GetFiles(fonts, ttfGlob);
        Assert.True(ttfs.Length >= 1, family + ": no ttf matching " + ttfGlob);

        var licPath = Path.Combine(fonts, licFile);
        Assert.True(File.Exists(licPath), family + ": licence file missing: " + licFile);
        var text = File.ReadAllText(licPath);
        Assert.True(new FileInfo(licPath).Length > 200, family + ": licence file too small: " + licFile);
        Assert.Contains(marker, text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Audiowide")]
    [InlineData("Oxanium")]
    [InlineData("RobotoCondensed")]
    [InlineData("Selawik")]
    [InlineData("FluentSystemIcons")]
    public void ThirdPartyMd_has_row(string family)
    {
        var docName = Specs[family].DocName;
        var path = Path.Combine(RepoRoot(), "docs", "THIRDPARTY.md");
        Assert.True(File.Exists(path), "docs/THIRDPARTY.md missing: " + path);
        Assert.Contains(docName, File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Audiowide")]
    [InlineData("Oxanium")]
    [InlineData("RobotoCondensed")]
    [InlineData("Selawik")]
    [InlineData("FluentSystemIcons")]
    public void PublishScript_emits_row_and_copies_licence(string family)
    {
        var licFile = Specs[family].LicFile;
        var code = PublishCode(RepoRoot());
        var squashed = code.Replace(" ", string.Empty, StringComparison.Ordinal);
        Assert.True(
            squashed.Contains(family, StringComparison.OrdinalIgnoreCase),
            family + ": tools/publish.ps1 has no notices entry for the family");
        Assert.True(
            code.Contains(licFile, StringComparison.OrdinalIgnoreCase),
            family + ": tools/publish.ps1 does not reference licence file " + licFile);
        Assert.True(
            code.Contains("Assets", StringComparison.OrdinalIgnoreCase)
            && code.Contains("Fonts", StringComparison.OrdinalIgnoreCase),
            "tools/publish.ps1 does not read the font licences from Assets/Fonts");
    }

    [Fact]
    public void NotoSansCJK_licence_and_publish_entry_present()
    {
        var fonts = FontsDir(RepoRoot());
        var licPath = Path.Combine(fonts, "NotoSansCJK-OFL.txt");
        Assert.True(File.Exists(licPath), "NotoSansCJK-OFL.txt missing");
        var text = File.ReadAllText(licPath);
        Assert.Contains(OflMarker, text, StringComparison.OrdinalIgnoreCase);

        var code = PublishCode(RepoRoot());
        Assert.Contains("NotoSansCJK-OFL.txt", code, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PublishScript_has_no_No_fonts_line()
    {
        var path = Path.Combine(RepoRoot(), "tools", "publish.ps1");
        Assert.True(File.Exists(path), "tools/publish.ps1 missing: " + path);
        var text = File.ReadAllText(path);
        Assert.False(
            text.Contains("No fonts", StringComparison.OrdinalIgnoreCase),
            "tools/publish.ps1 still claims 'No fonts ... are shipped'");
    }

    [Fact]
    public void Every_ttf_and_txt_is_covered()
    {
        var fonts = FontsDir(RepoRoot());
        var globs = new[] { "Audiowide*.ttf", "Oxanium*.ttf", "RobotoCondensed*.ttf", "selaw*.ttf", "FluentSystemIcons*.ttf", "NotoSansCJK*.otf" };
        var fontExts = new[] { "*.ttf", "*.otf" };
        var fontsAll = fontExts
            .SelectMany(ext => Directory.GetFiles(fonts, ext).Select(Path.GetFileName))
            .ToArray();
        Assert.NotEmpty(fontsAll);
        foreach (var glob in globs)
        {
            Assert.True(Directory.GetFiles(fonts, glob).Length >= 1, "no font file for glob " + glob);
        }

        var covered = globs.SelectMany(g => Directory.GetFiles(fonts, g)).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var font in fontsAll)
        {
            Assert.True(covered.Contains(font!), "font not covered by a known family: " + font);
        }

        var txts = Directory.GetFiles(fonts, "*.txt").Select(Path.GetFileName).ToArray();
        Assert.NotEmpty(txts);
        foreach (var txt in txts)
        {
            Assert.True(
                AllLicenceFiles.Contains(txt!, StringComparer.OrdinalIgnoreCase),
                "licence text not belonging to a known family: " + txt);
        }
    }
}
