// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using OpenTurzx.Core.Telemetry;
using OpenTurzx.Core.Telemetry.Providers;
using OpenTurzx.Core.Telemetry.Providers.Windows;
using Xunit;

namespace OpenTurzx.Core.Tests.Telemetry;

// S06 audio.volume (RED): provider rule round(scalar x 100) over an IMasterVolume seam, plus real CoreAudio seam smoke.
// Headless, no admin, no window, no input.
public sealed class AudioVolumeTests
{
    private sealed class FakeVolume : IMasterVolume
    {
        public FakeVolume(float? scalar, bool muted = false)
        {
            Scalar = scalar;
            Muted = muted;
        }

        public float? Scalar { get; }
        // Not part of the seam; provider must ignore it (muted device still reports its level).
        public bool Muted { get; }
    }

    private static double Level(object? value) => Assert.IsType<double>(value);

    [Fact]
    public void Scalar0456_ReportsRoundedPercent46()
    {
        using var provider = new AudioVolumeProvider(new FakeVolume(0.456f));
        Assert.Equal(46.0, Level(provider.Read("audio.volume", "")));
    }

    [Fact]
    public void ScalarZero_ReportsZero()
    {
        using var provider = new AudioVolumeProvider(new FakeVolume(0.0f));
        Assert.Equal(0.0, Level(provider.Read("audio.volume", "")));
    }

    [Fact]
    public void ScalarOne_ReportsOneHundred()
    {
        using var provider = new AudioVolumeProvider(new FakeVolume(1.0f));
        Assert.Equal(100.0, Level(provider.Read("audio.volume", "")));
    }

    [Fact]
    public void Muted_StillReportsLevel()
    {
        using var provider = new AudioVolumeProvider(new FakeVolume(0.3f, muted: true));
        Assert.Equal(30.0, Level(provider.Read("audio.volume", "")));
    }

    [Fact]
    public void NoDevice_ReadsNull_StatusNullNoSensor()
    {
        using var provider = new AudioVolumeProvider(new FakeVolume(null));
        // Engine maps a null value with no error to TelemetryStatus.NullNoSensor.
        Assert.Null(provider.Read("audio.volume", ""));
    }

    [Fact]
    public void Metadata_IsNotRing0_NoAdmin_KeyAudioVolume()
    {
        using var provider = new AudioVolumeProvider(new FakeVolume(0.5f));
        Assert.False(provider.IsRing0);
        Assert.False(provider.NeedsAdmin);
        Assert.Contains(provider.Keys, k => k.Key == "audio.volume");
    }

    [Fact]
    public void CoreAudioSeam_ConstructsWithoutThrowing_ScalarNullOrInRange()
    {
        using var seam = new CoreAudioMasterVolume();
        float? scalar = seam.Scalar;
        Assert.True(scalar is null || (scalar >= 0f && scalar <= 1f), $"scalar out of range: {scalar}");
    }

    [Fact]
    public void CoreAudioSeam_DisposeReleasesComObjects_SecondDisposeSafe_ScalarNullAfter()
    {
        var seam = new CoreAudioMasterVolume();
        seam.Dispose();
        seam.Dispose();
        Assert.Null(seam.Scalar);
    }
}
