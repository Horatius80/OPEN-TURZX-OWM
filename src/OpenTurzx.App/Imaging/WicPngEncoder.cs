// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.App.Imaging;

// S02 PNG stage over WIC (S12 D12).
public sealed class WicPngEncoder : IPngEncoder
{
    public byte[] Encode(Bgra32Image image)
    {
        var bytes = new byte[image.Pixels.Length * 4];
        Buffer.BlockCopy(image.Pixels, 0, bytes, 0, bytes.Length);
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, bytes, image.Width * 4);
        bmp.Freeze();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }
}
