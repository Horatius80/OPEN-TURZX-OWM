// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Formats.Nrbf;
using System.Reflection.Metadata;

namespace OpenTurzx.Core.Turtheme;

/// <summary>Type allowlist for .turtheme streams (spec S04 sec 6, hardened build).</summary>
internal static class TurthemeAllowlist
{
    public const int MaxDepth = 64;
    public const int MaxRecords = 100_000;

    private static readonly HashSet<string> AppTypes = new(StringComparer.Ordinal)
    {
        "Theme", "GraphItem", "GraphImage", "GraphAnimation", "GraphArchBar", "GraphStatuBar",
        "GraphDynamicBar", "GraphLine", "GraphClock", "FontConfig", "M_Data", "TransFormInfo", "TextAlignment",
    };

    private static readonly HashSet<string> DrawingTypes = new(StringComparer.Ordinal)
    {
        "System.Drawing.Color", "System.Drawing.Rectangle", "System.Drawing.Bitmap", "System.Drawing.Point",
        "System.Drawing.Size", "System.Drawing.RectangleF", "System.Drawing.PointF", "System.Drawing.SizeF",
    };

    private static readonly HashSet<string> FrameworkAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "mscorlib", "System", "System.Core", "WindowsBase", "System.Private.CoreLib",
    };

    private static readonly HashSet<string> FrameworkTypes = new(StringComparer.Ordinal)
    {
        "System.Collections.ObjectModel.ObservableCollection`1",
        "System.Collections.ObjectModel.ObservableCollection`1+SimpleMonitor",
        "System.Collections.Generic.List`1",
        "System.Collections.Generic.Queue`1",
        "System.String", "System.Byte", "System.Boolean", "System.Int32", "System.Int64", "System.Int16",
        "System.SByte", "System.UInt16", "System.UInt32", "System.UInt64", "System.Single", "System.Double",
        "System.Char", "System.Decimal", "System.DateTime", "System.TimeSpan",
    };

    /// <summary>Throws InvalidDataException when the type name is not allowlisted.</summary>
    public static void CheckTypeName(TypeName tn)
    {
        if (tn.IsArray)
        {
            CheckTypeName(tn.GetElementType());
            return;
        }
        if (tn.IsConstructedGenericType)
        {
            CheckTypeName(tn.GetGenericTypeDefinition());
            foreach (TypeName a in tn.GetGenericArguments()) CheckTypeName(a);
            return;
        }

        string asm = tn.AssemblyName?.Name ?? "";
        string full = tn.FullName;
        bool ok;
        if (asm.Equals("UsbMonitorL", StringComparison.OrdinalIgnoreCase) || asm.Equals("lcd207", StringComparison.OrdinalIgnoreCase))
        {
            int dot = full.IndexOf('.');
            ok = dot > 0 && full.Substring(0, dot) is "UsbMonitorL" or "lcd207"
                 && AppTypes.Contains(full.Substring(dot + 1));
        }
        else if (asm.Equals("System.Drawing", StringComparison.OrdinalIgnoreCase))
            ok = DrawingTypes.Contains(full);
        else if (asm.Length == 0 || FrameworkAssemblies.Contains(asm))
            ok = FrameworkTypes.Contains(full);
        else
            ok = false;

        if (!ok) throw new InvalidDataException("Type not allowed in .turtheme: " + full);
    }
}
