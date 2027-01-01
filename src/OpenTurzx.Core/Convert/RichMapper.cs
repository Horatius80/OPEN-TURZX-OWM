// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Turtheme;

namespace OpenTurzx.Core.Conversion;

/// <summary>Per-conversion state of the ot -> tur direction (assets, references, video count).</summary>
internal sealed class RevState
{
    public RevState(IReadOnlyDictionary<string, byte[]> assets, HashSet<string> referenced, string target)
    {
        Assets = assets;
        Referenced = referenced;
        Target = target;
    }
    public IReadOnlyDictionary<string, byte[]> Assets { get; }
    public HashSet<string> Referenced { get; }
    public string Target { get; }
    public bool VideoSeen { get; set; }
    public byte[]? Asset(string? path)
    {
        if (path is null || !Assets.TryGetValue(path, out byte[]? b)) return null;
        Referenced.Add(path);
        return b;
    }
}

/// <summary>S05 sec 2.3 / 2.5 / 4: image, video (Animation) and ring (ArchBar).</summary>
internal static class RichMapper
{
    private static readonly int[] Turns = { 0, 90, 180, 270 };

    // ---------- shared ----------

    private static bool InArray(JsonElement? arr, string v)
    {
        if (arr is not JsonElement a || a.ValueKind != JsonValueKind.Array) return false;
        foreach (JsonElement x in a.EnumerateArray())
            if (x.ValueKind == JsonValueKind.String && x.GetString() == v) return true;
        return false;
    }

    private static (JsonObject Legacy, JsonObject Members) NewLegacy(TurthemeItem item, string cls)
    {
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
        var legacy = new JsonObject { ["class"] = cls, ["typeName"] = item.TypeName, ["members"] = members };
        if (item.MData is TurthemeMData md)
        {
            JsonObject j = TurToOtMapper.MDataJson(md, item);
            j["DataName"] = md.DataName;
            j["ShowUnit"] = md.ShowUnit;
            legacy["mdata"] = j;
        }
        return (legacy, members);
    }

    private static void FillCommon(OpenElement e, string kind, int n, TurthemeItem item)
    {
        e.Kind = kind;
        e.Id = "e" + (n + 1).ToString("D3", CultureInfo.InvariantCulture);
        e.Title = item.DisplayName ?? "";
        e.X = item.PosX;
        e.Y = item.PosY;
        e.Visible = !item.Hide;
        e.Rotation = 0;
        e.Alpha = 255;
        e.Binding = null;
    }

    private delegate string? AssetAdder(byte[] data, SortedDictionary<string, byte[]> assets, ConvertContext ctx);

    private static string? AssetRef(byte[] data, SortedDictionary<string, byte[]> assets, ConvertContext ctx,
        AssetAdder add, JsonObject legacy, string name)
    {
        string? p = add(data, assets, ctx);
        if (p is not null && name.Length > 0)
        {
            var a = (JsonObject)(legacy["assets"] ??= new JsonObject());
            a[name] = p;
        }
        return p;
    }

