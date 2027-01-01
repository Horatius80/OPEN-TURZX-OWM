// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;

namespace OpenTurzx.Core.Conversion;

// S05 sec 2.1-2.5 and 3.3 for the theme root and the label / datetime / weather elements.
// Other element kinds are not mapped yet: they are dropped with a loss entry.

/// <summary>Shared helpers: colours (sec 2.1), legacy JSON access (sec 3.3), legacy bar scale (S06 sec 2.3).</summary>
internal static class MapUtil
{
    public static readonly TurthemeColor Zero = new(null, 0, 0, 0);

    public static bool IsUnset(TurthemeColor c) => c.Value == 0 && c.State == 0;

    public static string ColorToOpen(TurthemeColor c, string unsetDefault, bool dropAlpha = false)
    {
        if (!TryResolve(c, out uint argb, out bool unknown))
        {
            if (unknown) ConvertContext.Current?.Warn("W-COLOR-UNKNOWN", "unknown or system colour, default used");
            return unsetDefault;
        }
        uint a = argb >> 24;
        string rgb = (argb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);
        return a == 0xFF || dropAlpha ? "#" + rgb : "#" + a.ToString("X2", CultureInfo.InvariantCulture) + rgb;
    }

    /// <summary>S04 sec 3 KC1-6: ARGB (state bit 2) > known id (bit 1) > name (bit 8) > legacy value > unset.</summary>
    private static bool TryResolve(TurthemeColor c, out uint argb, out bool unknown)
    {
        argb = 0; unknown = false;
        if ((c.State & 2) != 0) { argb = unchecked((uint)c.Value); return true; }
        if ((c.State & 1) != 0)
        {
            if (c.KnownColor == 27) return true;
            if (c.KnownColor > 26 && Enum.IsDefined(typeof(System.Drawing.KnownColor), (int)c.KnownColor))
            {
                var k = System.Drawing.Color.FromKnownColor((System.Drawing.KnownColor)c.KnownColor);
                if (!k.IsSystemColor) { argb = unchecked((uint)k.ToArgb()); return true; }
            }
            unknown = true; return false;
        }
        if ((c.State & 8) != 0)
        {
            var k = System.Drawing.Color.FromName(c.Name ?? "");
            if (k.IsKnownColor && !k.IsSystemColor) { argb = unchecked((uint)k.ToArgb()); return true; }
            unknown = true; return false;
        }
        if (IsUnset(c)) return false;
        argb = unchecked((uint)c.Value);
        return true;
    }

    public static uint ParseArgb(string s)
    {
        string h = s.StartsWith('#') ? s[1..] : s;
        uint v = uint.Parse(h, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return h.Length <= 6 ? 0xFF000000u | v : v;
    }

    public static TurthemeColor OpenToColor(string s) => new(null, ParseArgb(s), 0, 2);

    public static JsonObject ColorJson(TurthemeColor c) => new()
    {
        ["name"] = c.Name,
        ["value"] = c.Value,
        ["knownColor"] = (int)c.KnownColor,
        ["state"] = (int)c.State,
    };

    public static TurthemeColor? ColorFrom(JsonElement? e)
    {
        if (e is not JsonElement o || o.ValueKind != JsonValueKind.Object) return null;
        string? name = o.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
        long value = o.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
        short kc = o.TryGetProperty("knownColor", out var k) && k.ValueKind == JsonValueKind.Number ? k.GetInt16() : (short)0;
        short st = o.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt16() : (short)0;
        return new TurthemeColor(name, value, kc, st);
    }

    /// <summary>Raw runtime DataQueue from the legacy mdata (sec 3.3), restored only while the DataName is unchanged; else empty.</summary>
    public static List<string> QueueBack(JsonElement? mdata, string? dataName)
    {
        var q = new List<string>();
        if (Get(mdata, "DataName") is JsonElement rk && Str(rk) == dataName
            && Get(mdata, "DataQueue") is JsonElement rq && rq.ValueKind == JsonValueKind.Array)
            foreach (JsonElement e in rq.EnumerateArray())
                if (e.ValueKind == JsonValueKind.String) q.Add(e.GetString()!);
        return q;
    }

    /// <summary>Rule "open value wins" (sec 3.3): reuse the raw legacy struct only if it maps to the open colour.</summary>
    public static TurthemeColor ColorBack(string open, JsonElement? rawStruct, string unsetDefault)
    {
        TurthemeColor? raw = ColorFrom(rawStruct);
        if (raw is TurthemeColor r)
        {
            var prev = ConvertContext.Current;
            ConvertContext.Current = null;
            try { if (ColorToOpen(r, unsetDefault) == open) return r; }
            finally { ConvertContext.Current = prev; }
        }
        return OpenToColor(open);
    }

    public static JsonElement ToElement(JsonNode node) => JsonSerializer.SerializeToElement(node);

    public static JsonElement? Get(JsonElement? e, params string[] path)
    {
        JsonElement? cur = e;
        foreach (string p in path)
        {
            if (cur is not JsonElement c || c.ValueKind != JsonValueKind.Object || !c.TryGetProperty(p, out var next)) return null;
            cur = next;
        }
        return cur;
    }

    public static string? Str(JsonElement? e) => e is JsonElement x && x.ValueKind == JsonValueKind.String ? x.GetString() : null;
    public static bool? Bool(JsonElement? e) => e is JsonElement x && x.ValueKind is JsonValueKind.True or JsonValueKind.False ? x.GetBoolean() : null;
    public static int? Int(JsonElement? e) => e is JsonElement x && x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out int i) ? i : null;
    public static double? Dbl(JsonElement? e) => e is JsonElement x && x.ValueKind == JsonValueKind.Number ? x.GetDouble() : null;

