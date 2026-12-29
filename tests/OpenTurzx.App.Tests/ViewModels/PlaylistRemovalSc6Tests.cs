// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Reflection;
using System.Threading.Tasks;
using OpenTurzx.App.ViewModels;
using Xunit;

namespace OpenTurzx.App.Tests;

// S08 sec 4.5 SCOPE4 / S09 SC-6: no playlist controls. RED until the controls and DevDetail.Theme.Order are removed.
public class PlaylistRemovalSc6Tests
{
    [Theory]
    [InlineData("Set.Playback.Loop", "true")]
    [InlineData("Set.Playback.Random", "true")]
    [InlineData("Set.Playback.CycleSeconds", "60")]
    public void A45_SettingsViewModel_PlaybackControls_AreNotAccepted(string id, string value)
    {
        var vm = new SettingsViewModel(new FakeAppSettingsStore(), new FakeFpsStatusSource(FpsState.Off), new FakeDialogService());
        InputResult result = vm.TrySet(id, value);
        Assert.False(result.Accepted, id + " must not exist as a control (SC-6)");
    }

    [Fact]
    public void A45_DeviceDetailViewModel_HasNoThemeOrderProperty()
    {
        Assert.NotNull(typeof(DeviceDetailViewModel).GetProperty("ActiveThemeId", BindingFlags.Public | BindingFlags.Instance));
        PropertyInfo? order = typeof(DeviceDetailViewModel).GetProperty("ThemeOrder",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        Assert.Null(order);
    }
}
