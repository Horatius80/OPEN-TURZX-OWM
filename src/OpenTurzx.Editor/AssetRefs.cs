// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Security.Cryptography;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

// Asset references of an element (S03 sec 2.4/2.5 asset paths) plus content hashing, shared by clipboard and asset manager.
internal static class AssetRefs
{
    public static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static IEnumerable<(string Path, Action<string> Set)> Of(OpenElement element)
    {
        switch (element)
        {
            case OpenImageElement i when !string.IsNullOrEmpty(i.Source):
                yield return (i.Source, v => i.Source = v);
                break;
            case OpenHandElement h when !string.IsNullOrEmpty(h.Source):
                yield return (h.Source, v => h.Source = v);
                break;
            case OpenNeedleElement n when !string.IsNullOrEmpty(n.Source):
                yield return (n.Source, v => n.Source = v);
                break;
            case OpenVideoElement vd:
                if (!string.IsNullOrEmpty(vd.Source))
                {
                    yield return (vd.Source, v => vd.Source = v);
                }
                if (!string.IsNullOrEmpty(vd.Still))
                {
                    yield return (vd.Still, v => vd.Still = v);
                }
                break;
            case OpenLabelElement l:
                foreach (var r in FontRef(l.Font)) { yield return r; }
                break;
            case OpenDateTimeElement t:
                foreach (var r in FontRef(t.Font)) { yield return r; }
                break;
            case OpenWeatherElement w:
                foreach (var r in FontRef(w.Font)) { yield return r; }
                break;
        }
    }

    private static IEnumerable<(string Path, Action<string> Set)> FontRef(OpenFont f)
    {
        if (!string.IsNullOrEmpty(f.FontAsset))
        {
            yield return (f.FontAsset, v => f.FontAsset = v);
        }
    }
}
