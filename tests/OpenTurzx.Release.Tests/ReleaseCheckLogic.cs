// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace OpenTurzx.Release.Tests;

/// <summary>
/// Pure release-folder check logic (S12 sec 6-7, REL1). Shared by the Release category checks
/// (run on the real publish output) and by planted-fault unit tests in OpenTurzx.Core.Tests (linked source file).
/// </summary>
internal static class ReleaseCheckLogic
{
    // A6: banned DLL names. Gate returns true when the file version makes the name banned (null = unknown version = banned).
    private static readonly (string Glob, Func<Version?, bool>? Banned)[] BannedDlls =
    {
        ("LibUsbDotNet.LibUsbDotNet.dll", v => v is null || v.Major < 3),
        ("RJCP.SerialPortStream.dll", null),
        ("MediaInfoDotNet.dll", null),
        ("MediaInfo.dll", null),
        ("Microsoft.WindowsAPICodePack*.dll", null),
        ("COSXML.dll", null),
        ("COSSTS.dll", null),
        ("BouncyCastle.Crypto.dll", null),
        ("DotNetZip.dll", null),
        ("HidLibrary.dll", null),
        ("NAudio.dll", v => v is null || v.Major == 1),
        ("Newtonsoft.Json.dll", null),
        ("System.Web.Http.dll", null),
        ("System.Net.Http.Formatting.dll", null),
        ("Microsoft.Win32.TaskScheduler.dll", v => v is null || (v.Major == 2 && v.Minor == 12 && v.Build == 1)),
        ("KernelTraceControl.dll", null),
        ("msdia140.dll", null),
        ("ImageSharp*.dll", null),
        ("SixLabors*.dll", null),
        ("HWiNFO*", null),
    };

    public static string[] AllFiles(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories);

    /// <summary>Relative paths (under root) of files whose name matches any of the globs (case-insensitive, '*' wildcard).</summary>
    public static List<string> FilesMatching(string root, params string[] globs) =>
        AllFiles(root)
            .Where(f => globs.Any(g => GlobMatch(Path.GetFileName(f), g)))
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();

    public static bool GlobMatch(string fileName, string glob) =>
        Regex.IsMatch(fileName, "^" + Regex.Escape(glob).Replace("\\*", ".*") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static List<string> BannedDllViolations(string root)
    {
        var violations = new List<string>();
        foreach (var (glob, banned) in BannedDlls)
            foreach (var rel in FilesMatching(root, glob))
                if (banned is null || banned(FileVersionOf(Path.Combine(root, rel))))
                    violations.Add(rel);
        return violations;
    }

    public static List<string> DriverFiles(string root) =>
        FilesMatching(root, "*.sys", "*.inf", "*.cat", "WinRing0*", "PawnIO*");

    public static List<string> ManufacturerNames(string root) =>
        FilesMatching(root, "TURZX*", "*.turtheme", "UsbMonitor*", "Unispace*");

    public static List<string> KernelTraceOrDiaDlls(string root) =>
        FilesMatching(root, "KernelTraceControl.dll", "msdia140.dll");

    public static List<string> GpuVendorDlls(string root) =>
        FilesMatching(root, "nvml.dll", "amdadlx64.dll", "atiadlxx.dll");

    public static List<string> PdbFiles(string root) => FilesMatching(root, "*.pdb");

    /// <summary>T322: FFmpeg payload of the release root: missing files, and notices that do not mention FFmpeg.</summary>
    public static List<string> FfmpegPayloadProblems(string root)
    {
        var problems = new[] { "ffmpeg.exe", "ffprobe.exe", "licenses/COPYING.GPLv3" }
            .Where(rel => !File.Exists(Path.Combine(root, rel)))
            .ToList();
        var notices = Path.Combine(root, "THIRD-PARTY-NOTICES.md");
        if (!File.Exists(notices) || !File.ReadAllText(notices).Contains("FFmpeg", StringComparison.OrdinalIgnoreCase))
            problems.Add("THIRD-PARTY-NOTICES.md: FFmpeg");
        return problems;
    }

    /// <summary>A4: DLL names mentioned in notices text vs shipped top-level third-party DLLs (non OpenTurzx.*), both directions.</summary>
    public static (List<string> MissingFromNotices, List<string> ExtraInNotices) NoticesMismatch(string root, string noticesText)
    {
        var named = Regex.Matches(noticesText, @"[A-Za-z0-9_.\-]+\.dll", RegexOptions.IgnoreCase)
            .Select(m => m.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var shipped = ShippedThirdPartyDlls(root);
        // S34: DLLs bundled inside the single-file helper are not on disk; their names appear in its bundle manifest.
        var helper = Path.Combine(root, "OpenTURZX.Helper.exe");
        var helperBytes = File.Exists(helper) ? File.ReadAllBytes(helper) : Array.Empty<byte>();
        bool Bundled(string n) => helperBytes.AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(n)) >= 0;
        return (shipped.Where(n => !named.Contains(n)).OrderBy(n => n).ToList(),
                named.Where(n => !shipped.Contains(n) && !Bundled(n)).OrderBy(n => n).ToList());
    }

    public static HashSet<string> ShippedThirdPartyDlls(string root) =>
        Directory.GetFiles(root, "*.dll", SearchOption.TopDirectoryOnly)
            .Select(f => Path.GetFileName(f))
            .Where(n => !n.StartsWith("OpenTurzx.", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static Version? FileVersionOf(string path) =>
        Version.TryParse(FileVersionInfo.GetVersionInfo(path).FileVersion, out var v) ? v : null;
}
