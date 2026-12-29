// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

#nullable disable
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace OpenTurzx.App.Editor.Infrastructure
{
    /// <summary>null/empty string -> Collapsed (ConverterParameter=inv inverts).</summary>
    public sealed class NullToVisibility : IValueConverter
    {
        public object Convert(object v, Type t, object p, CultureInfo c)
        {
            bool inv = p as string == "inv";
            bool has = v != null && !(v is string && ((string)v).Length == 0);
            return (has ^ inv) ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object v, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
    }
}
