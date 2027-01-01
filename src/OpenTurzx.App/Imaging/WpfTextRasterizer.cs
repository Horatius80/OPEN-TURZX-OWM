// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.App.Imaging;

// S03 sec 3.4 single-line text rasterizer over WPF (S12 D12). Renders on one lazily-created persistent background STA worker.
public sealed class WpfTextRasterizer : IThemeFontSource, ITextRasterizer, IShapeRasterizer, IDisposable
{
    // Test hook: counts worker threads created (incremented only at worker creation).
    internal static int ThreadsCreated;

    private readonly object _gate = new();
    private BlockingCollection<Action>? _queue;
    private Thread? _worker;
    private bool _disposed;
    private readonly WpfFontCatalog _fonts = new();

    // Theme font resolution (FontResolver); registered asset families count as installed.
    public bool IsInstalled(string family) =>
        !string.IsNullOrWhiteSpace(family) && (WpfFontCatalog.AssetFamilies.ContainsKey(family.Trim()) || _fonts.IsInstalled(family));

    public bool TryLoadAsset(string assetName, byte[] bytes, out string family) => _fonts.TryLoadAsset(assetName, bytes, out family);

    public int FontsVersion => WpfFontCatalog.AssetFamilies.Count;

    public Bgra32Image? Draw(string text, string family, double sizePx, uint argb) => Draw(text, family, sizePx, argb, false);

    public Bgra32Image? Draw(string text, string family, double sizePx, uint argb, bool bold) =>
        OnWorker(text, sizePx, () => Render(text, WpfFontCatalog.RenderFamily(family), sizePx, argb, bold));

    public Bgra32Image? DrawAnchored(string text, string family, double sizePx, uint argb, bool bold, string align) =>
        OnWorker(text, sizePx, () => GdiAnchoredText.Draw(text, WpfFontCatalog.RenderFamily(family), sizePx, argb, bold, align));

    // GDI+ only, so no worker thread.
    public Bgra32Image? DrawBar(OpenBarElement e, double rate) => GdiBar.Draw(e, rate);

    public Bgra32Image? DrawRing(OpenRingElement e, double rate) => GdiRing.Draw(e, rate);

    public Bgra32Image? DrawNeedle(OpenNeedleElement e, double rate, Bgra32Image? customImage = null) => GdiNeedle.Draw(e, rate, customImage);

    public Bgra32Image? DrawChart(OpenChartElement e, IReadOnlyList<double> samples, double scale) => GdiChart.Draw(e, samples, scale);

    public Bgra32Image? DrawWeatherIcon(string iconCode, int size, string iconSet, uint monoArgb) => GdiWeatherIcon.Draw(iconCode, size, iconSet, monoArgb);

    private Bgra32Image? OnWorker(string text, double sizePx, Func<Bgra32Image?> render)
    {
        BlockingCollection<Action> q;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (string.IsNullOrEmpty(text) || sizePx <= 0) return null;
            if (_queue is null)
            {
                var queue = _queue = new BlockingCollection<Action>();
                Interlocked.Increment(ref ThreadsCreated);
                var t = new Thread(() => { foreach (var a in queue.GetConsumingEnumerable()) a(); });
                t.SetApartmentState(ApartmentState.STA);
                t.IsBackground = true;
                t.Name = "WpfTextRasterizer";
                _worker = t;
                t.Start();
            }
            q = _queue;
        }
        Bgra32Image? result = null;
        Exception? error = null;
        using var done = new ManualResetEventSlim(false);
        try
        {
            q.Add(() =>
            {
                try { result = render(); }
                catch (Exception ex) { error = ex; }
                finally { done.Set(); }
            });
        }
        catch (InvalidOperationException) { throw new ObjectDisposedException(nameof(WpfTextRasterizer)); }
        done.Wait();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }

    public void Dispose()
    {
        Thread? w;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _queue?.CompleteAdding();
            w = _worker;
        }
        if (w != null && w != Thread.CurrentThread) w.Join(TimeSpan.FromSeconds(5));
    }

    private static Bgra32Image? Render(string text, string family, double sizePx, uint argb, bool bold)
    {
        FontFamily ff = WpfFontCatalog.TryGetAsset(family, out var folder, out string declared)
            ? new FontFamily(folder, "./#" + declared)
            : new FontFamily(family);
        var color = Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var typeface = new Typeface(ff, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, sizePx, brush, 1.0);
        ft.MaxLineCount = 1;
        int w = (int)Math.Ceiling(Math.Max(ft.WidthIncludingTrailingWhitespace, ft.Width));
        // GDI+ puts the baseline at the cell ascent below the line top; WPF adds half the extra leading above the glyphs.
        int dy = typeface.TryGetGlyphTypeface(out var gt)
            ? (int)Math.Round(ft.Baseline - gt.Baseline * sizePx, MidpointRounding.AwayFromZero)
            : 0;
        int pad = Math.Max(0, dy);
        int h = (int)Math.Ceiling(ft.Height) + Math.Max(0, -dy) + pad;
        if (w <= 0 || h <= 0) return null;
        var dv = new DrawingVisual();
        TextOptions.SetTextFormattingMode(dv, TextFormattingMode.Ideal);
        using (var dc = dv.RenderOpen()) dc.DrawText(ft, new Point(0, pad - dy));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        int stride = w * 4;
        var raw = new byte[stride * h];
        rtb.CopyPixels(raw, stride, 0);
        var px = new uint[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            byte b = raw[i * 4], g = raw[i * 4 + 1], r = raw[i * 4 + 2], a = raw[i * 4 + 3];
            if (a != 0 && a != 255)
            {
                b = (byte)Math.Min(255, (b * 255 + a / 2) / a);
                g = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                r = (byte)Math.Min(255, (r * 255 + a / 2) / a);
            }
            else if (a == 0) { b = g = r = 0; }
            px[i] = ((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b;
        }
        int topRow = 0;
        while (topRow < h && Array.FindIndex(px, topRow * w, w, p => (p >> 24) != 0) < 0) topRow++;
        int needed = topRow < h ? Math.Max(0, pad - topRow) : 0;
        int drop = pad - needed;
        if (drop == 0) return new Bgra32Image(w, h, px);
        int h2 = h - drop;
        var px2 = new uint[w * h2];
        Array.Copy(px, drop * w, px2, 0, px2.Length);
        return new Bgra32Image(w, h2, px2) { OriginY = -needed };
    }
}
