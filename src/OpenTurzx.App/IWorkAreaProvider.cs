// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.Windows;

namespace OpenTurzx.App;

// S09 WIN-FIT (A26b) RED stub: compile-only seam. Returns the monitor work area in DIP for the window's monitor.
public interface IWorkAreaProvider
{
    Rect WorkArea { get; }
}