    public static string HexName(byte[] data)
    {
        byte[] hash = SHA256.HashData(data);
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant();
    }

    // DATE/TIME/DAY SubName <-> datetime pattern. A null Sub is that key's default; export takes the first match.
    public static readonly (string Key, string? Sub, string Pattern)[] DateTimeSubs =
    {
        ("DATE", null, "yyyy-MM-dd"), ("DATE", "Y", "yyyy"), ("DATE", "M", "MM"), ("DATE", "D", "dd"),
        ("DATE", "M_en", "MMM"), ("DATE", "M_cn", "MMM"), ("DATE", "M_loc", "MMMM"),
        ("DATE", "D.M.Y", "dd.MM.yyyy"), ("DATE", "D. M. Y", "d. M. yyyy"), ("DATE", "D/M/Y", "dd/MM/yyyy"),
        ("DATE", "Y.M.D", "yyyy.MM.dd"), ("DATE", "D.M.", "dd.MM."),
        ("TIME", null, "HH:mm:ss"), ("TIME", "h:m", "HH:mm"), ("TIME", "h:m_ap", "hh:mm tt"),
        ("TIME", "h:m:s_ap", "hh:mm:ss tt"), ("TIME", "h_12", "hh"), ("TIME", "h_24", "HH"),
        ("TIME", "m", "mm"), ("TIME", "s", "ss"),
        ("DAY", "Day_en", "ddd"), ("DAY", "Day_cn", "ddd"), ("DAY", "Day_loc", "dddd"),
    };

    public static string DateTimePattern(string key, string? sub)
    {
        foreach ((string k, string? s, string pattern) in DateTimeSubs)
            if (k == key && s == sub) return pattern;
        return key == "DATE" ? "yyyy-MM-dd" : key == "TIME" ? "HH:mm:ss" : "ddd";
    }

    // S06 sec 2.3 legacyScaleMax: value at which the original bar is full.
    private static readonly HashSet<string> KnownKeys = new(StringComparer.Ordinal)
    {
        "CPULOAD", "CPUTEMP", "CPUCLOCK", "CPUCLOCK_G", "CPUPWR", "CPUFAN", "CPUVOLTAGE", "CPUMODEL",
        "GPULOAD", "GPUTEMP", "GPUCLOCK", "GPUCLOCK_G", "GPUPWR", "GPUFAN", "GPUVOLTAGE", "GPUMODEL",
        "GPURAM", "GPURAMLOAD", "GPUVALIDRAM", "FPS", "RAM", "RAM_GB", "RAMLOAD", "RAMTOTAL", "RAMTOTAL_GB",
        "RAMVALID", "RAMVALID_GB", "RAMMODEL", "DRVLOAD", "HDDUSED", "HDDTEMP", "UPSPEED", "DOWNDSPEED",
        "CASEFAN1", "CASEFAN2", "WATERPUMP", "DATE", "TIME", "DAY",
    };

    public static double LegacyScaleMax(string key, string? sub, bool fahrenheit, out bool known)
    {
        known = KnownKeys.Contains(key);
        return OpenTurzx.Core.Telemetry.TelemetryCatalogue.GetLegacyScaleMax(key, sub, fahrenheit);
    }
}

/// <summary>Font mapping shared by label, datetime and weather (sec 2.4 / 2.5 "Font reverse").</summary>
internal static class FontMapper
{
    private const string AlignLeft = "左", AlignMiddle = "中", AlignRight = "右";
    private static readonly string[] Aligns = { "left", "center", "right" };

    public static OpenFont Default() => new()
    {
        Family = "Segoe UI",
        Fallback = new List<string>(),
        Size = 24,
        Bold = false,
        LetterSpacing = 0,
        Align = "left",
        Color = "#FFFFFF",
    };

    private static bool IsDefault(OpenFont f)
    {
        OpenFont d = Default();
        return f.Family == d.Family && f.Size == d.Size && !f.Bold && f.LetterSpacing == 0 && f.Align == "left"
            && f.Color == d.Color && f.Gradient is null && f.FontAsset is null && f.Fallback.Count == 0;
    }

