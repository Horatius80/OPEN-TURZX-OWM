// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO.Compression;
using System.Globalization;
using System.Text.Json;

namespace OpenTurzx.Core.OpenTheme;

// .otheme loader (spec S03 sec 1, 2, 6, 6.1): zip guard, bounded reads, strict typing, error codes.
public static class OpenThemeLoader
{
    /// <summary>Reads an extracted theme folder (<dir>\theme.json + assets\) with the same validation as Load (S08 sec 5.1).</summary>
    public static OpenThemeDocument LoadFolder(string dir)
    {
        ArgumentNullException.ThrowIfNull(dir);
        // Repack into an in-memory zip so the zip-path validation (guard, limits, codes) is shared, not duplicated.
        var ms = new MemoryStream();
        try
        {
            string full = Path.GetFullPath(dir);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (string f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(full, f).Replace('\\', '/');
                    ZipArchiveEntry e = zip.CreateEntry(rel, CompressionLevel.NoCompression);
                    using Stream o = e.Open();
                    using FileStream i = File.OpenRead(f);
                    i.CopyTo(o);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OpenThemeLoadException("E-ZIP", "theme folder could not be read: " + ex.Message);
        }
        ms.Position = 0;
        return Load(ms);
    }

    /// <summary>Reads a .otheme zip (sec 1) and returns the parsed theme.json model with defaults applied (sec 2).</summary>
    public static OpenThemeDocument Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        bool parsePhase = false;
        try { return LoadCore(stream, ref parsePhase); }
        catch (OpenThemeLoadException) { throw; }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw parsePhase
                ? new OpenThemeLoadException("E-JSON", "theme.json could not be processed: " + ex.Message, "theme.json")
                : new OpenThemeLoadException("E-ZIP", "zip archive could not be read: " + ex.Message);
        }
        finally { _at = "$"; }
    }

    /// <summary>Parses one element object with the sec 2 defaults applied (no asset checks). Used by the editor (clipboard, add).</summary>
    public static OpenElement ParseElement(JsonElement element)
    {
        try { return ReadElement(element, 0, new List<OpenThemeWarning>()); }
        finally { _at = "$"; }
    }

    /// <summary>New element of a known kind with the sec 2 defaults; null for an unknown kind. Required string properties are empty.</summary>
    public static OpenElement? CreateDefault(string kind, string id)
    {
        if (kind is not ("image" or "video" or "label" or "ring" or "bar" or "chart" or "hand" or "needle" or "datetime" or "weather")) return null;
        string json = JsonSerializer.Serialize(new Dictionary<string, string> { ["kind"] = kind, ["id"] = id });
        if (kind is "image" or "hand") json = json.Replace("}", ",\"source\":\"\",\"part\":\"hour\"}");
        using JsonDocument seed = JsonDocument.Parse(json);
        OpenElement el = ParseElement(seed.RootElement);
        using JsonDocument minimal = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, string> { ["kind"] = kind, ["id"] = id }));
        el.Raw = minimal.RootElement.Clone();
        return el;
    }

    [ThreadStatic] private static string? _at;

    private static OpenThemeLoadException TypeErr(string name) =>
        new("E-TYPE", "wrong type for '" + name + "'", (_at ?? "$") + "." + name);

    private static OpenThemeLoadException RangeErr(string name) =>
        new("E-RANGE", "number out of range for '" + name + "'", (_at ?? "$") + "." + name);

    private static OpenThemeDocument LoadCore(Stream stream, ref bool parsePhase)
    {
        _at = "$";
        byte[] jsonBytes;
        ZipArchive zip;
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true); }
        catch (Exception ex) { throw new OpenThemeLoadException("E-ZIP", "not a valid zip: " + ex.Message); }
        using (zip)
        {
            OpenThemeZipGuard.CheckArchive(zip);
            ZipArchiveEntry entry = zip.GetEntry("theme.json")
                ?? throw new OpenThemeLoadException("E-NOJSON", "theme.json missing", "theme.json");
            try
            {
                if (entry.Length > OpenThemeZipGuard.MaxThemeJsonBytes) throw new OpenThemeLoadException("E-LIMIT", "theme.json larger than 4 MB", "theme.json");
                jsonBytes = OpenThemeZipGuard.ReadBounded(entry, OpenThemeZipGuard.MaxThemeJsonBytes);
            }
            catch (OpenThemeLoadException) { throw; }
            catch (Exception ex) { throw new OpenThemeLoadException("E-ZIP", "cannot read theme.json: " + ex.Message, "theme.json"); }

        JsonDocument doc;
        parsePhase = true;
        try { doc = JsonDocument.Parse(jsonBytes.AsMemory(jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF ? 3 : 0), new JsonDocumentOptions { MaxDepth = 32 }); }   // skip UTF-8 BOM
        catch (JsonException ex) { throw new OpenThemeLoadException("E-JSON", "theme.json is not valid JSON: " + ex.Message, "theme.json"); }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new OpenThemeLoadException("E-ROOT", "theme.json root must be an object", "$");
            var warnings = new List<OpenThemeWarning>();

            string version = Str(root, "schemaVersion", null) ?? throw new OpenThemeLoadException("E-VERSION", "schemaVersion missing", "$.schemaVersion");
            string[] parts = version.Split('.');
            if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor))
                throw new OpenThemeLoadException("E-VERSION", "schemaVersion malformed", "$.schemaVersion");
            if (major != 1) throw new OpenThemeLoadException("E-VERSION", "unsupported schema major " + major, "$.schemaVersion");
            if (minor > 0) warnings.Add(new OpenThemeWarning("W-VERSION", "higher minor version " + version, "$.schemaVersion"));

            if (Obj(root, "canvas") is not JsonElement canvas) throw new OpenThemeLoadException("E-REQUIRED", "canvas missing", "$.canvas");
            _at = "$.canvas";
            if (NullableInt(canvas, "width") is not int cw) throw new OpenThemeLoadException("E-REQUIRED", "canvas.width missing", "$.canvas.width");
            if (NullableInt(canvas, "height") is not int ch) throw new OpenThemeLoadException("E-REQUIRED", "canvas.height missing", "$.canvas.height");
            _at = "$";
            if (cw < 64 || cw > 4096) throw new OpenThemeLoadException("E-RANGE", "canvas.width out of range 64..4096", "$.canvas.width");
            if (ch < 64 || ch > 4096) throw new OpenThemeLoadException("E-RANGE", "canvas.height out of range 64..4096", "$.canvas.height");
            if (!root.TryGetProperty("elements", out JsonElement els) || els.ValueKind == JsonValueKind.Null)
                throw new OpenThemeLoadException("E-REQUIRED", "elements missing", "$.elements");
            if (els.ValueKind != JsonValueKind.Array) throw TypeErr("elements");
            if (els.GetArrayLength() > 512) throw new OpenThemeLoadException("E-COUNT", "more than 512 elements", "$.elements");

            string background = Str(root, "background", "#000000")!;
            if (!IsColor(background)) throw new OpenThemeLoadException("E-COLOR", "bad colour syntax: " + background, "$.background");

            var elements = new List<OpenElement>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int i = 0;
            foreach (JsonElement e in els.EnumerateArray())
            {
                OpenElement el = ReadElement(e, i++, warnings);
                if (Str(e, "id", null) is string id && !ids.Add(id))
                    throw new OpenThemeLoadException("E-DUPID", "duplicate id '" + id + "'", $"$.elements[{i - 1}].id");
                elements.Add(el);
            }

            var layers = new List<OpenLayer>();
            if (root.TryGetProperty("layers", out JsonElement layersEl) && layersEl.ValueKind == JsonValueKind.Array)
            {
                int li = 0;
                int pos = -1;
                var layerIds = new HashSet<string>(StringComparer.Ordinal);
                // Ids written in the file: a renamed duplicate must not take one of them.
                var declared = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement le in layersEl.EnumerateArray())
                {
                    if (le.ValueKind == JsonValueKind.Object && le.TryGetProperty("id", out JsonElement idEl)
                        && idEl.ValueKind == JsonValueKind.String) declared.Add(idEl.GetString()!);
                }
                foreach (JsonElement le in layersEl.EnumerateArray())
                {
                    pos++;
                    if (le.ValueKind != JsonValueKind.Object)
                    {
                        warnings.Add(new OpenThemeWarning("W-LAYER", "layer entry is not an object, skipped", $"$.layers[{pos}]"));
                        continue;
                    }
                    _at = $"$.layers[{li++}]";
                    string lid = Str(le, "id", null) ?? $"layer-{li}";
                    if (!layerIds.Add(lid))
                    {
                        string taken = lid;
                        for (int suffix = 2; declared.Contains(lid = taken + "-" + suffix) || !layerIds.Add(lid); suffix++) { }
                        warnings.Add(new OpenThemeWarning("W-LAYER", $"duplicate layer id '{taken}', renamed to '{lid}'", $"$.layers[{pos}].id"));
                    }
                    layers.Add(new OpenLayer
                    {
                        Id = lid,
                        Name = Str(le, "name", "")!,
                        Visible = Bool(le, "visible", true),
                        Locked = Bool(le, "locked", false),
                        Collapsed = Bool(le, "collapsed", false),
                        IsBackground = Bool(le, "isBackground", false),
                    });
                }
                _at = "$";
            }

            var meta = new Dictionary<string, JsonElement>();
            if (Obj(root, "meta") is JsonElement m)
                foreach (JsonProperty p in m.EnumerateObject()) meta[p.Name] = p.Value.Clone();

            var result = new OpenThemeDocument
            {
                SchemaVersion = version,
                Name = Str(root, "name", "Untitled")!,
                Author = Str(root, "author", "")!,
                Canvas = new OpenCanvas { Width = cw, Height = ch },
                Background = background,
                RefreshMs = Clamped(root, "refreshMs", 1000, 100, 60000, warnings),
                VideoFrameRate = Clamped(root, "videoFrameRate", 0, 0, 60, warnings),
                Preview = Str(root, "preview", null),
                Layers = layers,
                Elements = elements,
                Meta = meta,
                Warnings = warnings,
                Raw = root.Clone(),
            };
            parsePhase = false;
            CheckAssets(zip, result);
            result.Assets = ReadAssets(zip);
            if (elements.Count(x => x is OpenVideoElement && x.Visible) > 1)
                warnings.Add(new OpenThemeWarning("W-VIDEO", "more than one active video element; first one wins", "$.elements"));
            return result;
        }
        }
    }

    private static IReadOnlyDictionary<string, byte[]> ReadAssets(ZipArchive zip)
    {
        var map = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            if (e.FullName == "theme.json" || e.FullName.EndsWith('/')) continue;
            byte[] data;
            try { data = OpenThemeZipGuard.ReadBounded(e, Math.Min(OpenThemeZipGuard.MaxEntryBytes, OpenThemeZipGuard.MaxTotalBytes - total)); }
            catch (OpenThemeLoadException) { throw; }
            catch (Exception ex) { throw new OpenThemeLoadException("E-ZIP", "cannot read entry: " + ex.Message, e.FullName); }
            total += data.Length;
            map[e.FullName] = data;
        }
        return new Dictionary<string, byte[]>(map, StringComparer.Ordinal);
    }

    private static void CheckAssets(ZipArchive zip, OpenThemeDocument d)
    {
        var refs = new List<(string Path, string Json, bool Image)>();
        void Add(string? r, string json, bool image) { if (r is not null) refs.Add((r, json, image)); }
        Add(d.Preview, "$.preview", true);
        for (int i = 0; i < d.Elements.Count; i++)
        {
            string at = $"$.elements[{i}]";
            switch (d.Elements[i])
            {
                case OpenImageElement im: Add(im.Source, at + ".source", true); break;
                // Editor Add > Clock writes hand elements before any image is picked; an empty source is not an asset reference (T572).
                case OpenHandElement h: if (h.Source.Length > 0) Add(h.Source, at + ".source", true); break;
                case OpenNeedleElement nd: if (nd.NeedleStyle == "custom" && nd.Source.Length > 0) Add(nd.Source, at + ".source", true); break;
                case OpenVideoElement v: Add(v.Source, at + ".source", false); Add(v.Still, at + ".still", true); break;
                case OpenLabelElement l: Add(l.Font.FontAsset, at + ".font.fontAsset", false); break;
                case OpenDateTimeElement t: Add(t.Font.FontAsset, at + ".font.fontAsset", false); break;
                case OpenWeatherElement w: Add(w.Font.FontAsset, at + ".font.fontAsset", false); break;
            }
        }
        foreach ((string path, string json, bool _) in refs)
            if (!OpenThemeZipGuard.IsSafePath(path)) throw new OpenThemeLoadException("E-PATH", "unsafe asset reference", json);
        foreach ((string path, string json, bool _) in refs)
            if (zip.GetEntry(path) is null) throw new OpenThemeLoadException("E-ASSET", "asset entry missing: " + path, json);
        foreach ((string path, string _, bool image) in refs)
            if (image) OpenThemeZipGuard.CheckImage(zip.GetEntry(path)!);
    }

    private static void CheckColors(OpenElement el, int index)
    {
        string at = $"$.elements[{index}]";
        void C(string? v, string name) { if (v is not null && !IsColor(v)) throw new OpenThemeLoadException("E-COLOR", "bad colour syntax: " + v, at + "." + name); }
        void G(OpenGradient? g, string name) { if (g is not null) C(g.To, name + ".to"); }
        void Th(OpenThresholds? th) { if (th is not null) { C(th.WarnColor, "thresholds.warnColor"); C(th.CritColor, "thresholds.critColor"); } }
        void F(OpenFont f) { C(f.Color, "font.color"); G(f.Gradient, "font.gradient"); }
        switch (el)
        {
            case OpenLabelElement l: F(l.Font); break;
            case OpenDateTimeElement t: F(t.Font); break;
            case OpenWeatherElement w: F(w.Font); if (!string.IsNullOrEmpty(w.IconColor)) C(w.IconColor, "iconColor"); break;
            case OpenRingElement r: C(r.FillColor, "fillColor"); C(r.TrackColor, "trackColor"); G(r.Gradient, "gradient"); Th(r.Thresholds); break;
            case OpenBarElement b: C(b.FillColor, "fillColor"); C(b.TrackColor, "trackColor"); G(b.Gradient, "gradient"); Th(b.Thresholds); break;
            case OpenChartElement c: C(c.LineColor, "lineColor"); C(c.FillColor, "fillColor"); C(c.BorderColor, "borderColor"); break;
            case OpenNeedleElement nd:
                C(nd.NeedleColor, "needleColor"); C(nd.AccentColor, "accentColor");
                C(nd.DialColor, "dialColor"); C(nd.DialBorderColor, "dialBorderColor"); C(nd.DialTickColor, "dialTickColor");
                Th(nd.Thresholds);
                break;
        }
    }

    private static OpenElement ReadElement(JsonElement e, int index, List<OpenThemeWarning> warnings)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new OpenThemeLoadException("E-TYPE", $"element {index} is not an object", $"$.elements[{index}]");
        _at = $"$.elements[{index}]";
        string kind = Str(e, "kind", null) ?? throw new OpenThemeLoadException("E-REQUIRED", $"element {index}: kind missing", $"$.elements[{index}].kind");
        OpenElement el;
        switch (kind)
        {
            case "image":
                el = new OpenImageElement { Source = Req(e, "source", index), Width = Int(e, "width", 0), Height = Int(e, "height", 0) };
                break;
            case "video":
                el = new OpenVideoElement
                {
                    Source = Str(e, "source", null), Still = Str(e, "still", null), ExternalPath = Str(e, "externalPath", null),
                    Fit = Str(e, "fit", "cover")!, CropX = Int(e, "cropX", 0), CropY = Int(e, "cropY", 0),
                    CropW = Int(e, "cropW", 0), CropH = Int(e, "cropH", 0), Turn = Int(e, "turn", 0),
                    PortraitMode = Bool(e, "portraitMode", false),
                };
                break;
            case "label":
                el = new OpenLabelElement { Text = Str(e, "text", "")!, Font = Font(e), Width = Int(e, "width", 0) };
                break;
            case "ring":
                el = new OpenRingElement
                {
                    Diameter = Int(e, "diameter", 200), Thickness = Int(e, "thickness", 20),
                    StartAngle = Num(e, "startAngle", 0), Sweep = Num(e, "sweep", 360),
                    Reverse = Bool(e, "reverse", false), RoundCaps = Bool(e, "roundCaps", false),
                    TrackVisible = Bool(e, "trackVisible", true),
                    FillColor = Str(e, "fillColor", "#800080")!, TrackColor = Str(e, "trackColor", "#D3D3D3")!,
                    FillAlpha = Int(e, "fillAlpha", 255), TrackAlpha = Int(e, "trackAlpha", 255),
                    Gradient = Gradient(e, "gradient"), Border = Bool(e, "border", false),
                    Segments = Obj(e, "segments") is JsonElement rs
                        ? new OpenRingSegments { Arc = Num(rs, "arc", 0), Gap = Num(rs, "gap", 0) } : null,
                    Thresholds = Thresholds(e),
                };
                break;
            case "bar":
                el = new OpenBarElement
                {
                    Direction = Str(e, "direction", "ltr")!, Length = Int(e, "length", 200), Thickness = Int(e, "thickness", 30),
                    CornerRadius = Int(e, "cornerRadius", 0), BorderWidth = Int(e, "borderWidth", 1), KnobSize = Int(e, "knobSize", 0),
                    TrackVisible = Bool(e, "trackVisible", true), TrackFilled = Bool(e, "trackFilled", true),
                    FillColor = Str(e, "fillColor", "#800080")!, TrackColor = Str(e, "trackColor", "#D3D3D3")!,
                    FillAlpha = Int(e, "fillAlpha", 255), TrackAlpha = Int(e, "trackAlpha", 255),
                    Gradient = Gradient(e, "gradient"),
                    Segments = Obj(e, "segments") is JsonElement bs
                        ? new OpenBarSegments { Length = Int(bs, "length", 0), Gap = Int(bs, "gap", 0) } : null,
                    Thresholds = Thresholds(e),
                };
                break;
            case "chart":
                el = new OpenChartElement
                {
                    Width = Int(e, "width", 200), Height = Int(e, "height", 100), ColumnWidth = Int(e, "columnWidth", 10),
                    Scale = NullableNum(e, "scale"),
                    NewestSide = Str(e, "newestSide", "left")!, LineColor = Str(e, "lineColor", "#FFFFFF")!,
                    FillColor = Str(e, "fillColor", "#40FFFFFF")!, BorderColor = Str(e, "borderColor", "#FFFFFF")!,
                    LineWidth = Int(e, "lineWidth", 2), BorderWidth = Int(e, "borderWidth", 0),
                };
                break;
            case "hand":
                el = new OpenHandElement
                {
                    Source = Req(e, "source", index), Part = Req(e, "part", index),
                    PivotX = Int(e, "pivotX", 0), PivotY = Int(e, "pivotY", 0),
                    AnchorX = NullableInt(e, "anchorX"), AnchorY = NullableInt(e, "anchorY"),
                    StartAngle = Num(e, "startAngle", 0), Sweep = Num(e, "sweep", 360), Smooth = Bool(e, "smooth", false),
                };
                break;
            case "needle":
                el = new OpenNeedleElement
                {
                    Diameter = Math.Clamp(Int(e, "diameter", 180), 24, 4096),
                    NeedleStyle = Str(e, "needleStyle", "classicAuto")!,
                    Source = Str(e, "source", "")!,
                    StartAngle = Num(e, "startAngle", 225),
                    Sweep = Math.Clamp(Num(e, "sweep", 270), 10, 360),
                    Reverse = Bool(e, "reverse", false),
                    NeedleColor = Str(e, "needleColor", "#FF5722")!,
                    AccentColor = Str(e, "accentColor", "#E6EDF3")!,
                    LengthPct = Math.Clamp(Int(e, "lengthPct", 82), 20, 100),
                    Width = Math.Clamp(Int(e, "width", 12), 2, 120),
                    RectAspect = Math.Clamp(Num(e, "rectAspect", 1.0), 0.2, 5.0),
                    HubSize = Math.Clamp(Int(e, "hubSize", 16), 0, 120),
                    Shadow = Bool(e, "shadow", true),
                    Thresholds = Thresholds(e),
                    DialVisible = Bool(e, "dialVisible", true),
                    DialBgStyle = Str(e, "dialBgStyle", "flat")!,
                    DialColor = Str(e, "dialColor", "#1B2028")!,
                    DialAlpha = Math.Clamp(Int(e, "dialAlpha", 220), 0, 255),
                    DialBorderWidth = Math.Clamp(Int(e, "dialBorderWidth", 2), 0, 24),
                    DialBorderColor = Str(e, "dialBorderColor", "#3A4659")!,
                    DialTickStyle = Str(e, "dialTickStyle", "lines")!,
                    DialTickColor = Str(e, "dialTickColor", "#D8E2EF")!,
                    DialTickSize = Math.Clamp(Int(e, "dialTickSize", 12), 3, 64),
                    DialUseThresholds = Bool(e, "dialUseThresholds", true),
                };
                break;
            case "datetime":
                el = new OpenDateTimeElement { Pattern = Str(e, "pattern", "HH:mm:ss")!, Font = Font(e), Width = Int(e, "width", 0) };
                break;
            case "weather":
                el = new OpenWeatherElement
                {
                    Field = Str(e, "field", "text")!, Unit = Str(e, "unit", "")!, Fahrenheit = Bool(e, "fahrenheit", false),
                    DisplayMode = Str(e, "displayMode", "text")!,
                    IconSet = Str(e, "iconSet", "modern")!,
                    IconSize = Math.Clamp(Int(e, "iconSize", 32), 8, 512),
                    IconPosition = Str(e, "iconPosition", "left")!,

                    IconTextAlign = Str(e, "iconTextAlign", "center")!,
                    IconGap = Math.Clamp(Int(e, "iconGap", 6), 0, 128),
                    IconColor = Str(e, "iconColor", "")!,
                    Format = Str(e, "format", "")!, ShowPop = Bool(e, "showPop", true),
                    Font = Font(e), Width = Int(e, "width", 0), Height = Int(e, "height", 0),
                };
                break;
            default:
                el = new OpenUnknownElement();
                warnings.Add(new OpenThemeWarning("W-KIND", $"element {index}: unknown kind '{kind}'", $"$.elements[{index}].kind"));
                break;
        }

        CheckColors(el, index);
        el.Kind = kind;
        el.Id = Str(e, "id", null) ?? "el-" + index;
        el.Title = Str(e, "title", "")!;
        el.X = Int(e, "x", 0);
        el.Y = Int(e, "y", 0);
        if (el.X is < -32768 or > 32767) throw RangeErr("x");
        if (el.Y is < -32768 or > 32767) throw RangeErr("y");
        if (el is OpenRingElement ring && (ring.Thickness < 1 || ring.Thickness > Math.Max(1, ring.Diameter))) throw RangeErr("thickness");
        if (el is OpenBarElement { KnobSize: < 0 or > 8192 }) throw RangeErr("knobSize");
        // S03 bar and chart sizes are 1..8192; 0 keeps loading (it draws nothing), a negative size makes the renderer throw.
        if (el is OpenBarElement { Length: < 0 or > 8192 }) throw RangeErr("length");
        if (el is OpenBarElement { Thickness: < 0 or > 8192 }) throw RangeErr("thickness");
        if (el is OpenChartElement { Width: < 0 or > 8192 }) throw RangeErr("width");
        if (el is OpenChartElement { Height: < 0 or > 8192 }) throw RangeErr("height");
        el.Visible = Bool(e, "visible", true);
        el.Locked = Bool(e, "locked", false);
        el.LayerId = Str(e, "layerId", null);
        el.Rotation = Num(e, "rotation", 0);
        el.Alpha = Int(e, "alpha", 255);
        el.Raw = e.Clone();
        if (Obj(e, "binding") is JsonElement b)
        {
            string? key = Str(b, "key", null);
            if (key is null) warnings.Add(new OpenThemeWarning("W-BINDING", $"element {index}: binding.key missing, element skipped", $"$.elements[{index}].binding.key"));
            else
            {
                if (key.Length > 64) throw new OpenThemeLoadException("E-STRLEN", $"element {index}: binding.key longer than 64", $"$.elements[{index}].binding.key");
                if (key.Contains('|')) throw new OpenThemeLoadException("E-SCHEMA", $"element {index}: binding.key must not contain '|'", $"$.elements[{index}].binding.key");
                el.Binding = Binding(b, key);
            }
        }
        else if (kind is "ring" or "bar" or "chart" or "needle")
            warnings.Add(new OpenThemeWarning("W-BINDING", $"element {index}: binding missing, element skipped", $"$.elements[{index}].binding"));
        return el;
    }

    private static OpenBinding Binding(JsonElement b, string key) => new()
    {
        Key = key,
        Sub = Str(b, "sub", "")!, Min = Num(b, "min", 0), Max = Num(b, "max", 100), Invert = Bool(b, "invert", false),
        Decimals = NullableInt(b, "decimals"), Unit = Str(b, "unit", null), ShowUnit = Bool(b, "showUnit", true),
        Fahrenheit = Bool(b, "fahrenheit", false), History = Int(b, "history", 10),
    };

    private static OpenFont Font(JsonElement e)
    {
        JsonElement f = Obj(e, "font") ?? default;
        bool has = f.ValueKind == JsonValueKind.Object;
        string Fs(string n, string d) => has ? Str(f, n, d)! : d;
        var fallback = new List<string>();
        if (has && !Absent(f, "fallback", out JsonElement fb))
        {
            if (fb.ValueKind != JsonValueKind.Array) throw TypeErr("font.fallback");
            foreach (JsonElement x in fb.EnumerateArray())
                fallback.Add(x.ValueKind == JsonValueKind.String ? x.GetString()! : throw TypeErr("font.fallback"));
        }
        return new OpenFont
        {
            Family = Fs("family", "Segoe UI"), Fallback = fallback, FontAsset = has ? Str(f, "fontAsset", null) : null,
            Size = has ? Int(f, "size", 24) : 24, Bold = has && Bool(f, "bold", false),
            LetterSpacing = has ? Num(f, "letterSpacing", 0) : 0, Align = Fs("align", "left"),
            Color = Fs("color", "#FFFFFF"), Gradient = has ? Gradient(f, "gradient") : null,
        };
    }

    private static OpenThresholds? Thresholds(JsonElement e) =>
        Obj(e, "thresholds") is JsonElement t ? new OpenThresholds
        {
            WarnAt = Math.Clamp(Num(t, "warnAt", 70), 0, 100),
            WarnColor = Str(t, "warnColor", "#F5AF32")!,
            CritAt = Math.Clamp(Num(t, "critAt", 85), 0, 100),
            CritColor = Str(t, "critColor", "#E85656")!,
        } : null;

    private static OpenGradient? Gradient(JsonElement e, string name) =>
        Obj(e, name) is JsonElement g ? new OpenGradient { To = Str(g, "to", "#FFFFFF")!, Direction = Str(g, "direction", null) } : null;

    private static bool Absent(JsonElement e, string name, out JsonElement v) =>
        !e.TryGetProperty(name, out v) || v.ValueKind == JsonValueKind.Null;

    private static JsonElement? Obj(JsonElement e, string name)
    {
        if (Absent(e, name, out JsonElement v)) return null;
        return v.ValueKind == JsonValueKind.Object ? v : throw TypeErr(name);
    }

    private static bool IsColor(string s)
    {
        if (s.Length != 7 && s.Length != 9) return false;
        if (s[0] != '#') return false;
        for (int k = 1; k < s.Length; k++) if (!Uri.IsHexDigit(s[k])) return false;
        return true;
    }

    private static string Req(JsonElement e, string name, int index) =>
        Str(e, name, null) ?? throw new OpenThemeLoadException("E-REQUIRED", $"element {index}: {name} missing", $"$.elements[{index}].{name}");

    private static string? Str(JsonElement e, string name, string? d)
    {
        if (Absent(e, name, out JsonElement v)) return d;
        return v.ValueKind == JsonValueKind.String ? v.GetString() : throw TypeErr(name);
    }

    private static int Clamped(JsonElement root, string name, int d, int min, int max, List<OpenThemeWarning> warnings)
    {
        int value = Int(root, name, d);
        int result = Math.Clamp(value, min, max);
        if (result != value)
            warnings.Add(new OpenThemeWarning("W-RANGE", $"{name} {value} is outside {min}..{max}, using {result}", "$." + name));
        return result;
    }

    private static int Int(JsonElement e, string name, int d) => NullableInt(e, name) ?? d;

    private static int? NullableInt(JsonElement e, string name)
    {
        if (Absent(e, name, out JsonElement v)) return null;
        if (v.ValueKind != JsonValueKind.Number) throw TypeErr(name);
        return v.TryGetInt32(out int i) ? i : throw RangeErr(name);
    }

    private static double? NullableNum(JsonElement e, string name)
    {
        if (Absent(e, name, out JsonElement v)) return null;
        if (v.ValueKind != JsonValueKind.Number) throw TypeErr(name);
        return v.TryGetDouble(out double x) && double.IsFinite(x) ? x : throw RangeErr(name);
    }

    private static double Num(JsonElement e, string name, double d) => NullableNum(e, name) ?? d;

    private static bool Bool(JsonElement e, string name, bool d)
    {
        if (Absent(e, name, out JsonElement v)) return d;
        return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw TypeErr(name);
    }
}
