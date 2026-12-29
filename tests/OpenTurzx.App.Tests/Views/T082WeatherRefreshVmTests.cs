// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
// T082 S3a-1: weather refresh interval choices on the VM + sink contract (RED).

using System.Collections.Generic;
using System.Linq;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

public class T082WeatherRefreshVmTests
{
    private sealed class RefreshSink : IWeatherSettingsSink
    {
        public int RefreshMinutes { get; set; } = 30;
        public List<int> Saved { get; } = new();
        public void SaveKey(string apiKey) { }
        public void SaveSettings(string apiKey, string units, double lat, double lon, string label) { }
        public void SaveRefreshMinutes(int minutes) => Saved.Add(minutes);
    }

    private static WeatherViewModel Vm(RefreshSink sink) =>
        new(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService(), sink);

    [Fact]
    public void RefreshChoices_AreTheEightValuesInOrder()
    {
        var vm = Vm(new RefreshSink());
        Assert.Equal(new[] { 10, 15, 30, 60, 120, 180, 360, 720 }, vm.RefreshChoices.ToArray());
    }

    [Fact]
    public void RefreshMinutes_DefaultsTo30_WhenSinkUnset()
    {
        var vm = Vm(new RefreshSink());
        Assert.Equal(30, vm.RefreshMinutes);
    }

    [Fact]
    public void RefreshMinutes_DefaultsTo30_WithoutSink()
    {
        var vm = new WeatherViewModel(new FakeWeatherStateSource(WeatherState.NoKey), new FakeAppSettingsStore(), new FakeDialogService(), null);
        Assert.Equal(30, vm.RefreshMinutes);
    }

    [Theory]
    [InlineData(10, 10)]
    [InlineData(180, 180)]
    [InlineData(720, 720)]
    [InlineData(5, 10)]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(int.MaxValue, 720)]
    [InlineData(100, 120)]
    [InlineData(40, 30)]
    public void RefreshMinutes_LoadedFromSink_ClampedAndSnapped(int stored, int expected)
    {
        var vm = Vm(new RefreshSink { RefreshMinutes = stored });
        Assert.Equal(expected, vm.RefreshMinutes);
        Assert.Contains(vm.RefreshMinutes, vm.RefreshChoices);
    }

    [Fact]
    public void Load_DoesNotCallSaveRefreshMinutes()
    {
        var sink = new RefreshSink { RefreshMinutes = 100 };
        _ = Vm(sink).RefreshMinutes;
        Assert.Empty(sink.Saved);
    }

    [Fact]
    public void SetRefreshMinutes_CallsSinkExactlyOnce_WithValue()
    {
        var sink = new RefreshSink();
        var vm = Vm(sink);

        var result = vm.SetRefreshMinutes(120);

        Assert.True(result.Accepted);
        Assert.Equal(new[] { 120 }, sink.Saved.ToArray());
        Assert.Equal(120, vm.RefreshMinutes);
    }

    [Theory]
    [InlineData(5, 10)]
    [InlineData(99999, 720)]
    public void SetRefreshMinutes_OutOfRange_ClampsBeforeSaving(int input, int expected)
    {
        var sink = new RefreshSink();
        var vm = Vm(sink);

        vm.SetRefreshMinutes(input);

        Assert.Equal(new[] { expected }, sink.Saved.ToArray());
        Assert.Equal(expected, vm.RefreshMinutes);
    }
}
