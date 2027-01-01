// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Frames;

public static class ThemeVideoResolver
{
    private const long MaxBytes = 256L * 1024 * 1024;

    // The create command holds path + 4 length bytes in 240; the longest folder takes 18.
    private const int MaxPanelName = 240 - 4 - 18;

    // S01 5.4: the name alone is enough to find a video already stored on the panel; never touches the disk.
    public static string? VideoName(OpenThemeDocument theme) => SourceName(theme) is { } name ? PanelName(name) : null;

    // The panel takes short ASCII paths only; other names get safe characters plus a hash of the full name.
    private static string PanelName(string name)
    {
        if (name.Length <= MaxPanelName && name.All(c => c is >= ' ' and <= '~')) return name;
        string ext = Path.GetExtension(name);
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name)), 0, 8);
        var stem = Path.GetFileNameWithoutExtension(name).Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_');
        return string.Concat(stem.Take(MaxPanelName - ext.Length - hash.Length - 1)) + "-" + hash + ext;
    }

    private static string? SourceName(OpenThemeDocument theme)
    {
        var v = theme.Elements.FirstOrDefault(e => e is OpenVideoElement && e.Visible) as OpenVideoElement;
        if (v is null) return null;
        bool asset = !string.IsNullOrEmpty(v.Source) && theme.Assets.ContainsKey(v.Source);
        string? path = asset || string.IsNullOrEmpty(v.ExternalPath) ? v.Source : v.ExternalPath;
        string? name = Path.GetFileName(path);
        return name is not null && name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? name : null;
    }

    public static (string Name, byte[] Data)? Resolve(OpenThemeDocument theme)
    {
        var v = theme.Elements.FirstOrDefault(e => e is OpenVideoElement && e.Visible) as OpenVideoElement;
        if (v is null) return null;
        if (!string.IsNullOrEmpty(v.Source) && theme.Assets.TryGetValue(v.Source, out var bytes))
            return bytes.Length > 0 ? (PanelName(Path.GetFileName(v.Source)), bytes) : null;
        var p = v.ExternalPath;
        if (string.IsNullOrEmpty(p)) return null;
        try
        {
            if (!Path.IsPathFullyQualified(p) || !p.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) return null;
            var fi = new FileInfo(p);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.ReparsePoint) || fi.Length == 0 || fi.Length > MaxBytes) return null;
            return (PanelName(fi.Name), File.ReadAllBytes(p));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static (string Name, byte[] Data)? Resolve(OpenThemeDocument theme, System.Collections.Generic.IEnumerable<string>? searchRoots)
    {
        if (Resolve(theme) is { } direct) return direct;
        if (searchRoots is null) return null;
        string? name = SourceName(theme);
        if (string.IsNullOrEmpty(name)) return null;
        string? found = FindVideoFile(name, ResolutionFolder(theme.Canvas?.Width ?? 0, theme.Canvas?.Height ?? 0), searchRoots);
        return found is null ? null : TryReadVideo(found);
    }

    // Vendor layout: <short side><long side> (e.g. 4801920 for both 1920x480 and 480x1920; 320960 for 960x320 / 963x320).
    public static string? ResolutionFolder(int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        int lo = Math.Min(width, height), hi = Math.Max(width, height);
        foreach (var (mw, mh) in CanonicalPanelSizes)
        {
            if (Math.Abs(lo - mw) <= 4 && Math.Abs(hi - mh) <= 4)
            {
                lo = mw; hi = mh;
                break;
            }
        }
        return System.FormattableString.Invariant($"{lo}{hi}");
    }

    // Supported display specifications (DisplayModelTable), normalized as (shortSide, longSide).
    private static readonly (int Short, int Long)[] CanonicalPanelSizes =
    {
        (180, 640), (240, 320), (272, 480), (320, 320), (320, 480), (320, 960),
        (368, 960), (400, 400), (462, 1920), (480, 480), (480, 640), (480, 800),
        (480, 1920), (720, 720), (720, 1280), (720, 1568), (720, 1920), (800, 1280), (1080, 2320),
    };

    // First usable file named `name`: root\<res>\name, root\name, then root\<any subfolder>\name.
    public static string? FindVideoFile(string name, string? resFolder, System.Collections.Generic.IEnumerable<string> searchRoots)
    {
        foreach (string root in searchRoots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            if (resFolder is not null && UsableForResolution(Path.Combine(root, resFolder, name), resFolder) is { } byRes) return byRes;
            if (UsableForResolution(Path.Combine(root, name), resFolder) is { } inRoot) return inRoot;
            if (resFolder is not null) continue; // never take a clip made for another panel resolution
            try
            {
                foreach (string sub in Directory.EnumerateDirectories(root))
                {
                    if (Usable(Path.Combine(sub, name)) is { } inSub) return inSub;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    // Checks file usability and, when an MP4 header carries video dimensions, ensures they match the target panel resolution
    // (or are unparsed/synthetic, e.g. in unit tests). Prevents copying a 480x1920 clip into a 320960 theme folder.
    internal static bool MatchesResolution(string path, string? resFolder)
    {
        if (resFolder is null) return true;
        var dim = OpenTurzx.Core.Video.Mp4Dimensions.TryRead(path);
        if (dim is null) return true; // non-MP4 or synthetic test bytes
        string? actual = ResolutionFolder(dim.Value.Width, dim.Value.Height);
        // Reject only when the clip is clearly built for a different canonical panel resolution (e.g. 4801920 vs 320960).
        if (actual is null || string.Equals(actual, resFolder, StringComparison.Ordinal)) return true;
        return !IsCanonicalPanelSize(dim.Value.Width, dim.Value.Height);
    }

    private static bool IsCanonicalPanelSize(int width, int height)
    {
        int lo = Math.Min(width, height), hi = Math.Max(width, height);
        foreach (var (mw, mh) in CanonicalPanelSizes)
            if (Math.Abs(lo - mw) <= 4 && Math.Abs(hi - mh) <= 4) return true;
        return false;
    }

    private static string? UsableForResolution(string path, string? resFolder)
    {
        string? u = Usable(path);
        return u is not null && MatchesResolution(u, resFolder) ? u : null;
    }

    private static string? Usable(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists && !fi.Attributes.HasFlag(FileAttributes.ReparsePoint) && fi.Length > 0 && fi.Length <= MaxBytes ? fi.FullName : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static (string Name, byte[] Data)? TryReadVideo(string path)
    {
        try
        {
            if (Usable(path) is not { } full) return null;
            return (PanelName(Path.GetFileName(full)), File.ReadAllBytes(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
