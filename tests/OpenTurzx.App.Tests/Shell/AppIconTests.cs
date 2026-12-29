// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using OpenTurzx.App.Shell;
using OpenTurzx.App.Tests.Views;
using Xunit;

namespace OpenTurzx.App.Tests.Shell;

[Collection("Views")]
public sealed class AppIconTests
{
    // T768: the tray icon comes from the embedded app.ico, not the Windows default icon.
    [Fact]
    public void TrayIcon_LoadsEmbeddedIcoAtSmallIconSize()
    {
        using var ui = UiSession.OnApplicationThread();
        ui.Invoke(() =>
        {
            using var icon = TrayHost.LoadTrayIcon();

            Assert.Equal(SystemInformation.SmallIconSize, icon.Size);
            Assert.NotEqual(Pixels(SystemIcons.Application.ToBitmap()), Pixels(icon.ToBitmap()));
        });
    }

    private static string Pixels(Bitmap bitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[Math.Abs(data.Stride) * bitmap.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            return Convert.ToBase64String(bytes);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
    [Fact]
    public void Ico_HoldsExactlyTheListedFrameSizes()
    {
        var sizes = Frames().Select(f => (f.PixelWidth, f.PixelHeight)).OrderBy(s => s.PixelWidth);

        Assert.Equal(new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }.Select(s => (s, s)), sizes);
    }

    [Fact]
    public void Ico_16And256_CornersAreTransparent()
    {
        var frames = Frames();

        Assert.Equal(new byte[] { 0, 0, 0, 0 }, CornerAlphas(frames.Single(f => f.PixelWidth == 256)));

        // A1 at 16 px: the rounded screen covers half of each top corner pixel.
        var small = CornerAlphas(frames.Single(f => f.PixelWidth == 16));
        Assert.All(small[..2], a => Assert.InRange(a, (byte)0, (byte)128));
        Assert.Equal(new byte[] { 0, 0 }, small[2..]);
    }

    [Fact]
    public void Csproj_NamesIcoAsApplicationIconAndResource()
    {
        var project = XDocument.Load(Path.Combine(AppDir(), "OpenTurzx.App.csproj"));

        Assert.Equal(@"Assets\app.ico", Assert.Single(project.Descendants("ApplicationIcon")).Value);
        Assert.Single(project.Descendants("Resource"), r => (string?)r.Attribute("Include") == @"Assets\app.ico");
    }

    // T769: the editor window icon is its own drawing (A1 plus edit badge).
    [Fact]
    public void EditorIco_HoldsExactlyTheListedFrameSizes()
    {
        var sizes = Frames("editor.ico").Select(f => (f.PixelWidth, f.PixelHeight)).OrderBy(s => s.PixelWidth);

        Assert.Equal(new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 }.Select(s => (s, s)), sizes);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(256)]
    public void EditorIco_FrameDiffersFromAppIco(int size)
    {
        var app = Bgra(Frames().Single(f => f.PixelWidth == size));
        var editor = Bgra(Frames("editor.ico").Single(f => f.PixelWidth == size));

        Assert.NotEqual(app, editor);
    }

    [Fact]
    public void Csproj_NamesEditorIcoAsResource()
    {
        var project = XDocument.Load(Path.Combine(AppDir(), "OpenTurzx.App.csproj"));

        Assert.Single(project.Descendants("Resource"), r => (string?)r.Attribute("Include") == @"Assets\editor.ico");
    }

    // T770: the editor window carries its own icon (Assets/editor.ico), not the EXE app icon.
    [Fact]
    public void EditorWindow_IconIsEditorIco()
    {
        using var ui = new OpenTurzx.App.Tests.Views.UiSession();
        var window = ui.Invoke<OpenTurzx.App.Views.EditorWindow?>(() =>
        {
            var doc = new OpenTurzx.Editor.EditorDocument(
                new OpenTurzx.Core.OpenTheme.OpenThemeDocument { Name = "T770", Canvas = new OpenTurzx.Core.OpenTheme.OpenCanvas { Width = 320, Height = 240 } },
                new FixedClock());
            var w = new OpenTurzx.App.Views.EditorWindow(doc, "t770");
            OpenTurzx.App.Shell.ThemeManager.Apply(OpenTurzx.App.Shell.ThemeMode.Dark, w.Resources);
            UiSession.PlaceOffscreen(w);
            w.Show();
            w.UpdateLayout();
            return w;
        });
        Assert.NotNull(window);
        var iconSource = ui.Invoke(() => window!.Icon);

        // WPF resolves the Icon pack URI into a BitmapFrame; assert the frame decodes the editor.ico resource
        // (same pixels as the file frame), i.e. the window icon is Assets/editor.ico and not the EXE app icon.
        var frame = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapFrame>(iconSource);
        var editor = Bgra(Frames("editor.ico").Single(f => f.PixelWidth == frame.PixelWidth));
        Assert.Equal(editor, Bgra(frame));
        var uri = new Uri("pack://application:,,,/OpenTURZX;component/Assets/editor.ico");
        var probe = System.Windows.Application.GetResourceStream(uri);
        Assert.NotNull(probe);
        var decoded = System.Windows.Media.Imaging.BitmapDecoder.Create(uri,
            System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        Assert.Equal(9, decoded.Frames.Count);
        ui.Invoke(() => { window!.Close(); return true; });
    }

    private sealed class FixedClock : OpenTurzx.Editor.IEditorClock
    {
        public DateTimeOffset UtcNow { get; } = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
    }

    private static byte[] Bgra(BitmapSource frame)
    {
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var bytes = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(bytes, bgra.PixelWidth * 4, 0);
        return bytes;
    }

    private static IReadOnlyList<BitmapFrame> Frames(string name = "app.ico")
    {
        using var stream = File.OpenRead(Path.Combine(AppDir(), "Assets", name));
        return new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
    }

    // Order: top-left, top-right, bottom-left, bottom-right.
    private static byte[] CornerAlphas(BitmapSource frame)
    {
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int right = bgra.PixelWidth - 1, bottom = bgra.PixelHeight - 1;
        return new[] { (0, 0), (right, 0), (0, bottom), (right, bottom) }
            .Select(p =>
            {
                var pixel = new byte[4];
                bgra.CopyPixels(new System.Windows.Int32Rect(p.Item1, p.Item2, 1, 1), pixel, 4, 0);
                return pixel[3];
            })
            .ToArray();
    }

    private static string AppDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OpenTurzx.App")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir.FullName, "src", "OpenTurzx.App");
    }
}