    public static OpenFont ToOpen(TurthemeItem it, ConvertContext ctx, int index, JsonObject legacy, JsonObject members)
    {
        TurthemeFontConfig? fc = it.FontConfig;
        if (fc is null)
        {
            members["fontConfigNull"] = true;
            return Default();
        }
        int idx = fc.Alignment?.Index ?? 0;
        if (idx < 0 || idx > 2)
        {
            ctx.Warn("W-ALIGN", "alignment index " + idx + " mapped to left", index);
            idx = 0;
        }
        var colors = (JsonObject)(legacy["colors"] ??= new JsonObject());
        colors["color"] = MapUtil.ColorJson(fc.Color);
        colors["GrColor"] = MapUtil.ColorJson(fc.GrColor);
        members["GrDirection"] = fc.GrDirection;
        legacy["fontSize"] = new JsonObject { ["orig"] = fc.Size, ["unitFactor"] = 96.0 / 72.0 };
        legacy["alignName"] = fc.Alignment?.DisplayName;
        legacy["alignIndex"] = fc.Alignment?.Index ?? 0;
        OpenGradient? grad = null;
        if (it.UseGradient && !MapUtil.IsUnset(fc.GrColor))
            grad = new OpenGradient { To = MapUtil.ColorToOpen(fc.GrColor, "#000000"), Direction = fc.GrDirection == 0 ? "vertical" : "horizontal" };
        return new OpenFont
        {
            Family = string.IsNullOrEmpty(fc.Name) ? "Segoe UI" : fc.Name,
            Fallback = new List<string>(),
            Size = (int)Math.Round(fc.Size * 96.0 / 72.0, MidpointRounding.AwayFromZero),
            Bold = fc.IsBold,
            LetterSpacing = double.Parse(fc.Interval.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture),
            Align = Aligns[idx],
            Color = MapUtil.ColorToOpen(fc.Color, "#FFFFFF"),
            Gradient = grad,
        };
    }

    public static (TurthemeFontConfig? Font, bool UseGradient) ToTur(OpenFont f, JsonElement? legacy, ConvertContext ctx, int index)
    {
        if (f.Fallback is { Count: > 0 } || f.FontAsset is not null)
            ctx.Warn("W-LOSS-FONT", "font fallback / fontAsset cannot be stored", index);
        bool useGradient = f.Gradient is not null;
        if (MapUtil.Bool(MapUtil.Get(legacy, "members", "fontConfigNull")) == true && IsDefault(f))
            return (null, false);

        double unit = MapUtil.Dbl(MapUtil.Get(legacy, "fontSize", "unitFactor")) is double u && u > 0 ? u : 1;
        int ai = Array.IndexOf(Aligns, f.Align);
        if (ai < 0) ai = 0;
        string? legacyName = MapUtil.Str(MapUtil.Get(legacy, "alignName"));
        string display = MapUtil.Int(MapUtil.Get(legacy, "alignIndex")) == ai && legacy is not null && MapUtil.Get(legacy, "alignName") is not null
            ? legacyName ?? "" : new[] { AlignLeft, AlignMiddle, AlignRight }[ai];

        TurthemeColor gr;
        int grDir;
        if (f.Gradient is OpenGradient g)
        {
            gr = MapUtil.ColorBack(g.To, MapUtil.Get(legacy, "colors", "GrColor"), "#000000");
            grDir = g.Direction == "horizontal" ? 1 : 0;
        }
        else
        {
            gr = MapUtil.ColorFrom(MapUtil.Get(legacy, "colors", "GrColor")) ?? MapUtil.Zero;
            grDir = MapUtil.Int(MapUtil.Get(legacy, "members", "GrDirection")) ?? 0;
        }
        var fc = new TurthemeFontConfig
        {
            Name = f.Family,
            Size = (int)Math.Round(f.Size / unit, MidpointRounding.AwayFromZero),
            IsBold = f.Bold,
            Interval = (float)f.LetterSpacing,
            Color = MapUtil.ColorBack(f.Color, MapUtil.Get(legacy, "colors", "color"), "#FFFFFF"),
            GrColor = gr,
            GrDirection = grDir,
            Alignment = new TurthemeTextAlignment { Index = ai, DisplayName = display },
        };
        return (fc, useGradient);
    }
}

internal static class TurToOtMapper
{
    public static byte[]? Run(byte[] input, ConvertContext ctx)
    {
        TurthemeTheme tur;
        try
        {
            using var ms = new MemoryStream(input);
            tur = TurthemeReader.Read(ms);
        }
        catch (Exception ex)
        {
            ctx.Fail("E-NOT-TURTHEME", ex.Message);
            return null;
        }
        if (tur.Width < 64 || tur.Width > 4096 || tur.Height < 64 || tur.Height > 4096)
        {
            ctx.Fail("E-CANVAS", $"canvas {tur.Width}x{tur.Height} outside 64..4096");
            return null;
        }

        bool legacyOn = !ctx.Options.NoLegacy;
        ctx.SourceVersion = tur.SourceVersion;
        var themeLegacy = new JsonObject();
        var assets = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);

        // name (sec 2.2)
        string name = string.IsNullOrEmpty(tur.Name) ? "Untitled" : tur.Name;
        if (string.IsNullOrEmpty(tur.Name)) themeLegacy["name"] = tur.Name;
        else if (name.Length > 128)
        {
            ctx.Warn("W-RANGE", "name longer than 128 chars truncated");
            themeLegacy["name"] = tur.Name;
            name = name[..128];
        }
        int fps = tur.FrameRate;
        if (fps > 60)
        {
            ctx.Warn("W-RANGE", "FrameRate above 60 clamped");
            themeLegacy["FrameRate"] = fps;
            fps = 60;
        }
        if (tur.IsLandscape != tur.Height > tur.Width) themeLegacy["isLanscape"] = tur.IsLandscape;

