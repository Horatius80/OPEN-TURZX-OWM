// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Formats.Nrbf;

namespace OpenTurzx.Core.Turtheme;

/// <summary>Parsed .turtheme root object (spec S04 sec 3, class Theme).</summary>
/// <param name="Name">Serialized member "name".</param>
/// <param name="Width">Serialized member "width".</param>
/// <param name="Height">Serialized member "height".</param>
/// <param name="IsLandscape">Serialized member "isLanscape" (sic).</param>
/// <param name="FrameRate">Serialized member "FrameRate".</param>
/// <param name="Items">Serialized member "GraphList" (items of the collection).</param>
public sealed record TurthemeTheme(
    string? Name,
    int Width,
    int Height,
    bool IsLandscape,
    int FrameRate,
    IReadOnlyList<TurthemeItem> Items)
{
    // Stubs (RED): the reader/writer do not fill these yet. Defaults follow spec S04 sec 5.
    /// <summary>Version of the source file (assembly version of the root type, e.g. "4.1.1.2"); null for models built in memory.</summary>
    public string? SourceVersion { get; init; }
    /// <summary>Serialized member "IsChanged" (3.1.1.0 only; absent = false).</summary>
    public bool IsChanged { get; init; }
    /// <summary>Serialized member "setColor".</summary>
    public bool SetColor { get; init; }
    /// <summary>Serialized member "frontColor" (System.Drawing.Color, all-zero when absent).</summary>
    public TurthemeColor FrontColor { get; init; }
    /// <summary>Serialized member "backColor" (System.Drawing.Color, all-zero when absent).</summary>
    public TurthemeColor BackColor { get; init; }
    /// <summary>Serialized member "isVisualTheme".</summary>
    public bool IsVisualTheme { get; init; }
    /// <summary>Serialized member "isTempTheme".</summary>
    public bool IsTempTheme { get; init; }
    /// <summary>Serialized member "isAidaTheme".</summary>
    public bool IsAidaTheme { get; init; }
    /// <summary>Serialized member "isAidaTransparent".</summary>
    public bool IsAidaTransparent { get; init; }
    /// <summary>Serialized member "aidaLoadMark".</summary>
    public string? AidaLoadMark { get; init; }
    /// <summary>Serialized member "reload".</summary>
    public bool Reload { get; init; }
    /// <summary>Serialized member "themePath".</summary>
    public string? ThemePath { get; init; }
    /// <summary>Serialized member "themePic" (System.Drawing.Bitmap Data bytes; null when absent).</summary>
    public byte[]? ThemePic { get; init; }
    /// <summary>Serialized member "videoPath".</summary>
    public string? VideoPath { get; init; }
    /// <summary>Serialized member "o_videoPath".</summary>
    public string? OVideoPath { get; init; }
    /// <summary>Serialized member "videoTargetPath".</summary>
    public string? VideoTargetPath { get; init; }
    /// <summary>Serialized member "videoName".</summary>
    public string? VideoName { get; init; }
}

/// <summary>Reader for .turtheme files (bare NRBF stream, spec S04).</summary>
public static class TurthemeReader
{
    private const long MaxByteArray = 64L * 1024 * 1024;
    private const long MaxTotalBytes = 256L * 1024 * 1024;

    public static TurthemeTheme Read(Stream s)
    {
        ArgumentNullException.ThrowIfNull(s);

        SerializationRecord root;
        try
        {
            // NrbfDecoder stops at MessageEnd, so trailing bytes are ignored (spec S04 sec 1; explicit test T08).
            root = NrbfDecoder.Decode(s, new PayloadOptions(), leaveOpen: true);
            if (root is not ClassRecord rc)
                throw new InvalidDataException("Root record is not a class record.");
            CheckGraph(rc);
            return Map(rc);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidDataException("Invalid .turtheme stream: " + ex.Message, ex);
        }
    }

    private static void CheckGraph(ClassRecord rootRecord)
    {
        var seen = new HashSet<SerializationRecord>(ReferenceEqualityComparer.Instance);
        long primitiveBytes = 0;
        var stack = new Stack<(SerializationRecord Rec, int Depth)>();
        stack.Push((rootRecord, 0));
        while (stack.Count > 0)
        {
            (SerializationRecord rec, int depth) = stack.Pop();
            if (!seen.Add(rec)) continue;
            if (depth > TurthemeAllowlist.MaxDepth || seen.Count > TurthemeAllowlist.MaxRecords)
                throw new InvalidDataException("Nesting or record count limit exceeded.");
            if (rec is ClassRecord c)
            {
                TurthemeAllowlist.CheckTypeName(c.TypeName);
                foreach (string name in c.MemberNames)
                    if (c.GetRawValue(name) is SerializationRecord child)
                        stack.Push((child, depth + 1));
            }
            else if (rec is ArrayRecord arr)
            {
                TurthemeAllowlist.CheckTypeName(arr.TypeName);
                if (arr.Lengths.Length != 1)
                    throw new InvalidDataException("Array too large.");
                if (arr is SZArrayRecord<byte>)
                {
                    long len = arr.Lengths[0];
                    primitiveBytes += len;
                    if (len > MaxByteArray || primitiveBytes > MaxTotalBytes)
                        throw new InvalidDataException("Array too large.");
                }
                else if (arr.Lengths[0] > 1_000_000)
                    throw new InvalidDataException("Array too large.");
                if (arr is SZArrayRecord<SerializationRecord> objs)
                    foreach (SerializationRecord? el in objs.GetArray())
                        if (el is not null) stack.Push((el, depth + 1));
            }
        }
    }

    private static TurthemeTheme Map(ClassRecord theme)
    {
        // TODO(S04 T0x): version/shape detection (IsChanged, 3.1.1.0 vs 4.1.1.2) and type-name allowlist.
        var basic = new TurthemeTheme(
            Name: theme.GetString(Field("name")),
            Width: theme.GetInt32(Field("width")),
            Height: theme.GetInt32(Field("height")),
            IsLandscape: theme.GetBoolean(Field("isLanscape")),
            FrameRate: theme.HasMember(Field("FrameRate")) ? theme.GetInt32(Field("FrameRate")) : 0,
            Items: TurthemeItemMapper.MapGraphList(theme));
        TurthemeTheme full = TurthemeItemMapper.WithThemeMembers(basic, theme);
        string? ver = theme.TypeName.AssemblyName?.Version?.ToString();
        return ver is null ? full : full with { SourceVersion = ver };
    }

    private static string Field(string prop) => "<" + prop + ">k__BackingField";
}
