// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Text.RegularExpressions;
using System.Windows.Media;
using Xunit;

namespace OpenTurzx.App.Tests.Fonts;

// Bundled-font contract: App.xaml declares "IconFont" and "UiFont" FontFamily resources pointing at the bundled
// TTFs (WPF Resource items in the App assembly), and those TTFs load real glyphs regardless of installed fonts.
// Avoids Application/LoadComponent (only one Application instance per process).
public class BundledFontTests
{
    private const string PackRoot = "./Assets/Fonts/";
    private const int MinGlyphs = 100;
    // T794 (b1964dcd): BodyFont and BodyFontRegular got the bundled Noto Sans CJK SC (from T651, ee8c37aa) as CJK fallback.
    private const string CjkFallback = ", " + PackRoot + "#Noto Sans CJK SC";
    private const string CjkFile = "notosanscjksc-regular.otf";

    [Fact]
    public void IconFont_resource_resolves_to_bundled_FluentSystemIcons_with_glyphs()
    {
        Assert.Equal(PackRoot + "#FluentSystemIcons-Regular", FontResource("IconFont"));
        Assert.True(GlyphCount("assets/fonts/fluentsystemicons-regular.ttf") > MinGlyphs,
            "Fluent Regular TTF must map more than " + MinGlyphs + " codepoints");
    }

    [Fact]
    public void BodyFont_resource_is_bundled_RobotoCondensed_SemiLight_with_glyphs()
    {
        // UD 2026-12-26 FONT FINAL: app text Light 300 -> "RobotoCondensed SemiLight" (350).
        Assert.Equal(PackRoot + "#RobotoCondensed SemiLight" + CjkFallback, FontResource("BodyFont"));
        AssertChainIsBundled(FontResource("BodyFont"), "RobotoCondensedSemiLight-Regular.ttf", CjkFile);
    }

    [Fact]
    public void IconFont_resource_resolved_like_WPF_contains_settings_glyph()
    {
        var src = FontResource("IconFont");
        // Resolve against App.xaml's location on disk (file base URI): same relative-URI logic, no Application instance needed.
        var appXaml = new FileInfo(Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App", "App.xaml"));
        var ff = new FontFamily(new Uri(appXaml.FullName), src);
        var ok = false;
        foreach (var tf in ff.GetTypefaces())
            if (tf.TryGetGlyphTypeface(out var gt) && gt.CharacterToGlyphMap.ContainsKey(0xF6A9)) ok = true;
        Assert.True(ok, "FontFamily('" + src + "') must resolve to a face containing U+F6A9");
    }

    [Fact]
    public void TitleFont_resource_is_Audiowide_with_glyph_T()
    {
        Assert.Equal(PackRoot + "#Audiowide", FontResource("TitleFont"));
        var ff = new FontFamily(new Uri(new FileInfo(Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App", "App.xaml")).FullName), FontResource("TitleFont"));
        Assert.Contains(ff.GetTypefaces(), tf => tf.TryGetGlyphTypeface(out var gt) && gt.Win32FamilyNames.Values.Any(n => n.Contains("Audiowide", StringComparison.OrdinalIgnoreCase)) && gt.CharacterToGlyphMap.ContainsKey('T'));
    }

    [Fact]
    public void Michroma_is_not_bundled_and_StripFont_key_is_gone()
    {
        Assert.False(File.Exists(Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App", "Assets", "Fonts", "Michroma-Regular.ttf")));
        Assert.DoesNotContain("StripFont", File.ReadAllText(Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App", "App.xaml")));
    }

    [Theory]
    [InlineData("DashFont", PackRoot + "#Oxanium", "oxanium-vf.ttf")]
    [InlineData("BodyFont", PackRoot + "#RobotoCondensed SemiLight" + CjkFallback, "RobotoCondensedSemiLight-Regular.ttf", CjkFile)]
    [InlineData("BodyFontRegular", PackRoot + "#RobotoCondensed Book" + CjkFallback, "robotocondensedbook-regular.ttf", CjkFile)]
    public void Dash_and_body_fonts_resolve_to_bundled_families_with_glyphs(string key, string chain, params string[] files)
    {
        Assert.Equal(chain, FontResource(key));
        AssertChainIsBundled(FontResource(key), files);
    }

    // Each family of the chain, in order, must resolve to its bundled file (not a system fallback) that has glyphs.
    private static void AssertChainIsBundled(string chain, params string[] files)
    {
        var families = chain.Split(',', StringSplitOptions.TrimEntries);
        Assert.Equal(files.Length, families.Length);
        var appDir = Path.Combine(FindRepoRoot(), "src", "OpenTurzx.App");
        var appXaml = new Uri(Path.Combine(appDir, "App.xaml"));
        for (var i = 0; i < files.Length; i++)
        {
            var path = Path.Combine(appDir, "Assets", "Fonts", files[i]);
            Assert.True(File.Exists(path), path);
            Assert.Contains(new FontFamily(appXaml, families[i]).GetTypefaces(), tf =>
                tf.TryGetGlyphTypeface(out var gt)
                && string.Equals(Path.GetFullPath(gt.FontUri.LocalPath), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
            Assert.True(GlyphCount("assets/fonts/" + files[i]) > MinGlyphs, files[i]);
        }
    }

    internal static readonly Uri AppXamlUri = new("pack://application:,,,/OpenTURZX;component/App.xaml");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App", "App.xaml")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    internal static string FontResource(string key)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App", "App.xaml")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "src", "OpenTurzx.App", "App.xaml"));
        var m = Regex.Match(xaml, @"<FontFamily\s+x:Key=""" + key + @""">([^<]*)</FontFamily>");
        Assert.True(m.Success, key + " FontFamily resource missing in App.xaml");
        return m.Groups[1].Value.Trim();
    }

    private static int GlyphCount(string resourceName)
    {
        var asm = Assembly.Load("OpenTURZX");
        using var res = asm.GetManifestResourceStream("OpenTURZX.g.resources");
        Assert.NotNull(res);
        using var reader = new ResourceReader(res!);
        byte[]? bytes = null;
        foreach (System.Collections.DictionaryEntry e in reader)
        {
            if (string.Equals((string)e.Key, resourceName, StringComparison.OrdinalIgnoreCase))
            {
                using var s = (Stream)e.Value!;
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                bytes = ms.ToArray();
            }
        }
        Assert.NotNull(bytes);
        var dir = Path.Combine(Path.GetTempPath(), "owm-font-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Path.GetFileName(resourceName));
        File.WriteAllBytes(tmp, bytes!);
        try { return OnSta(() => new GlyphTypeface(new Uri(tmp)).CharacterToGlyphMap.Count); }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private static T OnSta<T>(Func<T> body)
    {
        T result = default!;
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new System.Threading.Thread(() =>
        {
            OpenTurzx.App.Tests.Views.OffscreenGuard.Install();
            try { result = body(); }
            catch (Exception ex) { error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex); }
            finally { OpenTurzx.App.Tests.Views.OffscreenGuard.Uninstall(); }
        });
        thread.SetApartmentState(System.Threading.ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
        return result;
    }
}