        themeLegacy["frontColor"] = MapUtil.ColorJson(tur.FrontColor);
        themeLegacy["backColor"] = MapUtil.ColorJson(tur.BackColor);
        themeLegacy["setColor"] = tur.SetColor;
        themeLegacy["IsChanged"] = tur.IsChanged;
        themeLegacy["isVisualTheme"] = tur.IsVisualTheme;
        themeLegacy["isTempTheme"] = tur.IsTempTheme;
        themeLegacy["isAidaTheme"] = tur.IsAidaTheme;
        themeLegacy["isAidaTransparent"] = tur.IsAidaTransparent;
        themeLegacy["aidaLoadMark"] = tur.AidaLoadMark;
        themeLegacy["reload"] = tur.Reload;
        themeLegacy["themePath"] = tur.ThemePath;
        themeLegacy["videoPath"] = tur.VideoPath;
        themeLegacy["o_videoPath"] = tur.OVideoPath;
        themeLegacy["videoTargetPath"] = tur.VideoTargetPath;
        themeLegacy["videoName"] = tur.VideoName;

        string? preview = null;
        if (tur.ThemePic is { Length: > 0 } pic)
        {
            preview = AddAsset(pic, assets, ctx);
            if (preview is null && ctx.Errors.Count > 0) return null;
        }

        var elements = new List<OpenElement>();
        int n = 0;
        foreach (TurthemeItem item in tur.Items)
        {
            OpenElement? el = MapItem(item, n, ctx, legacyOn, assets, tur.VideoPath);
            n++;
            if (el is not null) elements.Add(el);
        }
        if (elements.Count > 0 && !elements.Any(x => x.Visible)) ctx.Warn("W-ALL-HIDDEN", "no element is visible");
        ctx.ElementsIn = tur.Items.Count;
        ctx.ElementsOut = elements.Count;
        ctx.AssetsExtracted = assets.Count;
        ctx.AssetsDeduplicated = Math.Max(0, ctx.AssetRefs - assets.Count);
        ctx.AssetBytes = assets.Values.Sum(b => (long)b.Length);
        // ids stay positional (e001...) even when an item was dropped, so index-based diagnostics stay stable.

        var meta = new Dictionary<string, JsonElement>();
        if (legacyOn)
            meta["legacy"] = MapUtil.ToElement(new JsonObject
            {
                ["tool"] = "otconv",
                ["turtheme"] = new JsonObject { ["version"] = tur.SourceVersion },
                ["theme"] = themeLegacy,
            });

