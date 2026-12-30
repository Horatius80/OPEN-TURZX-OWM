// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using OpenTurzx.Core.Frames;
using OpenTurzx.Core.Render;
using OpenTurzx.Core.Transports;

namespace OpenTurzx.BootService;

// Minimal Win32 GDI+ Flat API bindings (gdiplus.dll built into Windows; zero WinForms/WPF runtime dependency).
internal static unsafe class GdipNative
{
    internal const int PixelFormat32bppArgb = 0x0026200A;
    internal const uint ImageLockModeRead = 1;
    internal const uint ImageLockModeWrite = 2;
    internal const int UnitPixel = 2;
    internal const int TextRenderingHintAntiAliasGridFit = 4;
    internal const int StringFormatFlagsNoWrap = 0x00001000;
    internal const int StringFormatFlagsMeasureTrailingSpaces = 0x00000800;

    internal static readonly Guid JpegEncoderClsid = new("557cf401-1a04-11d3-9a73-0000f81ef32e");
    internal static readonly Guid PngEncoderClsid = new("557cf406-1a04-11d3-9a73-0000f81ef32e");

    private static readonly object InitGate = new();
    private static IntPtr _token;

    internal static void EnsureStarted()
    {
        if (_token != IntPtr.Zero) return;
        lock (InitGate)
        {
            if (_token != IntPtr.Zero) return;
            var input = new GdiplusStartupInput { GdiplusVersion = 1 };
            GdiplusStartup(out _token, ref input, IntPtr.Zero);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct GdiplusStartupInput
    {
        public uint GdiplusVersion;
        public IntPtr DebugEventCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectI { public int X, Y, Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RectF { public float X, Y, Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapData
    {
        public uint Width;
        public uint Height;
        public int Stride;
        public int PixelFormat;
        public IntPtr Scan0;
        public IntPtr Reserved;
    }

    [DllImport("gdiplus.dll")] internal static extern int GdiplusStartup(out IntPtr token, ref GdiplusStartupInput input, IntPtr output);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateBitmapFromStream(IntPtr stream, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetImageWidth(IntPtr image, out uint width);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetImageHeight(IntPtr image, out uint height);
    [DllImport("gdiplus.dll")] internal static extern int GdipBitmapLockBits(IntPtr bitmap, ref RectI rect, uint flags, int format, out BitmapData locked);
    [DllImport("gdiplus.dll")] internal static extern int GdipBitmapUnlockBits(IntPtr bitmap, ref BitmapData locked);
    [DllImport("gdiplus.dll")] internal static extern int GdipDisposeImage(IntPtr image);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetImageGraphicsContext(IntPtr image, out IntPtr graphics);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteGraphics(IntPtr graphics);
    [DllImport("gdiplus.dll")] internal static extern int GdipGraphicsClear(IntPtr graphics, uint argb);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetTextRenderingHint(IntPtr graphics, int hint);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipCreateFontFamilyFromName(string name, IntPtr fontCollection, out IntPtr fontFamily);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteFontFamily(IntPtr fontFamily);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateFont(IntPtr fontFamily, float emSize, int style, int unit, out IntPtr font);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteFont(IntPtr font);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateSolidFill(uint argb, out IntPtr brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteBrush(IntPtr brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipStringFormatGetGenericTypographic(out IntPtr format);
    [DllImport("gdiplus.dll")] internal static extern int GdipSetStringFormatFlags(IntPtr format, int flags);
    [DllImport("gdiplus.dll")] internal static extern int GdipDeleteStringFormat(IntPtr format);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipMeasureString(IntPtr graphics, string str, int length, IntPtr font, ref RectF layoutRect, IntPtr format, out RectF boundingBox, out int codepoints, out int lines);
    [DllImport("gdiplus.dll", CharSet = CharSet.Unicode)] internal static extern int GdipDrawString(IntPtr graphics, string str, int length, IntPtr font, ref RectF layoutRect, IntPtr format, IntPtr brush);
    [DllImport("gdiplus.dll")] internal static extern int GdipSaveImageToStream(IntPtr image, IntPtr stream, ref Guid clsidEncoder, IntPtr encoderParams);

    [DllImport("shlwapi.dll")] internal static extern IntPtr SHCreateMemStream(byte[]? pInit, uint cbInit);
    [DllImport("ole32.dll")] internal static extern int CreateStreamOnHGlobal(IntPtr hGlobal, bool fDeleteOnRelease, out IntPtr ppstm);
    [DllImport("ole32.dll")] internal static extern int GetHGlobalFromStream(IntPtr pstm, out IntPtr phglobal);
    [DllImport("kernel32.dll")] internal static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll")] internal static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll")] internal static extern nuint GlobalSize(IntPtr hMem);

    internal static Bgra32Image ReadBitmapToBgra32(IntPtr bmp)
    {
        GdipGetImageWidth(bmp, out uint uw);
        GdipGetImageHeight(bmp, out uint uh);
        int w = (int)uw, h = (int)uh;
        var pixels = new uint[w * h];
        var rect = new RectI { X = 0, Y = 0, Width = w, Height = h };
        if (GdipBitmapLockBits(bmp, ref rect, ImageLockModeRead, PixelFormat32bppArgb, out var data) == 0)
        {
            try
            {
                int stride = data.Stride;
                var row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * stride, row, 0, row.Length);
                    Buffer.BlockCopy(row, 0, pixels, y * w * 4, row.Length);
                }
            }
            finally { GdipBitmapUnlockBits(bmp, ref data); }
        }
        return new Bgra32Image(w, h, pixels);
    }

    internal static byte[] SaveBgra32ToBytes(Bgra32Image image, Guid encoderClsid)
    {
        EnsureStarted();
        if (GdipCreateBitmapFromScan0(image.Width, image.Height, 0, PixelFormat32bppArgb, IntPtr.Zero, out IntPtr bmp) != 0 || bmp == IntPtr.Zero)
            return Array.Empty<byte>();
        try
        {
            var rect = new RectI { X = 0, Y = 0, Width = image.Width, Height = image.Height };
            if (GdipBitmapLockBits(bmp, ref rect, ImageLockModeWrite, PixelFormat32bppArgb, out var data) == 0)
            {
                try
                {
                    int stride = data.Stride;
                    var row = new byte[image.Width * 4];
                    for (int y = 0; y < image.Height; y++)
                    {
                        Buffer.BlockCopy(image.Pixels, y * image.Width * 4, row, 0, row.Length);
                        Marshal.Copy(row, 0, data.Scan0 + y * stride, row.Length);
                    }
                }
                finally { GdipBitmapUnlockBits(bmp, ref data); }
            }

            if (CreateStreamOnHGlobal(IntPtr.Zero, true, out IntPtr stm) != 0 || stm == IntPtr.Zero)
                return Array.Empty<byte>();
            try
            {
                var clsid = encoderClsid;
                if (GdipSaveImageToStream(bmp, stm, ref clsid, IntPtr.Zero) != 0) return Array.Empty<byte>();
                if (GetHGlobalFromStream(stm, out IntPtr hGlobal) != 0 || hGlobal == IntPtr.Zero) return Array.Empty<byte>();
                int len = (int)GlobalSize(hGlobal);
                if (len <= 0) return Array.Empty<byte>();
                IntPtr ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero) return Array.Empty<byte>();
                try
                {
                    var buf = new byte[len];
                    Marshal.Copy(ptr, buf, 0, len);
                    return buf;
                }
                finally { GlobalUnlock(hGlobal); }
            }
            finally { Marshal.Release(stm); }
        }
        finally { GdipDisposeImage(bmp); }
    }
}

// Session-0-safe GDI+ image decoder (zero WinForms/WPF dependency).
internal sealed class GdiImageDecoder : IImageDecoder
{
    public Bgra32Image Decode(string assetName, byte[] bytes)
    {
        GdipNative.EnsureStarted();
        IntPtr stm = GdipNative.SHCreateMemStream(bytes, (uint)bytes.Length);
        if (stm == IntPtr.Zero) throw new InvalidOperationException("SHCreateMemStream failed.");
        try
        {
            if (GdipNative.GdipCreateBitmapFromStream(stm, out IntPtr bmp) != 0 || bmp == IntPtr.Zero)
                throw new InvalidOperationException("GdipCreateBitmapFromStream failed.");
            try { return GdipNative.ReadBitmapToBgra32(bmp); }
            finally { GdipNative.GdipDisposeImage(bmp); }
        }
        finally { Marshal.Release(stm); }
    }
}

// Session-0-safe GDI+ text rasterizer for the standby clock & date (zero WinForms/WPF dependency).
internal sealed class GdiTextRasterizer : ITextRasterizer
{
    public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) =>
        Draw(text, family, sizePx, argb, bold: false);

    public Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold)
    {
        if (string.IsNullOrEmpty(text)) return null;
        GdipNative.EnsureStarted();
        float px = (float)Math.Clamp(sizePx, 6.0, 240.0);
        int style = bold ? 1 : 0; // FontStyleBold = 1, Regular = 0

        IntPtr fam = IntPtr.Zero;
        if (GdipNative.GdipCreateFontFamilyFromName(string.IsNullOrWhiteSpace(family) ? "Segoe UI" : family, IntPtr.Zero, out fam) != 0 || fam == IntPtr.Zero)
            if (GdipNative.GdipCreateFontFamilyFromName("Segoe UI", IntPtr.Zero, out fam) != 0 || fam == IntPtr.Zero)
                return null;
        try
        {
            if (GdipNative.GdipCreateFont(fam, px, style, GdipNative.UnitPixel, out IntPtr font) != 0 || font == IntPtr.Zero)
                return null;
            try
            {
                GdipNative.GdipStringFormatGetGenericTypographic(out IntPtr sf);
                if (sf != IntPtr.Zero)
                    GdipNative.GdipSetStringFormatFlags(sf, GdipNative.StringFormatFlagsNoWrap | GdipNative.StringFormatFlagsMeasureTrailingSpaces);
                try
                {
                    int w, h;
                    if (GdipNative.GdipCreateBitmapFromScan0(1, 1, 0, GdipNative.PixelFormat32bppArgb, IntPtr.Zero, out IntPtr probe) != 0 || probe == IntPtr.Zero)
                        return null;
                    try
                    {
                        GdipNative.GdipGetImageGraphicsContext(probe, out IntPtr pg);
                        try
                        {
                            GdipNative.GdipSetTextRenderingHint(pg, GdipNative.TextRenderingHintAntiAliasGridFit);
                            var layout = new GdipNative.RectF { X = 0, Y = 0, Width = 10000f, Height = 10000f };
                            GdipNative.GdipMeasureString(pg, text, text.Length, font, ref layout, sf, out var box, out _, out _);
                            w = Math.Max(1, (int)Math.Ceiling(box.Width) + 4);
                            h = Math.Max(1, (int)Math.Ceiling(box.Height) + 2);
                        }
                        finally { if (pg != IntPtr.Zero) GdipNative.GdipDeleteGraphics(pg); }
                    }
                    finally { GdipNative.GdipDisposeImage(probe); }

                    if (GdipNative.GdipCreateBitmapFromScan0(w, h, 0, GdipNative.PixelFormat32bppArgb, IntPtr.Zero, out IntPtr bmp) != 0 || bmp == IntPtr.Zero)
                        return null;
                    try
                    {
                        GdipNative.GdipGetImageGraphicsContext(bmp, out IntPtr g);
                        try
                        {
                            GdipNative.GdipGraphicsClear(g, 0x00000000u);
                            GdipNative.GdipSetTextRenderingHint(g, GdipNative.TextRenderingHintAntiAliasGridFit);
                            GdipNative.GdipCreateSolidFill(argb, out IntPtr brush);
                            try
                            {
                                var rect = new GdipNative.RectF { X = 2f, Y = 1f, Width = w, Height = h };
                                GdipNative.GdipDrawString(g, text, text.Length, font, ref rect, sf, brush);
                            }
                            finally { if (brush != IntPtr.Zero) GdipNative.GdipDeleteBrush(brush); }
                        }
                        finally { if (g != IntPtr.Zero) GdipNative.GdipDeleteGraphics(g); }
                        return GdipNative.ReadBitmapToBgra32(bmp);
                    }
                    finally { GdipNative.GdipDisposeImage(bmp); }
                }
                finally { if (sf != IntPtr.Zero) GdipNative.GdipDeleteStringFormat(sf); }
            }
            finally { GdipNative.GdipDeleteFont(font); }
        }
        finally { GdipNative.GdipDeleteFontFamily(fam); }
    }
}

internal sealed class GdiJpegEncoder : IJpegEncoder
{
    public byte[] Encode(Bgra32Image image, int quality) =>
        GdipNative.SaveBgra32ToBytes(image, GdipNative.JpegEncoderClsid);
}

internal sealed class GdiPngEncoder : IPngEncoder
{
    public byte[] Encode(Bgra32Image image) =>
        GdipNative.SaveBgra32ToBytes(image, GdipNative.PngEncoderClsid);
}
