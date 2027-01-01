// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (c) Open-TURZX-OWM contributors

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using OpenTurzx.Core.Localization;
using OpenTurzx.App.Shell;
using OpenTurzx.App.ViewModels;
using OpenTurzx.App.Views;
using Xunit;
using Path = System.IO.Path;
using ThemeMode = OpenTurzx.App.Shell.ThemeMode;

namespace OpenTurzx.App.Tests.Views;

// T829/T830: splash window properties, artwork, texts and progress bar (SPLASH design). Off-screen only.
[Collection("Views")]
public class SplashWindowTests
{
    private const int Px = 1000;

    private static SplashWindow Create() => new(new StartupProgress(k => k), k => k);

    private static byte[] Render(Window window, string? save = null)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Px, Px, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render((Visual)window.Content);
        if (save is not null)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(save);
            encoder.Save(stream);
        }

        var pixels = new byte[Px * Px * 4];
        bitmap.CopyPixels(pixels, Px * 4, 0);
        return pixels;
    }

    [Fact]
    public void Window_IsFixedSquareBorderlessAndNeverTakesFocus()
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var w = Create();
            Assert.Equal((500d, 500d), (w.Width, w.Height));
            Assert.Equal(WindowStyle.None, w.WindowStyle);
            Assert.Equal(ResizeMode.NoResize, w.ResizeMode);
            Assert.Equal(WindowStartupLocation.CenterScreen, w.WindowStartupLocation);
            Assert.False(w.AllowsTransparency);
            Assert.False(w.Topmost);
            Assert.False(w.ShowActivated);
            var root = Assert.IsType<Canvas>(w.Content);
            Assert.Equal((500d, 500d), (root.Width, root.Height));
            return true;
        });
    }

    // Design colours at DIP points that no blur or glow reaches (or covers with an opaque shape).
    [Theory]
    [InlineData(0.0, 250.0, 0x4A, 0x50, 0x5E)] // row 34 window border
    [InlineData(20.0, 420.0, 0x19, 0x1C, 0x23)] // row 3 lower area
    [InlineData(97.0, 120.0, 0x07, 0x08, 0x0E)] // row 6 monitor body
    [InlineData(250.0, 241.0, 0x0A, 0x0C, 0x16)] // row 5 stand foot, below the monitor halo blur
    [InlineData(32.0, 200.0, 0x0D, 0x0C, 0x1B)] // row 20 left speaker body
    [InlineData(468.0, 200.0, 0x0D, 0x0C, 0x1B)] // row 20 right speaker body
    public void Artwork_UsesDesignColours(double x, double y, int r, int g, int b)
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(Create);
        var pixels = ui.Invoke(() => Render(window));
        var at = ((int)(y * 2) * Px + (int)(x * 2)) * 4;
        Assert.Equal((r, g, b), (pixels[at + 2], pixels[at + 1], pixels[at]));
    }

    [Fact]
    public void ChipTexts_AreFixedDecorationInRegularFont()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(Create);
        ui.Invoke(() =>
        {
            var texts = LayoutChecker.Descendants(window).OfType<TextBlock>().ToList();
            foreach (var expected in new[] { "42 %", "21°" })
            {
                var chip = Assert.Single(texts, t => t.Text == expected);
                Assert.Equal(13d, chip.FontSize);
                Assert.EndsWith("#RobotoCondensed Book", chip.FontFamily.Source.Split(',')[0]);
            }

            return true;
        });
    }

    [Fact]
    public void Look_IsIdenticalInDarkAndLight()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(Create);
        var sheet = Path.Combine(Path.GetTempPath(), "T829-render.png");
        var (dark, light) = ui.Invoke(() =>
        {
            ThemeManager.Apply(ThemeMode.Dark, window.Resources);
            var d = Render(window, sheet);
            ThemeManager.Apply(ThemeMode.Light, window.Resources);
            return (d, Render(window));
        });
        Assert.Contains(dark, v => v != 0);
        Assert.True(dark.AsSpan().SequenceEqual(light), "Splash must look the same in Dark and Light.");
    }

    private static TextBlock Text(Window w, string name) => Assert.IsType<TextBlock>(w.FindName(name));

    private static Rectangle Fill(Window w) => Assert.IsType<Rectangle>(w.FindName("ProgressFill"));

    private static LocalizationService Czech()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "lang"))) d = d.Parent;
        return new LocalizationService(new LocalizationOptions { ShippedDir = Path.Combine(d!.FullName, "lang"), Setting = "cs" });
    }

    [Theory]
    [InlineData(0, "splash.cat.loading", "splash.step.settings")]
    [InlineData(2, "splash.cat.searching", "splash.step.displays")]
    [InlineData(5, "splash.cat.checking", "splash.step.sensors")]
    public void Progress_ShowsStepInProgressAndBarWidth(int done, string category, string step)
    {
        using var ui = new UiSession();
        ui.Invoke(() =>
        {
            var progress = new StartupProgress(k => k);
            for (var i = 0; i < done; i++) progress.Complete((StartupStep)i);
            var w = new SplashWindow(progress, k => k);
            Assert.Equal(category, Text(w, "CategoryText").Text);
            Assert.Equal(step, Text(w, "StepText").Text);
            Assert.Equal(328d * done / 5, Fill(w).Width, 6);
            return true;
        });
    }

    [Fact]
    public void Changed_FromBackgroundThread_UpdatesWithoutBlockingIt()
    {
        using var ui = new UiSession();
        var progress = new StartupProgress(k => k);
        var window = ui.Invoke(() =>
        {
            var w = new SplashWindow(progress, k => k);
            // The UI thread is busy here: a handler that waited for it would time out.
            var worker = Task.Run(() =>
            {
                progress.Complete(StartupStep.Settings);
                progress.Complete(StartupStep.Devices);
            });
            Assert.True(worker.Wait(TimeSpan.FromSeconds(5)), "Changed handler blocked the raising thread.");
            return w;
        });
        ui.Invoke(() =>
        {
            Assert.Equal("splash.step.displays", Text(window, "StepText").Text);
            Assert.Equal(328d * 2 / 5, Fill(window).Width, 6);
            return true;
        });
    }

    [Fact]
    public void BrandTextsAndVersion_AreSetWithoutBuildHash()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(Create);
        ui.Invoke(() =>
        {
            var texts = LayoutChecker.Descendants(window).OfType<TextBlock>().Select(t => t.Text).ToList();
            foreach (var expected in new[] { "TURZX", "Open", "OWM" }) Assert.Single(texts, t => t == expected);
            string shown = Text(window, "VersionText").Text;
            string built = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(window.GetType().Assembly)!.InformationalVersion;
            Assert.Matches(@"^v\d+(\.\d+){2,3}$", shown);
            Assert.Equal("v" + built.Split('+')[0], shown);
            return true;
        });
    }

    // Design rows 25-27, 30, 32, 33: font size and baseline (DIP).
    [Theory]
    [InlineData("BrandText", 64.5, 331.33)]
    [InlineData("OpenText", 18.0, 363.16)]
    [InlineData("OwmText", 14.25, 361.84)]
    [InlineData("CategoryText", 18.0, 410.9)]
    [InlineData("StepText", 15.0, 467.3)]
    [InlineData("VersionText", 13.0, 466.6)]
    public void Texts_SitOnDesignBaselines(string name, double size, double baseline)
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(Create);
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            var t = Text(window, name);
            Assert.Equal(size, t.FontSize);
            Assert.InRange(Canvas.GetTop(t) + t.BaselineOffset, baseline - 0.5, baseline + 0.5);
            return true;
        });
    }

    [Fact]
    public void LongTexts_AreTrimmedToTheDesignWidth()
    {
        using var ui = new UiSession();
        var window = ui.ShowOffscreen(() => new SplashWindow(new StartupProgress(k => new string('W', 200)), k => k));
        ui.Invoke(() =>
        {
            window.UpdateLayout();
            foreach (var (name, max) in new[] { ("CategoryText", 328d), ("StepText", 270d) })
            {
                var t = Text(window, name);
                Assert.Equal(TextTrimming.CharacterEllipsis, t.TextTrimming);
                Assert.InRange(t.ActualWidth, 1, max);
            }

            return true;
        });
    }

    // Renders for the visual comparison with the approved design (written to the temp folder).
    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void Renders_CzechSplash(int done)
    {
        using var ui = new UiSession();
        var sheet = Path.Combine(Path.GetTempPath(), $"T830-render-{done}.png");
        var window = ui.ShowOffscreen(() =>
        {
            var loc = Czech();
            var progress = new StartupProgress(loc.Get);
            for (var i = 0; i < done; i++) progress.Complete((StartupStep)i);
            return new SplashWindow(progress, loc.Get);
        });
        Assert.Contains(ui.Invoke(() => Render(window, sheet)), v => v != 0);
    }
}