        var doc = new OpenThemeDocument
        {
            SchemaVersion = "1.0",
            Name = name,
            Author = "",
            Canvas = new OpenCanvas { Width = tur.Width, Height = tur.Height },
            Background = MapUtil.ColorToOpen(tur.BackColor, "#000000", dropAlpha: true),
            RefreshMs = 1000,
            VideoFrameRate = fps,
            Preview = preview,
            Elements = elements,
            Meta = meta,
            Assets = new Dictionary<string, byte[]>(assets, StringComparer.Ordinal),
        };
        using var outMs = new MemoryStream();
        OpenThemeWriter.Save(doc, outMs);
        return outMs.ToArray();
    }

    /// <summary>sec 4.1: dimensions from PNG IHDR / JPEG SOF only; unreadable header = no limit breach.</summary>
    private static bool WithinLimits(byte[] d, string ext)
    {
        long w = 0, h = 0;
        if (ext == "png")
        {
            if (d.Length < 24) return true;
            w = (uint)((d[16] << 24) | (d[17] << 16) | (d[18] << 8) | d[19]);
            h = (uint)((d[20] << 24) | (d[21] << 16) | (d[22] << 8) | d[23]);
        }
        else
        {
            int i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                byte m = d[i + 1];
                if (m == 0xFF) { i++; continue; }
                if (m is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7)) { i += 2; continue; }
                int len = (d[i + 2] << 8) | d[i + 3];
                if (m is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                {
                    h = (d[i + 5] << 8) | d[i + 6];
                    w = (d[i + 7] << 8) | d[i + 8];
                    break;
                }
                i += 2 + Math.Max(len, 2);
            }
        }
        return w <= 8192 && h <= 8192 && w * h <= 64L * 1024 * 1024;
    }

    private static string? AddAsset(byte[] data, SortedDictionary<string, byte[]> assets, ConvertContext ctx)
    {
        string ext;
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A) ext = "png";
        else if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF) ext = "jpg";
        else
        {
            if (ctx.Options.Lenient) ctx.Warn("W-ASSET-DROPPED", "bitmap is neither PNG nor JPEG, dropped");
            else ctx.Fail("E-ASSET-FORMAT", "bitmap is neither PNG nor JPEG");
            return null;
        }
        if (!WithinLimits(data, ext))
        {
            if (ctx.Options.Lenient) ctx.Warn("W-ASSET-DROPPED", "bitmap exceeds 8192 x 8192 / 64 MP, dropped");
            else ctx.Fail("E-ASSET-LIMIT", "bitmap exceeds 8192 x 8192 / 64 MP");
            return null;
        }
        string path = "assets/" + MapUtil.HexName(data) + "." + ext;
        if (assets.TryGetValue(path, out byte[]? existing) && !existing.AsSpan().SequenceEqual(data))
        {
            ctx.Warn("W-ASSET-COLLISION", "32-digit hash prefix collision");
            path = "assets/" + Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() + "." + ext;
        }
        ctx.AssetRefs++;
        assets[path] = data;
        return path;
    }

    private static OpenElement? MapItem(TurthemeItem item, int n, ConvertContext ctx, bool legacyOn,
        SortedDictionary<string, byte[]> assets, string? themeVideoPath)
    {
        if (item is TurthemeArchBar or TurthemeAnimation or TurthemeStatuBar or TurthemeLine or TurthemeImage)
            return RichMapper.ToOpen(item, n, ctx, legacyOn, assets, themeVideoPath, AddAsset);
        if (item is not TurthemeGraphItem)
        {
            ctx.Warn("W-LOSS-KIND", "item class " + item.GetType().Name + " is not mapped yet", n);
            return null;
        }
        TurthemeMData md = item.MData ?? new TurthemeMData();
        string key = md.DataName ?? "";
        string id = "e" + (n + 1).ToString("D3", CultureInfo.InvariantCulture);

        var legacy = new JsonObject { ["class"] = "GraphItem", ["typeName"] = item.TypeName };
        var members = new JsonObject
        {
            ["hide"] = item.Hide,
            ["enabled"] = item.Enabled,
            ["useGradient"] = item.UseGradient,
            ["revert"] = item.Revert,
            ["fahrenheit"] = item.Fahrenheit,
            ["SubTypeName"] = item.SubTypeName,
        };
        if (string.IsNullOrEmpty(item.DisplayName)) members["_DisplayName"] = item.DisplayName;
        legacy["members"] = members;
        legacy["mdata"] = MDataJson(md, item);

        OpenElement el;
        if (key == "Weather")
        {
            var w = new OpenWeatherElement { Field = "text", Unit = "", Fahrenheit = false, Width = 0 };
            w.Font = FontMapper.ToOpen(item, ctx, n, legacy, members);
            el = Common(w, "weather", id, item);
        }
        else if (key is "DATE" or "TIME" || (key == "DAY" && md.SubName is not ("Num" or "Num_cn")))
        {
            var d = new OpenDateTimeElement
            {
                Pattern = MapUtil.DateTimePattern(key, md.SubName),
                Width = 0,
            };
            d.Font = FontMapper.ToOpen(item, ctx, n, legacy, members);
            el = Common(d, "datetime", id, item);
        }
        else if (item.TypeName == "Text" && key == "StaticText")
        {
            var l = new OpenLabelElement { Text = md.Content ?? md.Value ?? "", Width = 0 };
            l.Font = FontMapper.ToOpen(item, ctx, n, legacy, members);
            el = Common(l, "label", id, item);
        }
        else
        {
            var l = new OpenLabelElement { Text = "", Width = 0 };
            l.Font = FontMapper.ToOpen(item, ctx, n, legacy, members);
            el = Common(l, "label", id, item);
            // no binding is produced for an empty key: remember the raw DataName so the reverse can tell it from static text
            if (string.IsNullOrEmpty(key)) ((JsonObject)legacy["mdata"]!)["DataName"] = md.DataName;
            if (string.IsNullOrEmpty(key))
                ctx.Warn("W-NO-KEY", "data item without DataName gets no binding", n);
            else
            {
                double max = MapUtil.LegacyScaleMax(key, md.SubName, item.Fahrenheit, out bool known);
                if (!known)
                {
                    ctx.Warn("W-SCALE-KEY", "unknown key '" + key + "', max 100", n);
                    max = 100;
                }
                el.Binding = new OpenBinding
                {
                    Key = key,
                    Sub = md.SubName ?? "",
                    Min = 0,
                    Max = max,
                    Invert = false,
                    ShowUnit = md.ShowUnit,
                    Fahrenheit = item.Fahrenheit,
                    History = md.QueueLen > 0 ? md.QueueLen : 0,
                };
            }
        }
        if (legacyOn)
            el.Raw = MapUtil.ToElement(new JsonObject { ["legacy"] = legacy });
        return el;
    }

    private static OpenElement Common(OpenElement e, string kind, string id, TurthemeItem item)
    {
        e.Kind = kind;
        e.Id = id;
        e.Title = item.DisplayName ?? "";
        e.X = item.PosX;
        e.Y = item.PosY;
        e.Visible = !item.Hide;
        e.Rotation = 0;
        e.Alpha = 255;
        e.Binding = null;
        return e;
    }

    internal static JsonObject MDataJson(TurthemeMData md, TurthemeItem item)
    {
        var list = new JsonArray();
        foreach (string s in item.AcceptDataList ?? Array.Empty<string>()) list.Add(s);
        return new JsonObject
        {
            ["content"] = md.Content,
            ["queueLen"] = md.QueueLen,
            ["SubName"] = md.SubName,
            ["Rate"] = md.Rate,
            ["Sanma_Eng_Name"] = md.SanmaEngName,
            ["b_DataName"] = md.BDataName,
            ["DisplayName"] = md.DisplayName,
            ["ValueWithUnit"] = md.ValueWithUnit,
            ["_Value"] = md.Value,
            ["_IsEnabled"] = md.IsEnabled,
            ["AcceptDataList"] = list,
            ["DataName"] = md.DataName,
            ["ShowUnit"] = md.ShowUnit,
            ["DataQueue"] = md.DataQueue is null ? null : new JsonArray(md.DataQueue.Select(q => (JsonNode?)JsonValue.Create(q)).ToArray()),
        };
    }
}

