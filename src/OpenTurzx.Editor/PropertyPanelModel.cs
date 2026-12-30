// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Globalization;
using System.Reflection;
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Editor;

public enum PropertyFieldType { Int, Number, Bool, Text, Colour, Enum, Asset, Object }

public sealed record PropertyField(string Name, PropertyFieldType Type, double? Min, double? Max, string Value, bool Mixed, bool ReadOnly);

// E18 property panel model (S11 2.6). Names, types and ranges come from Core OpenThemeSchema (S03 sec 2).
public sealed class PropertyPanelModel(EditorDocument document, IReadOnlyList<string> selectedIds)
{
    public EditorDocument Document => document;
    public IReadOnlyList<string> SelectedIds => selectedIds;

    // True when nothing is selected: theme properties (E38).
    public bool IsThemePanel => Elements().Count == 0;

    // True for an unknown kind (read-only, S03 6).
    public bool IsReadOnly => Elements().Any(e => e is OpenUnknownElement || document.IsEffectivelyLocked(e.Id));

    public IReadOnlyList<PropertyField> Fields
    {
        get
        {
            List<OpenElement> els = Elements();
            if (els.Count == 0)
            {
                return OpenThemeSchema.Theme.Select(s => Build(s, new object[] { document.Model }, false, null)).ToList();
            }
            bool ro = IsReadOnly;
            IEnumerable<OpenPropertySpec> specs = SpecsFor(els[0]);
            for (int i = 1; i < els.Count; i++)
            {
                HashSet<string> names = SpecsFor(els[i]).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                specs = specs.Where(s => names.Contains(s.Name));
            }
            return specs.Select(s => Build(s, els.Cast<object>().ToList(), ro || s.Name == "id", els.Count == 1 ? els[0] : null)).ToList();
        }
    }

    // Ends the current edit session (picker closed, focus lost, selection changed): the next edit is a new undo step.
    public void EndEditSession() => document.History.EndEditSession();

    // One command per call; applies to every selected element (or the theme).
    public bool SetValue(string name, string value)
    {
        List<OpenElement> els = Elements();
        if (els.Count == 0)
        {
            OpenPropertySpec? ts = OpenThemeSchema.Theme.FirstOrDefault(s => s.Name == name);
            if (ts is null || !TryParse(ts, value, null, out object? tv))
            {
                return false;
            }
            var cmd = new SetThemePropertyCommand(name, tv);
            if (!cmd.CanExecute(document))
            {
                return false;
            }
            document.History.BeginEditSession("theme:" + name);
            document.Execute(cmd);
            return true;
        }
        if (IsReadOnly || name == "id")
        {
            return false;
        }
        var commands = new List<IEditorCommand>();
        bool allSame = true;
        // Track parsed values for aspect ratio calculation
        Dictionary<string, object?> parsedValues = new();
        foreach (OpenElement e in els)
        {
            OpenPropertySpec? s = SpecsFor(e).FirstOrDefault(x => x.Name == name);
            if (s is null || !TryParse(s, value, e, out object? parsed, e))
            {
                return false;
            }
            allSame &= parsed is not null && Format(Get(e, name), s.Type) == Format(parsed, s.Type);
            commands.Add(new SetPropertyCommand(e.Id, name, parsed));
            parsedValues[e.Id] = parsed;
        }
        // S15 6.5: image aspect ratio - when width/height changes, update the other dimension
        bool aspectRatioUpdated = false;
        if (els.Count == 1 && els[0] is OpenImageElement img && (name == "width" || name == "height"))
        {
            if (parsedValues.TryGetValue(img.Id, out object? newDimObj))
            {
                // Handle both int and double types (Image uses int for width/height)
                double newDim = newDimObj switch
                {
                    int i => i,
                    double d => d,
                    _ => 0
                };
                if (newDim != 0)
                {
                    double origWidth = img.Width;
                    double origHeight = img.Height;
                    double ratio = origWidth != 0 ? origWidth / origHeight : 1;
                    double newOtherDim = name == "width" ? Math.Round(newDim / ratio) : Math.Round(newDim * ratio);
                    double otherDim = name == "width" ? img.Height : img.Width;
                    if (newOtherDim != otherDim)
                    {
                        string otherPath = name == "width" ? "height" : "width";
                        // Parse the other dimension value (as int for Image)
                        OpenPropertySpec? otherSpec = SpecsFor(img).FirstOrDefault(x => x.Name == otherPath);
                        if (otherSpec is not null && TryParse(otherSpec, newOtherDim.ToString(CultureInfo.InvariantCulture), img, out object? otherParsed, img))
                        {
                            commands.Add(new SetPropertyCommand(img.Id, otherPath, otherParsed));
                            aspectRatioUpdated = true;
                        }
                    }
                }
            }
        }
        if (commands.Any(c => !c.CanExecute(document)))
        {
            return false;
        }
        // Aspect ratio updates always need to execute, even if allSame
        if (allSame && !aspectRatioUpdated)
        {
            return true;
        }
        document.History.BeginEditSession(string.Join(",", els.Select(e => e.Id)) + ":" + name);
        document.Execute(commands.Count == 1 ? commands[0] : new CompositeCommand(commands, "multi:" + name + ":" + string.Join(",", els.Select(e => e.Id))));
        return true;
    }

