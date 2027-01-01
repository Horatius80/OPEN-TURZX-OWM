// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

public sealed class PickedPictureLimitTests
{
    [Fact]
    public void PictureOverTheLimitIsRefused()
    {
        string path = Path.GetTempFileName();
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4)));
            using (var file = File.Create(path)) encoder.Save(file);
            long size = new FileInfo(path).Length;

            Assert.NotNull(OpenTurzx.App.MainWindow.ReadPicture(path, size));
            Assert.Null(OpenTurzx.App.MainWindow.ReadPicture(path, size - 1));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
