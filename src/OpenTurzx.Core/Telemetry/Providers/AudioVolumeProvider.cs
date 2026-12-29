// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Generic;
using OpenTurzx.Core.Telemetry;

namespace OpenTurzx.Core.Telemetry.Providers;

// S06 sec 2.x, 3.2 audio.volume (RED stub: no body yet). Not ring-0, safe mode OK, no admin.
// Rule: round(master scalar x 100), range 0..100; muted device still reports its level; no device = null.
public sealed class AudioVolumeProvider : ITelemetryProvider
{
    private readonly IMasterVolume _volume;

    public AudioVolumeProvider(IMasterVolume volume) => _volume = volume;

    public string Id => "audio";
    public IReadOnlyList<ProviderKey> Keys { get; } = new[] { new ProviderKey("audio.volume", 0) };
    public bool NeedsAdmin => false;
    public bool IsRing0 => false;
    public ProbeResult Probe() => new(true, "");
    public void Init() { }

    public object? Read(string key, string sub) => _volume.Scalar is { } v ? Math.Round(v * 100.0, MidpointRounding.AwayFromZero) : null;

    public void Dispose() { }
}