    private List<OpenElement> Elements() =>
        selectedIds.Select(document.Find).OfType<OpenElement>().ToList();

    private static IEnumerable<OpenPropertySpec> SpecsFor(OpenElement e)
    {
        IReadOnlyList<OpenPropertySpec>? kind = OpenThemeSchema.ForKind(e.Kind);
        return kind is null ? OpenThemeSchema.Common : OpenThemeSchema.Common.Concat(kind);
    }

    private static PropertyField Build(OpenPropertySpec s, IReadOnlyList<object> targets, bool readOnly, OpenElement? single)
    {
        string[] values = targets.Select(t => Format(Get(t, s.Name), s.Type)).ToArray();
        bool mixed = values.Distinct(StringComparer.Ordinal).Count() > 1;
        double? max = s.Max;
        if (single is not null && OpenThemeSchema.DynamicMax(single, s.Name) is double dm)
        {
            max = dm;
        }
        return new PropertyField(s.Name, Enum.Parse<PropertyFieldType>(s.Type.ToString()), s.Min, max,
            mixed ? "mixed" : values[0], mixed, readOnly || s.Type == OpenPropertyType.Object || s.ReadOnly);
    }

    private bool TryParse(OpenPropertySpec s, string value, OpenElement? owner, out object? result, OpenElement? ctx = null)
    {
        result = null;
        double? max = s.Max;
        if (ctx is not null && OpenThemeSchema.DynamicMax(ctx, s.Name) is double dm)
        {
            max = dm;
        }
        bool InRange(double d) => (s.Min is null || d >= s.Min) && (max is null || d <= max) && double.IsFinite(d);
        switch (s.Type)
        {
            case OpenPropertyType.Int:
                if (s.Nullable && value.Length == 0)
                {
                    return true;
                }
                if (!int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int i))
                {
                    return false;
                }
                if (s.Name == "font.size")
                {
                    i = Math.Clamp(i, 4, 512); // S15 P9: clamp to the S03 bounds, no error
                }
                if (!InRange(i))
                {
                    return false;
                }
                result = i;
                return true;
            case OpenPropertyType.Number:
                if (s.Nullable && value.Length == 0)
                {
                    return true;
                }
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !InRange(d))
                {
                    return false;
                }
                result = d;
                return true;
            case OpenPropertyType.Bool:
                if (!bool.TryParse(value, out bool b))
                {
                    return false;
                }
                result = b;
                return true;
            case OpenPropertyType.Colour:
                if (!IsColour(value))
                {
                    return false;
                }
                result = value;
                return true;
            case OpenPropertyType.Enum:
                if (s.Values is null || !s.Values.Contains(value, StringComparer.Ordinal))
                {
                    return false;
                }
                result = s.Name == "turn" ? int.Parse(value, CultureInfo.InvariantCulture) : value;
                return true;
            case OpenPropertyType.Text:
                if ((s.Min is double mn && value.Length < mn) || (s.Max is double mx && value.Length > mx))
                {
                    return false;
                }
                result = value.Length == 0 && s.Name == "externalPath" ? null : value;
                return true;
            case OpenPropertyType.Asset:
                if (value.Length == 0)
                {
                    bool optional = s.Name is "still" or "font.fontAsset" || (s.Name == "source" && owner is OpenVideoElement or OpenNeedleElement);
                    return optional;
                }
                if (!document.Model.Assets.ContainsKey(value))
                {
                    return false;
                }
                result = value;
                return true;
            default:
                return false;
        }
    }

    private static bool IsColour(string s)
    {
        if (s.Length is not (7 or 9) || s[0] != '#')
        {
            return false;
        }
        return s.Skip(1).All(Uri.IsHexDigit);
    }

    private static object? Get(object root, string path)
    {
        object? cur = root;
        foreach (string part in path.Split('.'))
        {
            if (cur is null)
            {
                return null;
            }
            PropertyInfo? p = cur.GetType().GetProperty(part, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            cur = p?.GetValue(cur);
        }
        return cur;
    }

    private static string Format(object? v, OpenPropertyType type) => v switch
    {
        null => "",
        bool b => b ? "true" : "false",
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        string s => s,
        OpenGradient g => g.To,
        OpenRingSegments rs => $"{rs.Arc.ToString(CultureInfo.InvariantCulture)}/{rs.Gap.ToString(CultureInfo.InvariantCulture)}",
        OpenBarSegments bs => $"{bs.Length}/{bs.Gap}",
        IEnumerable<string> list => string.Join(",", list),
        _ => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "",
    };
}
