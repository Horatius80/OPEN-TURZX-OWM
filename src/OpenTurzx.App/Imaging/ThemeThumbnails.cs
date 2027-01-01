// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenTurzx.Core.OpenTheme;
using OpenTurzx.Core.Render;

namespace OpenTurzx.App;

// S14 U10 gallery glue: placeholder thumbnail now, real render off the UI thread, frozen bitmaps, cache by path+mtime+size.
internal static class ThemeThumbnails
{
    public const int Width = 150;
    public const int Height = 110;

    // Set by the app composition when a real library exists: theme key -> theme folder path.
    public static Func<string, string?>? FolderOf { get; set; }

    // Set by the window composition: net.unitMode used by the theme pictures.
    public static Func<OpenTurzx.Core.Telemetry.NetUnitMode> NetUnitSource { get; set; } = () => OpenTurzx.Core.Telemetry.NetUnitMode.Bytes;

    // One renderer per unit mode: the renderer's own cache key has no mode. One render time, so clocks do not differ between modes.
    private static readonly Dictionary<OpenTurzx.Core.Telemetry.NetUnitMode, SharedRenderer> Renderers = new();
    private static readonly DateTime RenderTime = DateTime.Now;
    private static readonly ConcurrentDictionary<string, BitmapSource> PathCache = new(StringComparer.Ordinal);

    // Users and Retired are guarded by the lock on Renderers.
    internal sealed class SharedRenderer
    {
        public SharedRenderer(OpenTurzx.Core.Telemetry.NetUnitMode mode) => Renderer = NewRenderer(mode, Text);

        public OpenTurzx.App.Imaging.WpfTextRasterizer Text { get; } = new();
        public OpenTurzx.App.Imaging.ThemeThumbnailRenderer Renderer { get; }
        public int Users { get; set; }
        public bool Retired { get; set; }
    }

    internal static SharedRenderer Rent(OpenTurzx.Core.Telemetry.NetUnitMode mode)
    {
        lock (Renderers)
        {
            if (!Renderers.TryGetValue(mode, out var shared)) Renderers[mode] = shared = new SharedRenderer(mode);
            shared.Users++;
            return shared;
        }
    }

    internal static void Return(SharedRenderer shared)
    {
        lock (Renderers)
        {
            shared.Users--;
            if (!shared.Retired || shared.Users > 0) return;
        }
        shared.Text.Dispose();
    }

    // A renderer still drawing is stopped by its last Return.
    internal static void ClearCache()
    {
        PathCache.Clear();
        var idle = new List<SharedRenderer>();
        lock (Renderers)
        {
            foreach (var shared in Renderers.Values)
            {
                shared.Retired = true;
                if (shared.Users == 0) idle.Add(shared);
            }
            Renderers.Clear();
        }
        foreach (var shared in idle) shared.Text.Dispose();
    }

    public static ImageSource PlaceholderImage { get; } = ToBitmap(OpenTurzx.App.Imaging.ThemeThumbnailRenderer.Placeholder(Width, Height));

    public const int PortraitWidth = 70;
    public const int PortraitHeight = 280;

    // dispatcher: target element's dispatcher; defaults to the calling thread's (the UI thread that builds the gallery).
    private static readonly System.Threading.SemaphoreSlim LoadGate = new(4, 4);

    public static void Load(ThemeItem item, string key, System.Windows.Threading.Dispatcher? dispatcher = null) =>
        _ = LoadAsync(item, key, dispatcher);

    // The task is returned so a test can prove that a refused theme does not fault it.
    internal static Task LoadAsync(ThemeItem item, string key, System.Windows.Threading.Dispatcher? dispatcher = null)
    {
        var folderOf = FolderOf;
        if (folderOf is null) return Task.CompletedTask;
        dispatcher ??= System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var mode = NetUnitSource();
        return Task.Run(async () =>
        {
            await LoadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                string? dir = folderOf(key);
                if (dir is null || !Directory.Exists(dir)) return;
                OpenThemeDocument doc = OpenThemeLoader.LoadFolder(dir);
                bool portrait = doc.Canvas.Height > doc.Canvas.Width;
                // High-res supersampled preview preserving exact panel aspect ratio for sharp hero & dropdown display.
                int w = portrait
                    ? Math.Max(1, (int)Math.Round(Math.Min(doc.Canvas.Height, 960) * (double)doc.Canvas.Width / doc.Canvas.Height))
                    : Math.Min(doc.Canvas.Width, 1440);
                int h = portrait
                    ? Math.Min(doc.Canvas.Height, 960)
                    : Math.Max(1, (int)Math.Round(w * (double)doc.Canvas.Height / doc.Canvas.Width));
                string cacheKey = dir + "|" + Directory.GetLastWriteTimeUtc(dir).Ticks + "|" + w + "x" + h + "|" + mode;
                if (!PathCache.TryGetValue(cacheKey, out BitmapSource? bmp))
                {
                    var shared = Rent(mode);
                    try { bmp = ToBitmap(shared.Renderer.Get(doc, w, h)); }
                    finally { Return(shared); }
                    PathCache[cacheKey] = bmp;
                }
                string chip = doc.Canvas.Width + "\u00D7" + doc.Canvas.Height;
                int cw = doc.Canvas.Width, ch = doc.Canvas.Height;
                _ = dispatcher.BeginInvoke(() => { item.Chips = new[] { chip }; item.SetPanelSize(cw, ch); item.IsPortrait = portrait; if (mode == NetUnitSource()) item.Thumbnail = bmp; });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or OpenThemeLoadException)
            {
                // invalid theme keeps the placeholder thumbnail
            }
            finally { LoadGate.Release(); }
        });
    }

    internal static BitmapSource ToBitmap(Bgra32Image image)
    {
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Pixels, image.Width * 4);
        bmp.Freeze();
        return bmp;
    }

    private static OpenTurzx.App.Imaging.ThemeThumbnailRenderer NewRenderer(OpenTurzx.Core.Telemetry.NetUnitMode mode, OpenTurzx.App.Imaging.WpfTextRasterizer text) => new(
        // A-148: a video theme shows the still cut from the video at import.
        new OpenThemeRenderer(new OpenTurzx.App.Imaging.WicImageDecoder(), text) { DrawVideoStill = true, NetModeSource = () => mode },
        new OpenTurzx.Editor.TelemetrySampleSource(OpenTurzx.Editor.TelemetrySourceMode.Fake), RenderTime);
}
