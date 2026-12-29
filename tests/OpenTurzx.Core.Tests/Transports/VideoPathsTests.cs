// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.Core.Transports;
using Xunit;

namespace OpenTurzx.Core.Tests.Transports;

// S01 5.9 serial video lookup order and upload target.
public class VideoPathsTests
{
    [Fact]
    public void Lookup_NonWide_WithSd_TmpRootSd()
    {
        Assert.Equal(new[] { "/tmp/video/a.mp4", "/root/video/a.mp4", "/mnt/SDCARD/video/a.mp4" }, DeviceVideoPaths.Lookup(false, "a.mp4", true));
    }

    [Fact]
    public void Lookup_NonWide_NoSd_OmitsSd()
    {
        Assert.Equal(new[] { "/tmp/video/a.mp4", "/root/video/a.mp4" }, DeviceVideoPaths.Lookup(false, "a.mp4", false));
    }

    [Fact]
    public void Lookup_Wide_KeepsUdisk()
    {
        Assert.Equal(new[] { "/tmp/video/a.mp4", "/mnt/UDISK/video/a.mp4", "/mnt/SDCARD/video/a.mp4" }, DeviceVideoPaths.Lookup(true, "a.mp4", true));
        Assert.Equal(new[] { "/tmp/video/a.mp4", "/mnt/UDISK/video/a.mp4" }, DeviceVideoPaths.Lookup(true, "a.mp4", false));
    }

    [Fact]
    public void UploadTarget_InternalWhenNoSd_SdWhenUsable()
    {
        Assert.Equal("/root/video/a.mp4", DeviceVideoPaths.UploadTarget(false, "a.mp4", false));
        Assert.Equal("/mnt/UDISK/video/a.mp4", DeviceVideoPaths.UploadTarget(true, "a.mp4", false));
        Assert.Equal("/mnt/SDCARD/video/a.mp4", DeviceVideoPaths.UploadTarget(false, "a.mp4", true));
        Assert.Equal("/mnt/SDCARD/video/a.mp4", DeviceVideoPaths.UploadTarget(true, "a.mp4", true));
    }
}
