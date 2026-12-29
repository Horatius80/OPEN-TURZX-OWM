// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Core.Fps;

// S13 sec 9 PL6 seam: runtime facts the App status adapter (EtwFpsStatusSource) maps to FpsState. RED stub members on EtwFpsSource.
public interface IFpsRuntimeStatus
{
    FpsSessionStatus Status { get; }
    bool IsRunning { get; }
    bool HasTarget { get; }
}
