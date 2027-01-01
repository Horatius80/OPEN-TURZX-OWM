// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Media;
using OpenTurzx.App.Views;
using OpenTurzx.Core.Fonts;
using OpenTurzx.Core.Render;

namespace OpenTurzx.App.Imaging;

// S03 sec 3.4 font catalog over WPF (S12 D12/D17).
public sealed class WpfFontCatalog : IFontCatalog
{
    // family -> folder URI holding the loaded asset (used by WpfTextRasterizer).
    internal static readonly ConcurrentDictionary<string, Uri> AssetFamilies =
        new(StringComparer.OrdinalIgnoreCase);

    // content handle -> declared family
    private static readonly ConcurrentDictionary<string, string> AssetNames = new(StringComparer.OrdinalIgnoreCase);

    internal static bool TryGetAsset(string family, out Uri folder, out string declared)
    {
        declared = AssetNames.TryGetValue(family, out var name) ? name : family;
        return AssetFamilies.TryGetValue(family, out folder!);
    }

    private static readonly Lazy<string> TempDir = new(() =>
    {
        string d = Path.Combine(Path.GetTempPath(), "OpenTurzx-fonts-" + Environment.ProcessId);
        Directory.CreateDirectory(d);
        return d;
    });

    private readonly string? _appFontRoot;

    public WpfFontCatalog() : this(MissingFontsWindow.DefaultFontsRoot) { }

    // S40 sec 1.3c: per-user font folder, loaded into this process only.
    public WpfFontCatalog(string appFontRoot) => _appFontRoot = appFontRoot;

    public bool IsInstalled(string family)
    {
        if (string.IsNullOrWhiteSpace(family)) return false;
        family = family.Trim();
        return IsSystemFont(family) || IsInstalledInAppRoot(family);
    }

    private static readonly ConcurrentDictionary<string, bool> SystemFontResults = new(StringComparer.OrdinalIgnoreCase);

    private static bool IsSystemFont(string family)
    {
        try
        {
            foreach (var f in Fonts.SystemFontFamilies)
            {
                if (string.Equals(f.Source, family, StringComparison.OrdinalIgnoreCase)) return true;
                if (f.FamilyNames.Values.Any(n => string.Equals(n, family, StringComparison.OrdinalIgnoreCase))) return true;
            }
            using var installed = new System.Drawing.Text.InstalledFontCollection();
            if (installed.Families.Any(f => string.Equals(f.Name, family, StringComparison.OrdinalIgnoreCase))) return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("system font scan: " + ex.Message);
        }
        return false;
    }

    // S40 sec 3.4: the family to draw; a missing vendor font gives its registered or installed substitute.
    // Called for every text of every frame: no disk access, system scan results are cached.
    internal static string RenderFamily(string family)
    {
        family = family.Trim();
        if (AssetFamilies.ContainsKey(family)) return family;
        if (FontLookAlikes.Find(family) is not { IsStatic: true, Substitute: { } substitute }) return family;
        if (SystemFontResults.GetOrAdd(family, IsSystemFont)) return family;
        return AssetFamilies.ContainsKey(substitute) || SystemFontResults.GetOrAdd(substitute, IsSystemFont)
            ? substitute
            : family;
    }

