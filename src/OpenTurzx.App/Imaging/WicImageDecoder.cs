// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.Core.Render;

namespace OpenTurzx.App.Imaging;

// S03 image assets over WIC (S12 D12). First frame only; any failure -> InvalidDataException.
public sealed class WicImageDecoder : IImageDecoder
{
    public Bgra32Image Decode(string assetName, byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            BitmapSource conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
            int w = conv.PixelWidth, h = conv.PixelHeight;
            if (w <= 0 || h <= 0) throw new InvalidDataException("empty image");
            var raw = new byte[w * 4 * h];
            conv.CopyPixels(raw, w * 4, 0);
            var px = new uint[w * h];
            for (int i = 0; i < px.Length; i++) px[i] = BitConverter.ToUInt32(raw, i * 4);
            return new Bgra32Image(w, h, px);
        }
        catch (InvalidDataException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidDataException("Cannot decode image '" + assetName + "'.", ex);
        }
    }
}
