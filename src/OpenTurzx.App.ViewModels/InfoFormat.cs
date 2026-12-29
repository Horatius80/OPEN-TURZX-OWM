// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Globalization;

namespace OpenTurzx.App.ViewModels;

// Number helpers shared by InfoViewModel and SysInfoViewModel.
internal static class InfoFormat
{
    public static string Fmt(double v, string f) => v.ToString(f, CultureInfo.CurrentCulture);

    public static double? Num(object? raw)
    {
        if (raw is null or string or bool || raw is not IConvertible c)
        {
            return null;
        }

        try
        {
            var d = c.ToDouble(CultureInfo.InvariantCulture);
            return double.IsFinite(d) ? d : null;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }
}
