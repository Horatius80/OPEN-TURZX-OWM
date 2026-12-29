// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.OpenTheme;

namespace OpenTurzx.Core.Frames;

// S02 ruling PC1: static session tick period = max(theme refreshMs (S03 3.11; S03 default 1000 when absent),
// link MinPeriodMs). No theme (black, C7) uses the S03 default refreshMs.
public static class SessionPacing
{
    public static int IntervalMs(OpenThemeDocument? theme, IDeviceLink link) => System.Math.Max(theme?.RefreshMs ?? 1000, link.MinPeriodMs);
}