internal static class OtToTurMapper
{
    public static byte[]? Run(byte[] input, ConvertContext ctx)
    {
        string target = ctx.Options.Target;
        if (target != "source" && target != "4.1.1.2" && target != "3.1.1.0")
        {
            ctx.Fail("E-TARGET", "unsupported target version '" + ctx.Options.Target + "'");
            return null;
        }

        OpenThemeDocument ot;
        try
        {
            using var ms = new MemoryStream(input);
            ot = OpenThemeLoader.Load(ms);
        }
        catch (OpenThemeLoadException ex)
        {
            ctx.Fail(ex.Code, ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            ctx.Fail("E-NOT-OTHEME", ex.Message);
            return null;
        }

        JsonElement? legacyRoot = ctx.Options.NoLegacy ? null : ot.Meta.TryGetValue("legacy", out JsonElement lr) ? lr : null;
        JsonElement? theme = MapUtil.Get(legacyRoot, "theme");
        if (target == "source")
        {
            // sec 3.2: source version from legacy; unknown/absent -> default 4.1.1.2; older shapes fall back to 3.1.1.0 (sec 5).
            string? sv = MapUtil.Str(MapUtil.Get(legacyRoot, "turtheme", "version"));
            if (sv is "4.1.1.2" or "3.1.1.0") target = sv;
            else if (sv is "1.1.0.0" or "1.1.1.0")
            {
                target = "3.1.1.0";
                ctx.Warn("W-TARGET-FALLBACK", "source version " + sv + " written as 3.1.1.0");
            }
            else target = "4.1.1.2";
        }

        if (ot.RefreshMs != 1000) ctx.Warn("W-LOSS-REFRESH", "refreshMs " + ot.RefreshMs + " has no tur field");
        if (!string.IsNullOrEmpty(ot.Author)) ctx.Warn("W-LOSS-AUTHOR", "author has no tur field");
        string[] otherMeta = ot.Meta.Keys.Where(k => k != "legacy").OrderBy(k => k, StringComparer.Ordinal).ToArray();
        if (otherMeta.Length > 0) ctx.Warn("W-LOSS-META", "meta keys dropped: " + string.Join(", ", otherMeta));
        if (ot.Layers.Count > 0) ctx.Warn("W-LOSS-LAYERS", "layers have no tur equivalent and were flattened");
        if (ot.Raw.ValueKind == JsonValueKind.Object)
        {
            // S03 sec 2 root properties; anything else is an unknown property (sec 2.6)
            string[] unknown = ot.Raw.EnumerateObject().Select(pr => pr.Name)
                .Where(k => k is not ("schemaVersion" or "name" or "author" or "canvas" or "background" or "refreshMs"
                    or "videoFrameRate" or "preview" or "layers" or "elements" or "meta"))
                .OrderBy(k => k, StringComparer.Ordinal).ToArray();
            if (unknown.Length > 0) ctx.Warn("W-LOSS-UNKNOWN", "unknown root properties dropped: " + string.Join(", ", unknown));
        }

        // name / frame rate: reuse the raw legacy value only if it still maps to the open value
        string? name = ot.Name;
        if (theme is not null && MapUtil.Get(theme, "name") is JsonElement ln)
        {
            string? raw = MapUtil.Str(ln);
            string fwd = string.IsNullOrEmpty(raw) ? "Untitled" : raw.Length > 128 ? raw[..128] : raw;
            if (fwd == ot.Name) name = raw;
        }
        int fps = ot.VideoFrameRate;
        if (MapUtil.Int(MapUtil.Get(theme, "FrameRate")) is int rawFps && rawFps > 60 && fps == 60) fps = rawFps;

        byte[]? themePic = null;
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        if (ot.Preview is not null)
        {
            referenced.Add(ot.Preview);
            if (ot.Assets.TryGetValue(ot.Preview, out byte[]? pb)) themePic = pb;
        }

        var items = new List<TurthemeItem>();
        int n = 0;
        foreach (OpenElement el in ot.Elements)
        {
            TurthemeItem? it = MapElement(el, n, ctx, new RevState(ot.Assets, referenced, target));
            n++;
            if (it is not null) items.Add(it);
        }
        ctx.ElementsIn = ot.Elements.Count;
        ctx.ElementsOut = items.Count;
        ctx.AssetsExtracted = referenced.Count;
        ctx.AssetBytes = ot.Assets.Where(kv => referenced.Contains(kv.Key)).Sum(kv => (long)kv.Value.Length);

        string[] unused = ot.Assets.Keys.Where(k => !referenced.Contains(k)).ToArray();
        if (unused.Length > 0)
            ctx.Warn("W-LOSS-ASSET", unused.Length + " asset(s) not exported: " + string.Join(", ", unused));

        bool Flag(string k) => MapUtil.Bool(MapUtil.Get(theme, k)) ?? false;
        string? S(string k) => MapUtil.Str(MapUtil.Get(theme, k));
        // sec 2.2: a stored flag that disagreed with the derived orientation is recorded in legacy (so derived = !flag at import);
        // it is reused only while the canvas orientation is still the one of the import.
        bool derivedLandscape = ot.Canvas.Height > ot.Canvas.Width;
        if (MapUtil.Bool(MapUtil.Get(theme, "isLanscape")) is bool rawLand && rawLand != derivedLandscape) derivedLandscape = rawLand;
        var tur = new TurthemeTheme(name, ot.Canvas.Width, ot.Canvas.Height, derivedLandscape, fps, items)
        {
            IsChanged = Flag("IsChanged"),
            SetColor = Flag("setColor"),
            FrontColor = MapUtil.ColorFrom(MapUtil.Get(theme, "frontColor")) ?? MapUtil.Zero,
            BackColor = MapUtil.ColorBack(ot.Background, MapUtil.Get(theme, "backColor"), "#000000"),
            IsVisualTheme = Flag("isVisualTheme"),
            IsTempTheme = Flag("isTempTheme"),
            IsAidaTheme = Flag("isAidaTheme"),
            IsAidaTransparent = Flag("isAidaTransparent"),
            AidaLoadMark = S("aidaLoadMark"),
            Reload = Flag("reload"),
            ThemePath = S("themePath"),
            ThemePic = themePic,
            VideoPath = S("videoPath"),
            OVideoPath = S("o_videoPath"),
            VideoTargetPath = S("videoTargetPath"),
            VideoName = S("videoName"),
        };
        using var outMs = new MemoryStream();
        TurthemeWriter.Write(tur, outMs, target);
        return outMs.ToArray();
    }

    private static TurthemeItem? MapElement(OpenElement el, int n, ConvertContext ctx, RevState st)
    {
        JsonElement? legacy = ctx.Options.NoLegacy ? null : MapUtil.Get(el.Raw.ValueKind == JsonValueKind.Object ? el.Raw : null, "legacy");
        if (el is OpenImageElement or OpenVideoElement or OpenRingElement or OpenBarElement or OpenChartElement)
            return RichMapper.ToTur(el, n, ctx, legacy, st);

        switch (el)
        {
            case OpenHandElement he:
                st.Asset(he.Source);
                ctx.Warn("W-LOSS-HAND", "hand element '" + el.Id + "' is not exportable", n);
                return null;
            case OpenNeedleElement:
                ctx.Warn("W-LOSS-NEEDLE", "needle gauge element '" + el.Id + "' is not supported by .turtheme", n);
                return null;
            case OpenLabelElement or OpenDateTimeElement or OpenWeatherElement:
                break;
            default:
                ctx.Warn("W-LOSS-KIND", "element kind '" + el.Kind + "' is not mapped yet", n);
                return null;
        }

        if (el is OpenWeatherElement we)
        {
            if (we.DisplayMode is "forecast3Row" or "forecast3Col" or "moonIcon" or "moonText" or "moonBoth")
            {
                ctx.Warn("W-LOSS-WEATHER-MODE", "weather displayMode '" + we.DisplayMode + "' dropped with its element '" + el.Id + "'", n);
                return null;
            }
            if (we.Field != "text")
            {
                ctx.Warn("W-LOSS-WEATHER-FIELD", "weather field '" + we.Field + "' dropped with its element '" + el.Id + "'", n);
                return null;
            }
        }

        if (el.Rotation != 0) ctx.Warn("W-LOSS-ROTATION", "rotation dropped", n);
        if (el.Alpha != 255) ctx.Warn("W-LOSS-ALPHA", "element alpha dropped", n);

        JsonElement? mdata = MapUtil.Get(legacy, "mdata");
        JsonElement? members = MapUtil.Get(legacy, "members");

        OpenFont font;
        string typeName = "Data";
        string? dataName;
        string? subName = null;
        string? content = MapUtil.Str(MapUtil.Get(mdata, "content"));
        bool showUnit = false, fahrenheit = false;
        int queueLen = 0;

        switch (el)
        {
            case OpenLabelElement l:
                font = l.Font;
                if (l.Width != 0) ctx.Warn("W-LOSS-WIDTH", "label width dropped", n);
                if (l.Binding is null && l.Text.Length == 0 && MapUtil.Get(mdata, "DataName") is JsonElement rawDn
                    && MapUtil.Str(MapUtil.Get(legacy, "typeName")) is string rawType)
                {
                    // key-less data item (forward produced an empty label): restore the raw item
                    typeName = rawType;
                    dataName = MapUtil.Str(rawDn);
                }
                else if (l.Binding is null)
                {
                    typeName = "Text";
                    dataName = "StaticText";
                    content = l.Text;
                }
                else
                {
                    OpenBinding b = l.Binding;
                    dataName = b.Key;
                    subName = string.IsNullOrEmpty(b.Sub) ? MapUtil.Str(MapUtil.Get(mdata, "SubName")) is string ls && b.Sub is null ? ls : null : b.Sub;
                    showUnit = b.ShowUnit;
                    fahrenheit = b.Fahrenheit;
                    if (MapUtil.Str(MapUtil.Get(legacy, "typeName")) == "Text") typeName = "Text";
                    int legacyQ = MapUtil.Int(MapUtil.Get(mdata, "queueLen")) ?? 0;
                    queueLen = b.History > 0 ? b.History : legacyQ <= 0 ? legacyQ : 0;
                    CheckBinding(b, subName, ctx, n);
                }
                break;
            case OpenDateTimeElement d:
                font = d.Font;
                if (d.Width != 0) ctx.Warn("W-LOSS-WIDTH", "datetime width dropped", n);
                var entry = Array.Find(MapUtil.DateTimeSubs, t => t.Pattern == d.Pattern);
                dataName = entry.Key
                    ?? (d.Pattern.Contains("yyyy", StringComparison.Ordinal) ? "DATE"
                        : d.Pattern.Contains("HH", StringComparison.Ordinal) || d.Pattern.Contains("hh", StringComparison.Ordinal) ? "TIME" : "DAY");
                if (entry.Key is null)
                {
                    ctx.Warn("W-PATTERN", "pattern '" + d.Pattern + "' mapped to " + dataName, n);
                    content = d.Pattern;
                }
                else
                {
                    // keep the legacy SubName while it still means this pattern, else take the table's
                    string? legacySub = MapUtil.Str(MapUtil.Get(mdata, "SubName"));
                    bool keep = MapUtil.Str(MapUtil.Get(mdata, "DataName")) == dataName
                        && MapUtil.DateTimePattern(dataName, legacySub) == d.Pattern;
                    subName = keep ? legacySub : entry.Sub;
                }
                break;
            default:
                var w = (OpenWeatherElement)el;
                font = w.Font;
                dataName = "Weather";
                if (!string.IsNullOrEmpty(w.Unit) || w.Fahrenheit)
                    ctx.Warn("W-LOSS-WEATHER-OPT", "weather unit / fahrenheit dropped", n);
                if (!string.IsNullOrEmpty(w.DisplayMode) && w.DisplayMode != "text")
                    ctx.Warn("W-LOSS-WEATHER-OPT", "weather displayMode '" + w.DisplayMode + "' / icon settings dropped", n);
                if (!string.IsNullOrEmpty(w.Format))
                    ctx.Warn("W-LOSS-WEATHER-OPT", "weather custom format dropped", n);
                fahrenheit = MapUtil.Bool(MapUtil.Get(members, "fahrenheit")) ?? false;
                break;
        }

        (TurthemeFontConfig? fc, bool useGradient) = FontMapper.ToTur(font, legacy, ctx, n);

        bool enabled = MapUtil.Bool(MapUtil.Get(members, "enabled")) ?? false;
        bool hide = !el.Visible;

        string? title = string.IsNullOrEmpty(el.Title)
            ? (MapUtil.Get(members, "_DisplayName") is JsonElement dn ? MapUtil.Str(dn) : null)
            : el.Title;

        var accept = new List<string>();
        if (MapUtil.Get(mdata, "AcceptDataList") is JsonElement al && al.ValueKind == JsonValueKind.Array)
            foreach (JsonElement s in al.EnumerateArray())
                if (s.ValueKind == JsonValueKind.String) accept.Add(s.GetString()!);

        // Raw members the open model cannot carry (sec 3.3, open value wins): restored only while the key is unchanged.
        bool sameKey = MapUtil.Get(mdata, "DataName") is JsonElement rawKey && MapUtil.Str(rawKey) == dataName;
        IReadOnlyList<string> dataQueue = MapUtil.QueueBack(mdata, dataName);
        bool bound = el is OpenLabelElement { Binding: not null };
        if (!bound && sameKey)
        {
            showUnit = MapUtil.Bool(MapUtil.Get(mdata, "ShowUnit")) ?? false;
            queueLen = MapUtil.Int(MapUtil.Get(mdata, "queueLen")) ?? 0;
            if (el is not OpenDateTimeElement) subName ??= MapUtil.Str(MapUtil.Get(mdata, "SubName"));
        }
        if (el is OpenLabelElement { Binding: null } sl && typeName == "Text" && MapUtil.Get(mdata, "content") is JsonElement rawContent
            && (MapUtil.Str(rawContent) ?? MapUtil.Str(MapUtil.Get(mdata, "_Value")) ?? "") == sl.Text)
            content = MapUtil.Str(rawContent);

        return new TurthemeGraphItem
        {
            TypeName = typeName,
            SubTypeName = null,
            DisplayName = title,
            AcceptDataList = accept,
            Hide = hide,
            Enabled = enabled,
            UseGradient = useGradient,
            Revert = false,
            Fahrenheit = fahrenheit,
            PosX = el.X,
            PosY = el.Y,
            FontConfig = fc,
            MData = new TurthemeMData
            {
                Content = content,
                DataName = dataName,
                SubName = subName,
                QueueLen = queueLen,
                ShowUnit = showUnit,
                Rate = MapUtil.Dbl(MapUtil.Get(mdata, "Rate")) ?? 0.0,
                SanmaEngName = MapUtil.Str(MapUtil.Get(mdata, "Sanma_Eng_Name")),
                BDataName = MapUtil.Str(MapUtil.Get(mdata, "b_DataName")),
                DisplayName = MapUtil.Str(MapUtil.Get(mdata, "DisplayName")),
                ValueWithUnit = MapUtil.Str(MapUtil.Get(mdata, "ValueWithUnit")),
                Value = MapUtil.Str(MapUtil.Get(mdata, "_Value")),
                IsEnabled = MapUtil.Bool(MapUtil.Get(mdata, "_IsEnabled")) ?? true,
                DataQueue = dataQueue,
            },
        };
    }

    private static void CheckBinding(OpenBinding b, string? sub, ConvertContext ctx, int n)
    {
        if (!string.IsNullOrEmpty(b.Unit)) ctx.Warn("W-LOSS-UNIT", "binding unit dropped", n);
        if (b.Decimals is not null) ctx.Warn("W-LOSS-DECIMALS", "binding decimals dropped", n);
        if (b.Invert) ctx.Warn("W-LOSS-INVERT", "binding invert dropped", n);
        double scale = MapUtil.LegacyScaleMax(b.Key, sub, b.Fahrenheit, out bool known);
        if (!known)
        {
            ctx.Warn("W-SCALE-KEY", "unknown key '" + b.Key + "', legacy scale 100", n);
            scale = 100;
        }
        if (b.Min != 0 || b.Max != scale) ctx.Warn("W-LOSS-MINMAX", "binding min/max cannot be stored", n);
    }
}
