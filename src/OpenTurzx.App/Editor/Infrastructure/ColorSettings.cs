// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;
using OpenTurzx.App.ViewModels;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>Recent colors for the session (max 16).</summary>
    public static class ColorSettings
    {
        public const int MaxRecent = 16;
        private static List<string> _recent = new List<string>();

        public static List<string> Recent => _recent;

        public static void AddRecent(string argbHex)
        {
            argbHex = argbHex.ToUpperInvariant();
            var l = _recent;
            l.Remove(argbHex);
            l.Insert(0, argbHex);
            while (l.Count > MaxRecent) l.RemoveAt(l.Count - 1);
        }
    }
}
