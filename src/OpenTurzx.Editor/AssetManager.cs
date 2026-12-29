// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Text;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.Editor;

public enum AssetImportStatus { Added, Reused, Refused }

public sealed record AssetImportResult(AssetImportStatus Status, string? AssetName, string? Notice, string? Error);

// E21/E31 asset manager (S11 2.9). Image decode and font load are injectable seams; limits are checked from headers first.
public sealed class AssetManager(EditorDocument document, IImageDecoder? decoder = null, IFontCatalog? fonts = null)
{
    public EditorDocument Document => document;

    // Validates by content (PNG/JPEG size limits, font load, MP4), dedups by SHA-256; import is one command.
    public AssetImportResult Import(string fileName, byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > OpenThemeZipGuard.MaxEntryBytes)
        {
            return Refuse("file is empty or too large");
        }
        string? ext = Detect(bytes);
        if (ext is null)
        {
            return Refuse("unsupported or unreadable file type");
        }
        string hash = AssetRefs.Sha256(bytes);
        foreach (KeyValuePair<string, byte[]> kv in document.Model.Assets)
        {
            if (kv.Value.Length == bytes.Length && AssetRefs.Sha256(kv.Value) == hash)
            {
                return new AssetImportResult(AssetImportStatus.Reused, kv.Key,
                    "Identical content already imported; reusing " + kv.Key, null);
            }
        }
        try
        {
            if (ext is "png" or "jpg")
            {
                using var ms = new MemoryStream(bytes);
                OpenThemeZipGuard.CheckImage(ms, fileName);
                decoder?.Decode(fileName, bytes);
            }
            else if (ext is "ttf" or "otf")
            {
                string name0 = "assets/" + hash[..16] + "." + ext;
                if (fonts is not null && !fonts.TryLoadAsset(name0, bytes, out _))
                {
                    return Refuse("font could not be loaded");
                }
            }
        }
        catch (OpenThemeLoadException ex)
        {
            return Refuse(ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Refuse("image could not be decoded: " + ex.Message);
        }
        string name = "assets/" + hash[..16] + "." + ext;
        for (int n = 1; document.Model.Assets.ContainsKey(name); n++)
        {
            name = $"assets/{hash[..16]}-{n}.{ext}";
        }
        document.Execute(new AddAssetCommand(name, bytes));
        return new AssetImportResult(AssetImportStatus.Added, name, null, null);
    }

    // Elements referencing the asset (ids).
    public IReadOnlyList<string> UsedBy(string assetName) =>
        document.Elements.Where(e => AssetRefs.Of(e).Any(r => r.Path == assetName)).Select(e => e.Id).ToList();

    public bool CanRemove(string assetName) =>
        document.Model.Assets.ContainsKey(assetName) && Unused(assetName);

    public bool Remove(string assetName)
    {
        if (!CanRemove(assetName))
        {
            return false;
        }
        document.Execute(new RemoveAssetsCommand(new[] { assetName }));
        return true;
    }

    // Removes every unused asset as one command; returns the number removed.
    public int RemoveUnused()
    {
        string[] unused = document.Model.Assets.Keys.Where(Unused).ToArray();
        if (unused.Length == 0)
        {
            return 0;
        }
        document.Execute(new RemoveAssetsCommand(unused));
        return unused.Length;
    }

    private bool Unused(string name) => UsedBy(name).Count == 0 && document.Model.Preview != name;

    private static AssetImportResult Refuse(string error) => new(AssetImportStatus.Refused, null, null, error);

    // Type by content, not extension.
    private static string? Detect(byte[] b)
    {
        if (b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A)
        {
            return "png";
        }
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        {
            return "jpg";
        }
        if (b.Length >= 12 && Encoding.ASCII.GetString(b, 4, 4) == "ftyp")
        {
            return "mp4";
        }
        if (b.Length >= 12)
        {
            string tag = Encoding.ASCII.GetString(b, 0, 4);
            int tables = (b[4] << 8) | b[5];
            if (tag == "OTTO" && tables is > 0 and < 64)
            {
                return "otf";
            }
            if ((tag == "\0\u0001\0\0" || tag == "true") && tables is > 0 and < 64)
            {
                return "ttf";
            }
        }
        return null;
    }
}
