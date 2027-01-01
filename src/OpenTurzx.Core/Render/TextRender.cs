// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using OpenTurzx.Core.Fonts;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Render;

// S03 sec 2.4 label, sec 2.5 font, sec 3.4 fonts (S03 T40).
// Font catalog and text rasterizer are injected (same pattern as IImageDecoder).
public interface IFontCatalog
{
    bool IsInstalled(string family);

    // Loads a ttf/otf asset; out family = the family name the asset declares.
    bool TryLoadAsset(string assetName, byte[] bytes, out string family);
}

// A rasterizer that also knows the fonts: theme families and fallbacks are resolved against it.
public interface IThemeFontSource : IFontCatalog
{
    // Changes when a font was added: cached resolutions are dropped.
    int FontsVersion { get; }

    void Warn(OpenThemeWarning w) => System.Diagnostics.Trace.TraceWarning(w.Code + ": " + w.Message);
}

// Draws one text line into a BGRA buffer; null when nothing can be drawn.
public interface ITextRasterizer
{
    Bgra32Image? Draw(string text, string family, double sizePx, uint argb);

    // Legacy implementers ignore bold.
    Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold) => Draw(text, family, sizePx, argb);

    // Anchored draw: layer OriginX/OriginY carry the offset from the text anchor. null = not supported, caller uses Draw.
    Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) => null;
}

// S03 sec 3.4 anchored text seam (T853): anchors the layer via the rasterizer's own metrics.
internal static class TextLayout
{
    public static (Bgra32Image? Layer, int X, int Y) Place(
        ITextRasterizer rasterizer,
        string text,
        OpenFont font,
        uint argb,
        int x,
        int y,
        int width,
        IReadOnlyDictionary<string, byte[]>? assets = null)
    {
        string family = FontResolver.FamilyFor(rasterizer, font, assets);
        Bgra32Image? img = rasterizer.DrawAnchored(text, family, font.Size, argb, font.Bold, font.Align);
        if (img is not null)
        {
            int pad = Math.Abs(RenderGeometry.TextInset(font.Align, font.Size));
            int anchor = font.Align switch
            {
                "center" => width > 0 ? x + width / 2 : x,
                "right" => width > 0 ? x + width + pad : x,
                _ => width > 0 ? x - pad : x,
            };
            return (img, anchor + img.OriginX, y + img.OriginY);
        }

        img = rasterizer.Draw(text, family, font.Size, argb, font.Bold);
        if (img is null) return (null, 0, 0);
        int ox = RenderGeometry.TextOriginX(font.Align, x, width, img.Width, font.Size);
        return (img, ox, y + img.OriginY);
    }
}

// sec 3.4 resolution: fontAsset (if it loads), family, each fallback entry, then app default "Segoe UI".
public static class FontResolver
{
    public const string AppDefaultFamily = "Segoe UI";

    private static readonly IReadOnlyDictionary<string, byte[]> NoAssets = new Dictionary<string, byte[]>();
    private static readonly ConditionalWeakTable<IThemeFontSource, SourceCache> Caches = new();
    private static readonly ConditionalWeakTable<byte[], StrongBox<long>> AssetIds = new();
    private static long _lastAssetId;

    // Identity of one asset byte array (starts at 1): the same name in another theme is another font.
    internal static long AssetId(byte[] bytes) =>
        AssetIds.GetValue(bytes, _ => new StrongBox<long>(Interlocked.Increment(ref _lastAssetId))).Value;

    private sealed class SourceCache
    {
        public Dictionary<string, string> Families { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Warned { get; } = new(StringComparer.Ordinal);
        public int Version { get; set; }

        // null = load failed. Kept on FontsVersion changes: a successful load changes the version itself.
        public Dictionary<(long Id, string Name), string?> LoadedAssets { get; } = new();
    }

    // The family to draw and measure. Resolved once per source and font, one warning per missing font.
    // A rasterizer that knows no fonts gets the theme family as it is.
    internal static string FamilyFor(
        ITextRasterizer rasterizer,
        OpenFont font,
        IReadOnlyDictionary<string, byte[]>? assets = null)
    {
        if (rasterizer is not IThemeFontSource source) return font.Family;
        string baseKey = font.Family + '\u001f' + string.Join('\u001f', font.Fallback ?? Array.Empty<string>());
        SourceCache cache = Caches.GetOrCreateValue(source);
        lock (cache)
        {
            if (cache.Version != source.FontsVersion)
            {
                cache.Families.Clear();
                cache.Version = source.FontsVersion;
            }
            string key = baseKey;
            string? assetKey = null;
            if (assets is not null && !string.IsNullOrEmpty(font.FontAsset))
            {
                string name = font.FontAsset;
                long id = 0;
                if (assets.TryGetValue(name, out byte[]? bytes))
                {
                    id = AssetId(bytes);
                    if (!cache.LoadedAssets.TryGetValue((id, name), out string? loaded))
                    {
                        loaded = source.TryLoadAsset(name, bytes, out string declared) ? declared : null;
                        cache.LoadedAssets[(id, name)] = loaded;
                    }
                    if (loaded is not null) return loaded;
                }
                assetKey = "\u001e" + id + "\u001e" + name;
                key = baseKey + assetKey;
            }
            if (cache.Families.TryGetValue(key, out string? family)) return family;
            family = Resolve(font, source, NoAssets, out IReadOnlyList<OpenThemeWarning> warnings);
            foreach (OpenThemeWarning w in warnings)
            {
                // Without theme assets an asset warning would be wrong, so it needs an assetKey.
                if (w.Message.StartsWith("no requested font", StringComparison.Ordinal))
                {
                    if (cache.Warned.Add(baseKey)) source.Warn(w);
                }
                else if (assetKey is not null && cache.Warned.Add(assetKey))
                {
                    source.Warn(w);
                }
            }
            cache.Families[key] = family;
            return family;
        }
    }

    public static string Resolve(
        OpenFont font,
        IFontCatalog catalog,
        IReadOnlyDictionary<string, byte[]> assets,
        out IReadOnlyList<OpenThemeWarning> warnings)
    {
        ArgumentNullException.ThrowIfNull(font);
        var list = new List<OpenThemeWarning>();
        warnings = list;
        bool assetFailed = false;
        if (!string.IsNullOrEmpty(font.FontAsset))
        {
            if (assets.TryGetValue(font.FontAsset, out byte[]? bytes) && catalog.TryLoadAsset(font.FontAsset, bytes, out string loaded))
            {
                return loaded;
            }
            assetFailed = true;
        }
        string? found = null;
        if (!string.IsNullOrEmpty(font.Family) && catalog.IsInstalled(font.Family)) found = font.Family;
        if (found is null
            && !string.IsNullOrEmpty(font.Family)
            && OpenTurzx.Core.Fonts.FontLookAlikes.Find(font.Family) is { IsStatic: true, Substitute: { } s }
            && catalog.IsInstalled(s))
        {
            found = s;
        }
        if (found is null && font.Fallback is not null)
        {
            foreach (string f in font.Fallback)
            {
                if (catalog.IsInstalled(f)) { found = f; break; }
            }
        }
        if (found is null)
        {
            list.Add(new OpenThemeWarning("W-FONT", "no requested font available; using " + AppDefaultFamily));
            return AppDefaultFamily;
        }
        if (assetFailed) list.Add(new OpenThemeWarning("W-FONT", "fontAsset could not be loaded: " + font.FontAsset));
        return found;
    }
}