    // S40 sec 1.3c: the renderers only look in AssetFamilies; register everything at start and after an install.
    internal void RegisterAppFonts()
    {
        if (!Directory.Exists(_appFontRoot)) return;
        try
        {
            // The first file of a name wins, as in IsInstalledInAppRoot.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, file) in EnumerateFontFamilies(_appFontRoot))
            {
                if (!seen.Add(name.Trim())) continue;
                // The renderers look in AssetFamilies first: one app file must not replace an installed family.
                if (SystemFontResults.GetOrAdd(name.Trim(), IsSystemFont)) continue;
                try
                {
                    Register(name.Trim(), file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    seen.Remove(name.Trim());
                    Trace.TraceWarning("app font " + file + ": " + ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("app font folder: " + ex.Message);
        }
    }

    // Scanned on every call: files come and go while the app runs.
    internal bool IsInstalledInAppRoot(string family)
    {
        if (!Directory.Exists(_appFontRoot)) return false;
        try
        {
            foreach (var (name, file) in EnumerateFontFamilies(_appFontRoot))
            {
                if (!string.Equals(name.Trim(), family, StringComparison.OrdinalIgnoreCase)) continue;
                Register(family, file);
                return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("app font folder: " + ex.Message);
        }
        return false;
    }

    private static void Register(string family, string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        // The renderers need a folder holding this file only; downloads sit next to OFL.txt.
        string dir = Path.Combine(TempDir.Value, "app-" + Convert.ToHexString(SHA256.HashData(bytes)));
        string copy = Path.Combine(dir, "font" + Path.GetExtension(file).ToLowerInvariant());
        lock (AssetFamilies)
        {
            if (!File.Exists(copy))
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(copy, bytes);
            }
            // An embedded theme asset of the same name wins (S40 sec 1.3a).
            if (!AssetFamilies.TryGetValue(family, out var current)
                || current.LocalPath.StartsWith(Path.Combine(TempDir.Value, "app-"), StringComparison.OrdinalIgnoreCase))
                AssetFamilies[family] = new Uri(dir + Path.DirectorySeparatorChar);
        }
    }

    internal static bool IsSupportedFontExtension(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".ttf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".otf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ttc", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".otc", StringComparison.OrdinalIgnoreCase);
    }

    // Family names in every language, alone and with the face name (as the import matches them).
    private static IEnumerable<(string Family, string File)> EnumerateFontFamilies(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        foreach (string file in Directory.EnumerateFiles(root, "*", options))
        {
            if (!IsSupportedFontExtension(file)) continue;
            if (Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar).Contains(".tmp", StringComparer.OrdinalIgnoreCase)) continue;
            var names = new List<string>();
            try
            {
                var face = new GlyphTypeface(new Uri(file));
                foreach (string name in face.FamilyNames.Values.Concat(face.Win32FamilyNames.Values))
                {
                    names.Add(name);
                    names.AddRange(face.Win32FaceNames.Values.Select(style => name + " " + style));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FileFormatException
                or NotSupportedException or ArgumentException)
            {
                Trace.TraceWarning("unreadable font " + file + ": " + ex.Message);
            }
            foreach (string name in names) yield return (name, file);
        }
    }

    public bool TryLoadAsset(string assetName, byte[] bytes, out string family)
    {
        family = "";
        try
        {
            // Handle per content: two assets may declare the same family.
            string handle = "asset#" + Convert.ToHexString(SHA256.HashData(bytes));
            lock (AssetFamilies)
            {
                if (!TryGetAsset(handle, out var folder, out string name))
                {
                    string ext = Path.GetExtension(assetName);
                    if (!IsSupportedFontExtension(assetName)) ext = ".ttf";
                    string dir = Path.Combine(TempDir.Value, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(dir);
                    string file = Path.Combine(dir, "font" + ext);
                    File.WriteAllBytes(file, bytes);
                    var gt = new GlyphTypeface(new Uri(file));
                    string? declared = null;
                    if (gt.FamilyNames.TryGetValue(CultureInfo.GetCultureInfo("en-US"), out var en)) declared = en;
                    declared ??= gt.FamilyNames.Values.FirstOrDefault();
                    if (string.IsNullOrWhiteSpace(declared)) return false;
                    folder = new Uri(dir + Path.DirectorySeparatorChar);
                    // Verify WPF can enumerate the family from the folder.
                    if (Fonts.GetFontFamilies(folder).Count() == 0) return false;
                    name = declared;
                    AssetNames[handle] = name;
                    AssetFamilies[handle] = folder;
                }
                // Themes without fontAsset name the family: the last load wins.
                AssetFamilies[name] = folder;
            }
            family = handle;
            return true;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("font asset: " + ex.GetType().Name);
            family = "";
            return false;
        }
    }
}