    /// <summary>Natural size from the PNG IHDR / JPEG SOF header only (sec 2.3).</summary>
    public static bool NaturalSize(byte[] d, out int w, out int h)
    {
        w = h = 0;
        if (d.Length >= 24 && d[0] == 0x89 && d[1] == 0x50)
        {
            w = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(16, 4));
            h = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(20, 4));
            return w > 0 && h > 0;
        }
        if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8)
        {
            int i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                byte m = d[i + 1];
                if (m == 0xFF) { i++; continue; }
                if (m >= 0xC0 && m <= 0xCF && m != 0xC4 && m != 0xC8 && m != 0xCC)
                {
                    h = (d[i + 5] << 8) | d[i + 6];
                    w = (d[i + 7] << 8) | d[i + 8];
                    return w > 0 && h > 0;
                }
                if (m == 0xD8 || m == 0x01 || (m >= 0xD0 && m <= 0xD7)) { i += 2; continue; }
                i += 2 + ((d[i + 2] << 8) | d[i + 3]);
            }
        }
        return false;
    }

    private static int RoundAway(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
    private static bool Fractional(double v) => Math.Abs(v - Math.Round(v)) > 1e-9;

    // ---------- tur -> ot ----------

    public static OpenElement? ToOpen(TurthemeItem item, int n, ConvertContext ctx, bool legacyOn,
        SortedDictionary<string, byte[]> assets, string? themeVideoPath,
        Func<byte[], SortedDictionary<string, byte[]>, ConvertContext, string?> addAsset)
    {
        AssetAdder add = new(addAsset);
        OpenElement? el;
        JsonObject legacy;
        switch (item)
        {
            case TurthemeArchBar ab: el = Ring(ab, n, ctx, out legacy); break;
            case TurthemeStatuBar sb: el = Bar(sb, n, ctx, out legacy); break;
            case TurthemeLine ln: el = Chart(ln, n, ctx, out legacy); break;
            case TurthemeClock ck: el = Hand(ck, n, ctx, assets, add, out legacy); break;
            case TurthemeAnimation an: el = Video(an, n, ctx, assets, themeVideoPath, add, out legacy); break;
            default: el = Image((TurthemeImage)item, n, ctx, assets, add, out legacy); break;
        }
        if (el is not null && legacyOn)
            el.Raw = MapUtil.ToElement(new JsonObject { ["legacy"] = legacy });
        return el;
    }

    private static OpenElement? Image(TurthemeImage im, int n, ConvertContext ctx, SortedDictionary<string, byte[]> assets,
        AssetAdder add, out JsonObject legacy)
    {
        (legacy, JsonObject members) = NewLegacy(im, "GraphImage");
        members["step"] = im.Step;
        members["zoom_rate"] = im.ZoomRate;
        members["ImgName"] = im.ImgName;
        if (im.Bitmap is not { Length: > 0 } bmp)
        {
            ctx.Warn("W-LOSS-KIND", "image without bitmap is not representable", n);
            return null;
        }
        string? src = AssetRef(bmp, assets, ctx, add, legacy, "");
        if (src is null) return null;
        int w = 0, h = 0;
        if (im.ZoomRate != 0 && im.ZoomRate != 1)
        {
            if (NaturalSize(bmp, out int nw, out int nh))
            {
                w = RoundAway(nw * im.ZoomRate);
                h = RoundAway(nh * im.ZoomRate);
            }
            else ctx.Warn("W-IMG-SIZE", "natural image size unreadable, size left 0", n);
        }
        if (im.OBitmap is { Length: > 0 } ob) AssetRef(ob, assets, ctx, add, legacy, "O_bitmap");
        else members["O_bitmap"] = im.OBitmap is null ? "null" : "empty"; // reverse default would be a copy of <bitmap> (sec 2.5)
        var e = new OpenImageElement { Source = src, Width = w, Height = h };
        FillCommon(e, "image", n, im);
        return e;
    }

    private static OpenElement? Video(TurthemeAnimation an, int n, ConvertContext ctx, SortedDictionary<string, byte[]> assets,
        string? themeVideoPath, AssetAdder add, out JsonObject legacy)
    {
        (legacy, JsonObject members) = NewLegacy(an, "GraphAnimation");
        if (ctx.VideoSeen)
        {
            ctx.Warn("W-LOSS-VIDEO-EXTRA", "further video element dropped (one video per theme)", n);
            return null;
        }
        ctx.VideoSeen = true;
        members["FilePath"] = an.FilePath;
        members["direction"] = an.Direction;
        members["ration"] = an.Ration;
        members["midLevel"] = an.MidLevel;
        members["SWith"] = an.SWidth;
        members["SHeight"] = an.SHeight;
        members["step"] = an.Step;
        members["zoom_rate"] = an.ZoomRate;
        members["videoName"] = an.VideoName;
        TurthemeTransFormInfo? crop = an.Crop;
        members["crop"] = crop is null ? null : new JsonObject { ["ret"] = crop.Ret, ["rotate"] = crop.Rotate };
        string? still = null;
        if (an.Bitmap is { Length: > 0 } bmp)
        {
            still = AssetRef(bmp, assets, ctx, add, legacy, "");
            if (still is null) return null;
        }
        if (an.SBitmap is { Length: > 0 } sb) AssetRef(sb, assets, ctx, add, legacy, "S_bitmap");
        if (an.OBitmap is { Length: > 0 } ob) AssetRef(ob, assets, ctx, add, legacy, "O_bitmap");
        int turn = 0;
        if (crop is not null)
        {
            if (Array.IndexOf(Turns, crop.Rotate) >= 0) turn = crop.Rotate;
            else ctx.Warn("W-TURN", "crop rotate " + crop.Rotate + " unsupported, turn 0", n);
        }
        string? ext = !string.IsNullOrEmpty(an.FilePath) ? an.FilePath : n == 1 ? themeVideoPath : null;
        if (string.IsNullOrEmpty(ext)) ext = null;
        string? bundled = ctx.Options.BundleVideo ? BundleVideoFile(ext, assets, ctx, n) : null;
        var e = new OpenVideoElement
        {
            Source = bundled,
            Still = still,
            ExternalPath = ext,
            Fit = "cover",
            CropX = crop?.Rect.X ?? 0,
            CropY = crop?.Rect.Y ?? 0,
            CropW = crop?.Rect.Width ?? 0,
            CropH = crop?.Rect.Height ?? 0,
            Turn = turn,
            PortraitMode = an.PotritMode,
        };
        FillCommon(e, "video", n, an);
        return e;
    }

    private const long MaxBundleVideoBytes = 256L * 1024 * 1024;

    /// <summary>sec 4.5 --bundle-video: copy an existing .mp4 under the input folder into assets/h.mp4.</summary>
    private static string? BundleVideoFile(string? path, SortedDictionary<string, byte[]> assets, ConvertContext ctx, int n)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string? full = null;
        try
        {
            bool rooted = Path.IsPathRooted(path) || (path.Length >= 2 && path[1] == ':');
            if (rooted)
            {
                if (Path.IsPathFullyQualified(path)) full = Path.GetFullPath(path);
            }
            else if (!string.IsNullOrEmpty(ctx.Options.InputDirectory)
                && !path.Replace('\\', '/').Split('/').Contains(".."))
            {
                string root = Path.GetFullPath(ctx.Options.InputDirectory);
                string cand = Path.GetFullPath(Path.Combine(root, path));
                string prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
                if (cand.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) full = cand;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            full = null;
        }
        if (full is null || !full.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            ctx.Warn("W-VIDEO-MISSING", "video file not usable for bundling: " + path, n);
            return null;
        }
        try
        {
            var fi = new FileInfo(full);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                ctx.Warn("W-VIDEO-MISSING", "video file not found: " + path, n);
                return null;
            }
            if (fi.Length > MaxBundleVideoBytes)
            {
                ctx.Warn("W-VIDEO-LARGE", "video file larger than 256 MB: " + path, n);
                return null;
            }
            byte[] data = File.ReadAllBytes(full);
            string name = "assets/" + MapUtil.HexName(data) + ".mp4";
            if (assets.TryGetValue(name, out byte[]? old) && !old.AsSpan().SequenceEqual(data))
            {
                ctx.Warn("W-ASSET-COLLISION", "32-digit hash prefix collision");
                name = "assets/" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant() + ".mp4";
            }
            assets[name] = data;
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Warn("W-VIDEO-MISSING", "video file unreadable: " + path, n);
            return null;
        }
    }

    /// <summary>sec 2.5 --video-dir: write h.mp4 inside the directory, never over a different file.</summary>
    private static string? ExtractVideo(byte[]? data, string dir, ConvertContext ctx)
    {
        if (data is null) return null;
        try
        {
            string root = Path.GetFullPath(dir);
            string target = Path.Combine(root, MapUtil.HexName(data) + ".mp4");
            if (File.Exists(target) || Directory.Exists(target))
            {
                if (Directory.Exists(target) || new FileInfo(target).Attributes.HasFlag(FileAttributes.ReparsePoint)
                    || !File.ReadAllBytes(target).AsSpan().SequenceEqual(data))
                {
                    ctx.Fail("E-OUT-EXISTS", "video file exists with different content: " + target);
                    return null;
                }
                return target;
            }
            Directory.CreateDirectory(root);
            File.WriteAllBytes(target, data);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ctx.Fail("E-OUT-IO", "video extraction failed: " + ex.Message);
            return null;
        }
    }

    private static int AlphaIn(byte a, string member, JsonArray alpha0, ConvertContext ctx)
    {
        // 3.1.1.0 and older have no alpha members: absent = 255 (sec 3.2(3)), not a stored zero.
        if (ctx.AlphaAbsent) return 255;
        if (a == 0) { alpha0.Add(member); return 255; }
        return a;
    }

    private static OpenElement Ring(TurthemeArchBar ab, int n, ConvertContext ctx, out JsonObject legacy)
    {
        (legacy, JsonObject members) = NewLegacy(ab, "GraphArchBar");
        members["height"] = ab.Height;
        members["lineWidth"] = ab.LineWidth;
        members["fillBack"] = ab.FillBack;
        members["startPer"] = ab.StartPer;
        members["diameter"] = ab.Diameter;
        members["splitBlock"] = ab.SplitBlockWidth;
        members["splitBlank"] = ab.SplitBlankWidth;
        legacy["colors"] = new JsonObject
        {
            ["FrontColor"] = MapUtil.ColorJson(ab.FrontColor),
            ["BackColor"] = MapUtil.ColorJson(ab.BackColor),
            ["GradientColor"] = MapUtil.ColorJson(ab.GradientColor),
        };
        var alpha0 = new JsonArray();
        int fa = AlphaIn(ab.FrontAlpha, "FrontAlpha", alpha0, ctx);
        int ba = AlphaIn(ab.BackAlpha, "BackAlpha", alpha0, ctx);
        if (alpha0.Count > 0) legacy["alpha0"] = alpha0;

        int diameter = ab.Diameter;
        if (diameter == 0)
        {
            diameter = 200;
            if (!ctx.Warnings.Any(w => w.Code == "W-RING-DIAM"))
                ctx.Warn("W-RING-DIAM", "diameter 0 omitted, default 200 applies", n);
        }
        OpenGradient? grad = ab.UseGradient && !MapUtil.IsUnset(ab.GradientColor)
            ? new OpenGradient { To = MapUtil.ColorToOpen(ab.GradientColor, "#000000") } : null;
        var e = new OpenRingElement
        {
            Diameter = diameter,
            Thickness = ab.ArchWidth,
            StartAngle = ab.StartPer * 36.0 / 10.0,
            Sweep = ab.TotalAngel,
            Reverse = ab.OwnRevert,
            RoundCaps = ab.Round,
            TrackVisible = !ab.TrBack,
            FillColor = MapUtil.ColorToOpen(ab.FrontColor, "#800080"),
            TrackColor = MapUtil.ColorToOpen(ab.BackColor, "#D3D3D3"),
            FillAlpha = fa,
            TrackAlpha = ba,
            Gradient = grad,
            Segments = ab.UseBlock ? new OpenRingSegments { Arc = ab.SplitBlockWidth, Gap = ab.SplitBlankWidth } : null,
            Border = ab.HasRingBorder,
        };
        FillCommon(e, "ring", n, ab);

        TurthemeMData md = ab.MData ?? new TurthemeMData();
        string key = md.DataName ?? "";
        if (string.IsNullOrEmpty(key))
            ctx.Warn("W-NO-KEY", "data item without DataName gets no binding", n);
        else
        {
            double max = MapUtil.LegacyScaleMax(key, md.SubName, ab.Fahrenheit, out bool known);
            if (!known)
            {
                ctx.Warn("W-SCALE-KEY", "unknown key '" + key + "', max 100", n);
                max = 100;
            }
            e.Binding = new OpenBinding
            {
                Key = key,
                Sub = md.SubName ?? "",
                Min = 0,
                Max = max,
                Invert = false,
                ShowUnit = md.ShowUnit,
                Fahrenheit = ab.Fahrenheit,
                History = md.QueueLen > 0 ? md.QueueLen : 0,
            };
        }
        return e;
    }

    // ---------- ot -> tur ----------

    private static TurthemeMData? MDataBack(JsonElement? md, string? dataName, string? sub, int queueLen, bool showUnit)
    {
        if (md is null) return null;
        string? dn = dataName ?? MapUtil.Str(MapUtil.Get(md, "DataName"));
        return new TurthemeMData
        {
            Content = MapUtil.Str(MapUtil.Get(md, "content")),
            DataName = dn,
            SubName = sub,
            QueueLen = queueLen,
            ShowUnit = showUnit,
            Rate = MapUtil.Dbl(MapUtil.Get(md, "Rate")) ?? 0.0,
            SanmaEngName = MapUtil.Str(MapUtil.Get(md, "Sanma_Eng_Name")),
            BDataName = MapUtil.Str(MapUtil.Get(md, "b_DataName")),
            DisplayName = MapUtil.Str(MapUtil.Get(md, "DisplayName")),
            ValueWithUnit = MapUtil.Str(MapUtil.Get(md, "ValueWithUnit")),
            Value = MapUtil.Str(MapUtil.Get(md, "_Value")),
            IsEnabled = MapUtil.Bool(MapUtil.Get(md, "_IsEnabled")) ?? true,
            DataQueue = MapUtil.QueueBack(md, dn),
        };
    }

    private static List<string> Accept(JsonElement? mdata)
    {
        var accept = new List<string>();
        if (MapUtil.Get(mdata, "AcceptDataList") is JsonElement al && al.ValueKind == JsonValueKind.Array)
            foreach (JsonElement s in al.EnumerateArray())
                if (s.ValueKind == JsonValueKind.String) accept.Add(s.GetString()!);
        return accept;
    }

    public static TurthemeItem? ToTur(OpenElement el, int n, ConvertContext ctx, JsonElement? legacy, RevState st)
    {
        if (el.Rotation != 0) ctx.Warn("W-LOSS-ROTATION", "rotation dropped", n);
        if (el.Alpha != 255) ctx.Warn("W-LOSS-ALPHA", "element alpha dropped", n);
        JsonElement? members = MapUtil.Get(legacy, "members");
        JsonElement? mdata = MapUtil.Get(legacy, "mdata");

        bool enabled = MapUtil.Bool(MapUtil.Get(members, "enabled")) ?? false;
        bool hide = !el.Visible;
        string? title = string.IsNullOrEmpty(el.Title)
            ? (MapUtil.Get(members, "_DisplayName") is JsonElement dn ? MapUtil.Str(dn) : null)
            : el.Title;
        bool baseRevert = MapUtil.Bool(MapUtil.Get(members, "revert")) ?? false;
        bool baseFahr = MapUtil.Bool(MapUtil.Get(members, "fahrenheit")) ?? false;
        bool baseGrad = MapUtil.Bool(MapUtil.Get(members, "useGradient")) ?? false;
        string? subType = MapUtil.Str(MapUtil.Get(members, "SubTypeName"));
        var accept = Accept(mdata);
        TurthemeMData? plainMData = MDataBack(mdata, null, null, MapUtil.Int(MapUtil.Get(mdata, "queueLen")) ?? 0,
            MapUtil.Bool(MapUtil.Get(mdata, "ShowUnit")) ?? false);

        switch (el)
        {
            case OpenImageElement im:
            {
                byte[]? bytes = st.Asset(im.Source);
                if (bytes is null) { ctx.Warn("W-LOSS-KIND", "image source asset missing", n); return null; }
                double lz = MapUtil.Dbl(MapUtil.Get(members, "zoom_rate")) ?? 1.0;
                double zoom = lz;
                if (im.Width == 0 && im.Height == 0)
                {
                    if (lz != 0 && lz != 1) zoom = 1.0;
                }
                else if (NaturalSize(bytes, out int nw, out int nh))
                {
                    double zr = im.Width != 0 ? (double)im.Width / nw : (double)im.Height / nh;
                    bool uniform = (im.Width == 0 || Math.Abs(nw * zr - im.Width) <= 0.5)
                        && (im.Height == 0 || Math.Abs(nh * zr - im.Height) <= 0.5);
                    if (uniform)
                    {
                        zoom = zr;
                        if (lz != 0 && lz != 1 && RoundAway(nw * lz) == im.Width && RoundAway(nh * lz) == im.Height) zoom = lz;
                    }
                    else
                    {
                        ctx.Warn("W-LOSS-IMGSCALE", "non-uniform size cannot be stored as zoom_rate", n);
                    }
                }
                else ctx.Warn("W-LOSS-IMGSCALE", "natural size unreadable, size cannot be stored", n);
                byte[]? ob = MapUtil.Str(MapUtil.Get(members, "O_bitmap")) switch
                {
                    "null" => null,
                    "empty" => Array.Empty<byte>(),
                    _ => st.Asset(MapUtil.Str(MapUtil.Get(legacy, "assets", "O_bitmap"))) ?? bytes,
                };
                return new TurthemeImage
                {
                    TypeName = "Image", SubTypeName = subType, DisplayName = title, AcceptDataList = accept,
                    Hide = hide, Enabled = enabled, UseGradient = baseGrad,
                    Revert = baseRevert, Fahrenheit = baseFahr, PosX = el.X, PosY = el.Y,
                    MData = plainMData,
                    Step = MapUtil.Dbl(MapUtil.Get(members, "step")) ?? 0.0,
                    ZoomRate = zoom, Bitmap = bytes, OBitmap = ob,
                    ImgName = MapUtil.Str(MapUtil.Get(members, "ImgName")),
                };
            }
            case OpenVideoElement v:
            {
                if (st.VideoSeen)
                {
                    ctx.Warn("W-LOSS-VIDEO-EXTRA", "further video element '" + el.Id + "' dropped", n);
                    return null;
                }
                st.VideoSeen = true;
                if (v.Fit != "cover") ctx.Warn("W-LOSS-FIT", "fit '" + v.Fit + "' has no tur field", n);
                string filePath = v.ExternalPath ?? MapUtil.Str(MapUtil.Get(members, "FilePath")) ?? "";
                if (v.Source is not null)
                {
                    string? extracted = string.IsNullOrEmpty(ctx.Options.VideoDirectory) ? null
                        : ExtractVideo(st.Asset(v.Source), ctx.Options.VideoDirectory, ctx);
                    if (extracted is not null) filePath = extracted;
                    else if (string.IsNullOrEmpty(ctx.Options.VideoDirectory))
                        ctx.Warn("W-LOSS-VIDEO-EMBED", "embedded video cannot be stored (no video dir)", n);
                }
                int turn = v.Turn;
                JsonElement? lcrop = MapUtil.Get(members, "crop");
                int rawRotate = MapUtil.Int(MapUtil.Get(lcrop, "rotate")) ?? turn;
                if (turn == 0 && Array.IndexOf(Turns, rawRotate) < 0) turn = rawRotate;
                bool cropNull = lcrop is JsonElement lc && lc.ValueKind == JsonValueKind.Null
                    && v.CropX == 0 && v.CropY == 0 && v.CropW == 0 && v.CropH == 0 && v.Turn == 0;
                var crop = cropNull ? null : new TurthemeTransFormInfo
                {
                    Ret = MapUtil.Int(MapUtil.Get(lcrop, "ret")) ?? 0,
                    Rotate = turn,
                    Rect = new TurthemeRect(v.CropX, v.CropY, v.CropW, v.CropH),
                };
                return new TurthemeAnimation
                {
                    TypeName = "Animation", SubTypeName = subType, DisplayName = title, AcceptDataList = accept,
                    Hide = hide, Enabled = enabled, UseGradient = baseGrad,
                    Revert = baseRevert, Fahrenheit = baseFahr, PosX = el.X, PosY = el.Y,
                    MData = plainMData,
                    Step = MapUtil.Dbl(MapUtil.Get(members, "step")) ?? 0.0,
                    ZoomRate = MapUtil.Dbl(MapUtil.Get(members, "zoom_rate")) ?? 1.0,
                    MidLevel = MapUtil.Int(MapUtil.Get(members, "midLevel")) ?? 0,
                    Bitmap = st.Asset(v.Still),
                    OBitmap = st.Asset(MapUtil.Str(MapUtil.Get(legacy, "assets", "O_bitmap"))),
                    SBitmap = st.Asset(MapUtil.Str(MapUtil.Get(legacy, "assets", "S_bitmap"))),
                    VideoName = MapUtil.Str(MapUtil.Get(members, "videoName")),
                    Crop = crop,
                    Direction = MapUtil.Int(MapUtil.Get(members, "direction")) ?? 0,
                    FilePath = filePath,
                    PotritMode = v.PortraitMode,
                    Ration = MapUtil.Int(MapUtil.Get(members, "ration")) ?? 1,
                    SWidth = MapUtil.Int(MapUtil.Get(members, "SWith")) ?? 0,
                    SHeight = MapUtil.Int(MapUtil.Get(members, "SHeight")) ?? 0,
                };
            }
            case OpenBarElement bar:
                return BarBack(bar, n, ctx, legacy, members, mdata, st, hide, enabled, title, baseRevert, subType, accept);
            case OpenChartElement chart:
                return ChartBack(chart, n, ctx, legacy, members, mdata, hide, enabled, title, baseRevert, subType, accept);
            default:
                return RingBack((OpenRingElement)el, n, ctx, legacy, members, mdata, st, hide, enabled, title, baseRevert, subType, accept);
        }
    }

    private static byte AlphaOut(int open, string member, JsonElement? alpha0, ConvertContext ctx, int n)
    {
        if (open <= 0)
        {
            ctx.Warn("W-ALPHA0", member + " 0 (transparent) has no tur equivalent, written as 1", n);
            return 1;
        }
        if (open >= 255) return InArray(alpha0, member) ? (byte)0 : (byte)255;
        return (byte)open;
    }

    private static int SplitOut(double open, int? raw, double dflt, ConvertContext ctx, int n)
    {
        if (raw is int r && (r == 0 ? dflt : r) == open) return r;
        if (Fractional(open)) ctx.Warn("W-ROUND", "split width " + open.ToString(CultureInfo.InvariantCulture) + " rounded", n);
        return RoundAway(open);
    }

    private static TurthemeItem RingBack(OpenRingElement r, int n, ConvertContext ctx, JsonElement? legacy, JsonElement? members,
        JsonElement? mdata, RevState st, bool hide, bool enabled, string? title, bool baseRevert, string? subType, List<string> accept)
    {
        bool t3 = st.Target == "3.1.1.0";
        int startPer;
        if (MapUtil.Int(MapUtil.Get(members, "startPer")) is int sp && sp * 36.0 / 10.0 == r.StartAngle) startPer = sp;
        else
        {
            double v = r.StartAngle / 3.6;
            if (Fractional(v)) ctx.Warn("W-ROUND", "startAngle " + r.StartAngle.ToString(CultureInfo.InvariantCulture) + " is not a multiple of 3.6, rounded", n);
            startPer = RoundAway(v);
        }
        if (Fractional(r.Sweep)) ctx.Warn("W-ROUND", "sweep " + r.Sweep.ToString(CultureInfo.InvariantCulture) + " rounded", n);
        int total = RoundAway(r.Sweep);

        int diameter = r.Diameter;
        if (MapUtil.Int(MapUtil.Get(members, "diameter")) == 0 && diameter == 200) diameter = 0;

        JsonElement? alpha0 = MapUtil.Get(legacy, "alpha0");
        byte fa = AlphaOut(r.FillAlpha, "FrontAlpha", alpha0, ctx, n);
        byte ba = AlphaOut(r.TrackAlpha, "BackAlpha", alpha0, ctx, n);

        // Segments off: the widths of the source file are kept, so switching them on again there still works.
        int blockW = MapUtil.Int(MapUtil.Get(members, "splitBlock")) ?? 0, blankW = MapUtil.Int(MapUtil.Get(members, "splitBlank")) ?? 0;
        if (r.Segments is OpenRingSegments sg)
        {
            blockW = SplitOut(sg.Arc, MapUtil.Int(MapUtil.Get(members, "splitBlock")), 15, ctx, n);
            blankW = SplitOut(sg.Gap, MapUtil.Int(MapUtil.Get(members, "splitBlank")), 4, ctx, n);
        }
        if (t3)
        {
            var dropped = new List<string>();
            if (r.FillAlpha != 255 || r.TrackAlpha != 255) dropped.Add("alpha");
            if (r.Segments is not null) dropped.Add("segments");
            if (r.Border) dropped.Add("border");
            if (dropped.Count > 0) ctx.Warn("W-LOSS-TARGET", "3.1.1.0 has no " + string.Join(", ", dropped), n);
        }
        if (r.Thresholds is not null)
            ctx.Warn("W-LOSS-THRESHOLDS", "ring thresholds cannot be stored in tur", n);

        TurthemeColor grad = r.Gradient is OpenGradient g
            ? MapUtil.ColorBack(g.To, MapUtil.Get(legacy, "colors", "GradientColor"), "#000000")
            : MapUtil.ColorFrom(MapUtil.Get(legacy, "colors", "GradientColor")) ?? MapUtil.Zero;

        string? key = null, sub = null;
        int queueLen = MapUtil.Int(MapUtil.Get(mdata, "queueLen")) ?? 0;
        bool showUnit = false, fahr = MapUtil.Bool(MapUtil.Get(members, "fahrenheit")) ?? false;
        if (r.Binding is OpenBinding b)
        {
            key = b.Key;
            sub = !string.IsNullOrEmpty(b.Sub) ? b.Sub : MapUtil.Str(MapUtil.Get(mdata, "SubName")) is { Length: 0 } es ? es : null;
            showUnit = b.ShowUnit;
            fahr = b.Fahrenheit;
            if (b.History > 0) queueLen = b.History;
            if (!string.IsNullOrEmpty(b.Unit)) ctx.Warn("W-LOSS-UNIT", "binding unit dropped", n);
            if (b.Decimals is not null) ctx.Warn("W-LOSS-DECIMALS", "binding decimals dropped", n);
            if (b.Invert) ctx.Warn("W-LOSS-INVERT", "binding invert dropped", n);
            double scale = MapUtil.LegacyScaleMax(b.Key, sub, b.Fahrenheit, out bool known);
            if (!known) { ctx.Warn("W-SCALE-KEY", "unknown key '" + b.Key + "', legacy scale 100", n); scale = 100; }
            if (b.Min != 0 || b.Max != scale) ctx.Warn("W-LOSS-MINMAX", "binding min/max cannot be stored", n);
        }

        return new TurthemeArchBar
        {
            TypeName = "ArchBar", SubTypeName = subType, DisplayName = title, AcceptDataList = accept,
            Hide = hide, Enabled = enabled, UseGradient = r.Gradient is not null,
            Revert = baseRevert, Fahrenheit = fahr, PosX = r.X, PosY = r.Y,
            MData = MDataBack(mdata ?? MapUtil.ToElement(new JsonObject()), key, sub, queueLen, showUnit),
            UseBlock = r.Segments is not null,
            OwnRevert = r.Reverse,
            Round = r.RoundCaps,
            TrBack = !r.TrackVisible,
            FillBack = MapUtil.Bool(MapUtil.Get(members, "fillBack")) ?? false,
            ArchWidth = r.Thickness,
            LineWidth = MapUtil.Int(MapUtil.Get(members, "lineWidth")) ?? 0,
            Diameter = diameter,
            Height = MapUtil.Int(MapUtil.Get(members, "height")) ?? diameter,
            StartPer = startPer,
            TotalAngel = total,
            FrontColor = MapUtil.ColorBack(r.FillColor, MapUtil.Get(legacy, "colors", "FrontColor"), "#800080"),
            FrontAlpha = t3 ? (byte)0 : fa,
            BackColor = MapUtil.ColorBack(r.TrackColor, MapUtil.Get(legacy, "colors", "BackColor"), "#D3D3D3"),
            BackAlpha = t3 ? (byte)0 : ba,
            SplitBlockWidth = t3 ? 0 : blockW,
            SplitBlankWidth = t3 ? 0 : blankW,
            HasRingBorder = !t3 && r.Border,
            GradientColor = grad,
        };
    }

    // ---------- bar, chart, hand (sec 2.3 / 2.5) ----------

    private static readonly string[] BarDirs = { "ltr", "rtl", "ttb", "btt" };

    private static OpenBinding? BindingIn(TurthemeItem item, ConvertContext ctx, int n, bool chart, double chartMax)
    {
        TurthemeMData md = item.MData ?? new TurthemeMData();
        string key = md.DataName ?? "";
        if (string.IsNullOrEmpty(key))
        {
            ctx.Warn("W-NO-KEY", "data item without DataName gets no binding", n);
            return null;
        }
        double max;
        if (chart) max = chartMax > 0 ? chartMax : 100;
        else
        {
            max = MapUtil.LegacyScaleMax(key, md.SubName, item.Fahrenheit, out bool known);
            if (!known)
            {
                ctx.Warn("W-SCALE-KEY", "unknown key '" + key + "', max 100", n);
                max = 100;
            }
        }
        return new OpenBinding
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

    private static double FloatToDouble(float f) => double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static OpenElement Bar(TurthemeStatuBar sb, int n, ConvertContext ctx, out JsonObject legacy)
    {
        (legacy, JsonObject members) = NewLegacy(sb, "GraphStatuBar");
        members["direction"] = sb.Direction;
        members["width"] = sb.Width;
        members["height"] = sb.Height;
        members["ownUseGradient"] = sb.OwnUseGradient;
        members["useSubsection"] = sb.UseSubsection;
        members["SplitBlockWidth"] = sb.SplitBlockWidth;
        members["SplitBlankWidth"] = sb.SplitBlankWidth;
        legacy["colors"] = new JsonObject
        {
            ["FrontColor"] = MapUtil.ColorJson(sb.FrontColor),
            ["BackColor"] = MapUtil.ColorJson(sb.BackColor),
            ["GradientColor"] = MapUtil.ColorJson(sb.GradientColor),
        };
        var alpha0 = new JsonArray();
        int fa = AlphaIn(sb.FrontAlpha, "FrontAlpha", alpha0, ctx);
        int ba = AlphaIn(sb.BackAlpha, "BackAlpha", alpha0, ctx);
        if (alpha0.Count > 0) legacy["alpha0"] = alpha0;

        int dir = sb.Direction;
        if (dir < 0 || dir > 3)
        {
            ctx.Warn("W-RANGE", "bar direction " + dir.ToString(CultureInfo.InvariantCulture) + " outside 0..3, ltr used", n);
            dir = 0;
        }
        OpenGradient? grad = sb.UseGradient && !MapUtil.IsUnset(sb.GradientColor)
            ? new OpenGradient { To = MapUtil.ColorToOpen(sb.GradientColor, "#000000") } : null;
        var e = new OpenBarElement
        {
            Direction = BarDirs[dir],
            Length = sb.Width,
            Thickness = sb.Height,
            CornerRadius = sb.Radius,
            BorderWidth = sb.LineWidth,
            TrackVisible = !sb.TrBack,
            TrackFilled = sb.FillBack,
            FillColor = MapUtil.ColorToOpen(sb.FrontColor, "#800080"),
            TrackColor = MapUtil.ColorToOpen(sb.BackColor, "#D3D3D3"),
            FillAlpha = fa,
            TrackAlpha = ba,
            Gradient = grad,
            Segments = sb.UseSubsection ? new OpenBarSegments { Length = sb.SplitBlockWidth, Gap = sb.SplitBlankWidth } : null,
        };
        FillCommon(e, "bar", n, sb);
        e.Binding = BindingIn(sb, ctx, n, false, 0);
        return e;
    }

    private static OpenElement Chart(TurthemeLine ln, int n, ConvertContext ctx, out JsonObject legacy)
    {
        (legacy, JsonObject members) = NewLegacy(ln, "GraphLine");
        members["maxValue"] = ln.MaxValue;
        members["columnWidth"] = ln.ColumnWidth;
        members["coefficient"] = ln.Coefficient;
        legacy["colors"] = new JsonObject
        {
            ["LineColor"] = MapUtil.ColorJson(ln.LineColor),
            ["FillColor"] = MapUtil.ColorJson(ln.FillColor),
            ["BorderColor"] = MapUtil.ColorJson(ln.BorderColor),
        };
        var e = new OpenChartElement
        {
            Width = ln.Width,
            Height = ln.Height,
            ColumnWidth = ln.ColumnWidth == 0 ? 10 : ln.ColumnWidth,
            Scale = ln.Coefficient == 0f ? null : FloatToDouble(ln.Coefficient),
            NewestSide = ln.RollDirection ? "right" : "left",
            LineColor = MapUtil.ColorToOpen(ln.LineColor, "#FFFFFF"),
            FillColor = MapUtil.ColorToOpen(ln.FillColor, "#40FFFFFF"),
            BorderColor = MapUtil.ColorToOpen(ln.BorderColor, "#FFFFFF"),
            LineWidth = ln.LineWidth,
            BorderWidth = ln.BorderWidth,
        };
        FillCommon(e, "chart", n, ln);
        e.Binding = BindingIn(ln, ctx, n, true, FloatToDouble(ln.MaxValue));
        return e;
    }

    private static OpenElement? Hand(TurthemeClock ck, int n, ConvertContext ctx, SortedDictionary<string, byte[]> assets,
        AssetAdder add, out JsonObject legacy)
    {
        (legacy, JsonObject members) = NewLegacy(ck, "GraphClock");
        members["moveOpoint"] = ck.MoveOpoint;
        members["step"] = ck.Step;
        members["zoom_rate"] = ck.ZoomRate;
        members["ImgName"] = ck.ImgName;
        if (ck.Bitmap is not { Length: > 0 })
        {
            ctx.Warn("W-LOSS-KIND", "clock without bitmap cannot become a hand", n);
            return null;
        }
        string? source = add(ck.Bitmap, assets, ctx);
        if (source is null) return null;
        if (ck.OBitmap is { Length: > 0 } ob) AssetRef(ob, assets, ctx, add, legacy, "O_bitmap");

        string? part = null;
        foreach (string? cand in new[] { ck.MData?.DataName, ck.MData?.SubName })
        {
            if (cand is null) continue;
            string c = cand.Trim().ToLowerInvariant();
            if (c is "hour" or "minute" or "second") { part = c; break; }
        }
        if (part is null)
        {
            part = "hour";
            ctx.Warn("W-CLOCK-PART", "clock data name does not name hour / minute / second, hour used", n);
        }
        var e = new OpenHandElement
        {
            Source = source,
            Part = part,
            PivotX = ck.CenterX,
            PivotY = ck.CenterY,
            AnchorX = ck.OX,
            AnchorY = ck.OY,
            StartAngle = ck.Angle,
            Sweep = ck.EndAngle,
            Smooth = false,
        };
        FillCommon(e, "hand", n, ck);
        return e;
    }

    private static void BindingOut(OpenBinding? b, JsonElement? mdata, JsonElement? members, ConvertContext ctx, int n, bool chart,
        out string? key, out string? sub, out int queueLen, out bool showUnit, out bool fahr)
    {
        key = null; sub = null;
        queueLen = MapUtil.Int(MapUtil.Get(mdata, "queueLen")) ?? 0;
        showUnit = false;
        fahr = MapUtil.Bool(MapUtil.Get(members, "fahrenheit")) ?? false;
        if (chart && b is null) queueLen = 10;
        if (b is null) return;
        key = b.Key;
        sub = !string.IsNullOrEmpty(b.Sub) ? b.Sub : MapUtil.Str(MapUtil.Get(mdata, "SubName")) is { Length: 0 } es ? es : null;
        showUnit = b.ShowUnit;
        fahr = b.Fahrenheit;
        if (chart) queueLen = b.History > 0 ? b.History : 10;
        else if (b.History > 0) queueLen = b.History;
        if (!string.IsNullOrEmpty(b.Unit)) ctx.Warn("W-LOSS-UNIT", "binding unit dropped", n);
        if (b.Decimals is not null) ctx.Warn("W-LOSS-DECIMALS", "binding decimals dropped", n);
        if (b.Invert) ctx.Warn("W-LOSS-INVERT", "binding invert dropped", n);
        if (chart) return;
        double scale = MapUtil.LegacyScaleMax(b.Key, sub, b.Fahrenheit, out bool known);
        if (!known) { ctx.Warn("W-SCALE-KEY", "unknown key '" + b.Key + "', legacy scale 100", n); scale = 100; }
        if (b.Min != 0 || b.Max != scale) ctx.Warn("W-LOSS-MINMAX", "binding min/max cannot be stored", n);
    }

    private static TurthemeItem BarBack(OpenBarElement r, int n, ConvertContext ctx, JsonElement? legacy, JsonElement? members,
        JsonElement? mdata, RevState st, bool hide, bool enabled, string? title, bool baseRevert, string? subType, List<string> accept)
    {
        bool t3 = st.Target == "3.1.1.0";
        JsonElement? alpha0 = MapUtil.Get(legacy, "alpha0");
        byte fa = AlphaOut(r.FillAlpha, "FrontAlpha", alpha0, ctx, n);
        byte ba = AlphaOut(r.TrackAlpha, "BackAlpha", alpha0, ctx, n);
        if (t3)
        {
            var dropped = new List<string>();
            if (r.FillAlpha != 255 || r.TrackAlpha != 255) dropped.Add("alpha");
            if (r.Segments is not null) dropped.Add("segments");
            if (dropped.Count > 0) ctx.Warn("W-LOSS-TARGET", "3.1.1.0 has no " + string.Join(", ", dropped), n);
        }
        if (r.Thresholds is not null)
            ctx.Warn("W-LOSS-THRESHOLDS", "bar thresholds cannot be stored in tur", n);
        TurthemeColor grad = r.Gradient is OpenGradient g
            ? MapUtil.ColorBack(g.To, MapUtil.Get(legacy, "colors", "GradientColor"), "#000000")
            : MapUtil.ColorFrom(MapUtil.Get(legacy, "colors", "GradientColor")) ?? MapUtil.Zero;
        BindingOut(r.Binding, mdata, members, ctx, n, false, out string? key, out string? sub, out int queueLen, out bool showUnit, out bool fahr);
        int dir = Math.Max(0, Array.IndexOf(BarDirs, r.Direction));
        return new TurthemeStatuBar
        {
            TypeName = "StatuBar", SubTypeName = subType, DisplayName = title, AcceptDataList = accept,
            Hide = hide, Enabled = enabled, UseGradient = r.Gradient is not null,
            Revert = baseRevert, Fahrenheit = fahr, PosX = r.X, PosY = r.Y,
            MData = MDataBack(mdata ?? MapUtil.ToElement(new JsonObject()), key, sub, queueLen, showUnit),
            Direction = dir,
            TrBack = !r.TrackVisible,
            OwnUseGradient = MapUtil.Bool(MapUtil.Get(members, "ownUseGradient")) ?? false,
            FillBack = r.TrackFilled,
            LineWidth = r.BorderWidth,
            Width = r.Length,
            Height = r.Thickness,
            Radius = r.CornerRadius,
            FrontColor = MapUtil.ColorBack(r.FillColor, MapUtil.Get(legacy, "colors", "FrontColor"), "#800080"),
            FrontAlpha = t3 ? (byte)0 : fa,
            BackColor = MapUtil.ColorBack(r.TrackColor, MapUtil.Get(legacy, "colors", "BackColor"), "#D3D3D3"),
            BackAlpha = t3 ? (byte)0 : ba,
            GradientColor = grad,
            UseSubsection = r.Segments is not null,
            SplitBlockWidth = t3 ? 0 : r.Segments is null ? MapUtil.Int(MapUtil.Get(members, "SplitBlockWidth")) ?? 0 : SplitOut(r.Segments.Length, MapUtil.Int(MapUtil.Get(members, "SplitBlockWidth")), 10, ctx, n),
            SplitBlankWidth = t3 ? 0 : r.Segments is null ? MapUtil.Int(MapUtil.Get(members, "SplitBlankWidth")) ?? 0 : SplitOut(r.Segments.Gap, MapUtil.Int(MapUtil.Get(members, "SplitBlankWidth")), 2, ctx, n),
        };
    }

    private static TurthemeItem ChartBack(OpenChartElement r, int n, ConvertContext ctx, JsonElement? legacy, JsonElement? members,
        JsonElement? mdata, bool hide, bool enabled, string? title, bool baseRevert, string? subType, List<string> accept)
    {
        BindingOut(r.Binding, mdata, members, ctx, n, true, out string? key, out string? sub, out int queueLen, out bool showUnit, out bool fahr);
        ctx.Info("I-RENDER-DIFF", "chart '" + r.Id + "': the tur format has no bottom clamp, the original draws without it", n);

        float maxValue = 0f;
        if (r.Binding is OpenBinding b)
        {
            bool rawZero = MapUtil.Dbl(MapUtil.Get(members, "maxValue")) == 0.0;
            maxValue = rawZero && b.Max == 100 ? 0f : (float)b.Max;
        }
        int rawCol = MapUtil.Int(MapUtil.Get(members, "columnWidth")) ?? r.ColumnWidth;
        int column = rawCol == 0 && r.ColumnWidth == 10 ? 0 : r.ColumnWidth;
        return new TurthemeLine
        {
            TypeName = "Chart", SubTypeName = subType, DisplayName = title, AcceptDataList = accept,
            Hide = hide, Enabled = enabled,
            UseGradient = MapUtil.Bool(MapUtil.Get(members, "useGradient")) ?? false,
            Revert = baseRevert, Fahrenheit = fahr, PosX = r.X, PosY = r.Y,
            MData = MDataBack(mdata ?? MapUtil.ToElement(new JsonObject()), key, sub, queueLen, showUnit),
            LineColor = MapUtil.ColorBack(r.LineColor, MapUtil.Get(legacy, "colors", "LineColor"), "#FFFFFF"),
            FillColor = MapUtil.ColorBack(r.FillColor, MapUtil.Get(legacy, "colors", "FillColor"), "#40FFFFFF"),
            BorderColor = MapUtil.ColorBack(r.BorderColor, MapUtil.Get(legacy, "colors", "BorderColor"), "#FFFFFF"),
            LineWidth = r.LineWidth,
            RollDirection = r.NewestSide == "right",
            Width = r.Width,
            Height = r.Height,
            MaxValue = maxValue,
            BorderWidth = r.BorderWidth,
            ColumnWidth = column,
            Coefficient = r.Scale is double sc ? (float)sc : 0f,
        };
    }
}
