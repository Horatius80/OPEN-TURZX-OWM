// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
namespace OpenTurzx.Editor;

// S11 4.3 time scrub: preview-only clock override (S03 3.9, 3.10). Never stored in the theme.
public sealed class TimeScrub
{
    public DateTime? Override { get; private set; }

    public bool IsOverridden => Override.HasValue;

    // Clock used by the preview: the override when set, otherwise real local time.
    public DateTime Resolve(DateTime realNow) => Override ?? realNow;

    public void Set(DateTime localTime) => Override = localTime;

    // Step buttons: +-1 min, +-1 h, +-1 day. Steps from the override, or from real time when none.
    public void Step(TimeSpan delta) => Override = (Override ?? DateTime.Now) + delta;

    // "Now" resets to real time.
    public void Now() => Override = null;
}
