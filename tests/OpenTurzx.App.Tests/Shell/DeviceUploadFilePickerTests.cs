// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using OpenTurzx.App.Shell;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

// S20 sec 5 Nahrat: the upload dialog offers all files and passes the choice (or cancel) through.
public sealed class DeviceUploadFilePickerTests
{
    private sealed class FakePicker : IFilePicker
    {
        public string? Filter;
        public string? Result;
        public string? PickFile(string filter) { Filter = filter; return Result; }
    }

    [Fact]
    public void Pick_UsesAllFilesFilter_AndReturnsChoice()
    {
        var f = new FakePicker { Result = @"C:\x\a.mp4" };
        Assert.Equal(@"C:\x\a.mp4", new DeviceUploadFilePicker(f).PickUploadFile());
        Assert.Equal("All files (*.*)|*.*", f.Filter);
    }

    [Fact]
    public void Pick_Cancel_ReturnsNull()
        => Assert.Null(new DeviceUploadFilePicker(new FakePicker()).PickUploadFile());
}
