// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Core.Telemetry.Providers;

// S06 sec 2.x, 3.2 audio.volume seam (P-AUDIO). Scalar in 0..1 of the default render endpoint.
// Null = no default render device. Mute state is not part of the seam: a muted device still reports its level.
public interface IMasterVolume
{
    float? Scalar { get; }
}
